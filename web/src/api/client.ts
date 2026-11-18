import type { Session } from '../session/session.ts'
import type {
  AdminBusiness,
  BusinessSettings,
  BusinessType,
  CalendarInfo,
  CalendarStatus,
  CallFilters,
  CancelReason,
  ConversationDetail,
  ConversationListPage,
  InvitationPreview,
  KitchenOrder,
  LiveMenu,
  Me,
  MemberRole,
  Menu,
  MenuDraft,
  MenuImportMode,
  MenuImportPreview,
  MenuVersion,
  OrderBoard,
  OrderStatus,
  Overview,
  SentInvitation,
  SessionInfo,
  SettingsView,
  Team,
 CallbackTask } from './types.ts'

/** An API response that was not a success. `status` is the HTTP status code. */
export class ApiError extends Error {
  readonly status: number
  /** The problem-details body, when the API sent one (for example the field errors of a 400). */
  readonly problem: unknown

  constructor(status: number, message: string, problem: unknown = null) {
    super(message)
    this.name = 'ApiError'
    this.status = status
    this.problem = problem
  }
}

/** The API said 401: the session is missing, invalid or expired. */
export class UnauthorizedError extends ApiError {
  constructor() {
    super(401, 'You need to sign in again.')
    this.name = 'UnauthorizedError'
  }
}

export interface ApiClientOptions {
  /** The current session, read on every request. */
  getSession: () => Session | null
  /** Called on any 401, before the request fails: clear the session and go to sign-in. */
  onUnauthorized: () => void
  /** Where the API is. Defaults to this page's origin: in development Vite forwards /api to the backend. */
  baseUrl?: string
  fetch?: typeof fetch
}

interface RequestOptions {
  signal?: AbortSignal
  method?: 'GET' | 'POST' | 'PUT' | 'DELETE'
  /** Sent as JSON. */
  body?: unknown
  /** Use this session instead of the stored one, for example to check a token before saving it. */
  session?: Session
  /** False while signing in, so a rejected token shows an error instead of redirecting. */
  redirectOnUnauthorized?: boolean
}

export type ApiClient = ReturnType<typeof createApiClient>

/** The typed dashboard API client (docs/api.md). It holds no secrets: only the user's own token. */
export function createApiClient(options: ApiClientOptions) {
  const fetchImpl = options.fetch ?? ((input, init) => fetch(input, init))

  async function request<T>(path: string, { signal, session, method = 'GET', body, redirectOnUnauthorized = true }: RequestOptions = {}): Promise<T> {
    const current = session ?? options.getSession()
    const headers: Record<string, string> = { Accept: 'application/json' }
    if (body !== undefined) {
      headers['Content-Type'] = 'application/json'
    }
    if (current) {
      headers.Authorization = `Bearer ${current.token}`
      if (current.tenantId) {
        headers['X-Tenant-Id'] = current.tenantId
      }
    }

    const url = new URL(path, options.baseUrl ?? window.location.origin)
    const response = await fetchImpl(url.toString(), { method, headers, signal, body: body === undefined ? undefined : JSON.stringify(body) })

    if (response.status === 401) {
      if (redirectOnUnauthorized) {
        options.onUnauthorized()
      }
      throw new UnauthorizedError()
    }

    if (!response.ok) {
      const problem = await problemBody(response)
      throw new ApiError(response.status, problemTitle(problem, response.status), problem)
    }

    if (response.status === 204) {
      return undefined as T
    }

    return (await response.json()) as T
  }

  return {
    getMe: (opts?: RequestOptions) => request<Me>('/api/me', opts),

    listConversations: (page: { limit?: number; cursor?: string | null; filters?: CallFilters } = {}, opts?: RequestOptions) => {
      const query = new URLSearchParams()
      const filters = page.filters ?? {}
      for (const key of ['q', 'outcome', 'urgency', 'from', 'to'] as const) {
        const value = filters[key]
        if (value) {
          query.set(key, value)
        }
      }
      if (filters.safety) {
        query.set('safety', 'true')
      }
      if (page.limit !== undefined) {
        query.set('limit', String(page.limit))
      }
      if (page.cursor) {
        query.set('cursor', page.cursor)
      }
      const suffix = query.size > 0 ? `?${query}` : ''
      return request<ConversationListPage>(`/api/conversations${suffix}`, opts)
    },

    getOverview: (opts?: RequestOptions) => request<Overview>('/api/overview', opts),

    getConversation: (id: string, opts?: RequestOptions) =>
      request<ConversationDetail>(`/api/conversations/${encodeURIComponent(id)}`, opts),

    // The business's calendar (calendar-integration spec). Nothing here ever carries a calendar token.
    getCalendar: (opts?: RequestOptions) => request<CalendarStatus>('/api/calendar', opts),

    /** Starts connecting: returns the provider's consent page to send the member to. */
    connectCalendar: (opts?: RequestOptions) => request<{ authorizationUrl: string }>('/api/calendar/connect', { ...opts, method: 'POST' }),

    listCalendars: (opts?: RequestOptions) => request<CalendarInfo[]>('/api/calendar/calendars', opts),

    chooseCalendar: (calendarId: string, opts?: RequestOptions) =>
      request<CalendarStatus>('/api/calendar', { ...opts, method: 'PUT', body: { calendarId } }),

    disconnectCalendar: (opts?: RequestOptions) => request<undefined>('/api/calendar', { ...opts, method: 'DELETE' }),

    // The business's settings (business-settings). A save names the version it was based on: 409 if someone saved since.
    getSettings: (opts?: RequestOptions) => request<SettingsView>('/api/settings', opts),

    saveSettings: (version: number, settings: BusinessSettings, opts?: RequestOptions) =>
      request<SettingsView>('/api/settings', { ...opts, method: 'PUT', body: { version, settings } }),

    // Who is signed in, and their businesses: answered without a membership (tenant-onboarding design O2).
    getSessionInfo: (opts?: RequestOptions) => request<SessionInfo>('/api/session', opts),

    // The business's team (business-team). Changes need the owner role.
    getTeam: (opts?: RequestOptions) => request<Team>('/api/team', opts),
    invite: (email: string, role: MemberRole, opts?: RequestOptions) =>
      request<SentInvitation>('/api/team/invitations', { ...opts, method: 'POST', body: { email, role } }),
    resendInvitation: (inviteId: string, opts?: RequestOptions) =>
      request<SentInvitation>(`/api/team/invitations/${encodeURIComponent(inviteId)}/resend`, { ...opts, method: 'POST' }),
    revokeInvitation: (inviteId: string, opts?: RequestOptions) =>
      request<undefined>(`/api/team/invitations/${encodeURIComponent(inviteId)}`, { ...opts, method: 'DELETE' }),
    removeMember: (userId: string, opts?: RequestOptions) =>
      request<undefined>(`/api/team/members/${encodeURIComponent(userId)}`, { ...opts, method: 'DELETE' }),

    // Joining by invitation. The code is only ever sent in the query string of the preview and the body of accept.
    previewInvitation: (code: string, opts?: RequestOptions) =>
      request<InvitationPreview>(`/api/invitations/preview?code=${encodeURIComponent(code)}`, opts),
    acceptInvitation: (code: string, opts?: RequestOptions) =>
      request<{ tenantId: string }>('/api/invitations/accept', { ...opts, method: 'POST', body: { code } }),

    // The kitchen's orders (kitchen-orders K3). A change names the version it was based on: 409 if another screen changed it.
    orders: {
      day: (date?: string, opts?: RequestOptions) =>
        request<OrderBoard>(date ? `/api/orders?date=${encodeURIComponent(date)}` : '/api/orders', opts),
      changeStatus: (id: string, status: OrderStatus, version: number, reason?: CancelReason, opts?: RequestOptions) =>
        request<KitchenOrder>(`/api/orders/${encodeURIComponent(id)}/status`, { ...opts, method: 'POST', body: { status, version, reason } }),
    },

    // Callers to call back (kitchen-callbacks).
    callbacks: {
      day: (opts?: RequestOptions) => request<CallbackTask[]>('/api/callbacks', opts),
      done: (id: string, version: number, opts?: RequestOptions) =>
        request<CallbackTask>(`/api/callbacks/${encodeURIComponent(id)}/done`, { ...opts, method: 'POST', body: { version } }),
    },

    // The restaurant's menu (restaurant-menu). Also under the admin area, through menuApi(prefix).
    menu: menuApi(request, '/api/menu'),

    // The platform admin area (tenant-onboarding design O3).
    admin: {
      menu: (id: string) => menuApi(request, `${adminBusiness(id)}/menu`),
      listBusinesses: (opts?: RequestOptions) => request<AdminBusiness[]>('/api/admin/businesses', opts),
      createBusiness: (business: { id: string; name: string; timeZone: string; type: BusinessType; trades: string[] }, opts?: RequestOptions) =>
        request<AdminBusiness>('/api/admin/businesses', { ...opts, method: 'POST', body: business }),
      getSettings: (id: string, opts?: RequestOptions) => request<SettingsView>(`${adminBusiness(id)}/settings`, opts),
      saveSettings: (id: string, version: number, settings: BusinessSettings, opts?: RequestOptions) =>
        request<SettingsView>(`${adminBusiness(id)}/settings`, { ...opts, method: 'PUT', body: { version, settings } }),
      assignPhoneNumber: (id: string, e164: string, providerNumberId: string, opts?: RequestOptions) =>
        request<AdminBusiness>(`${adminBusiness(id)}/phone-number`, { ...opts, method: 'PUT', body: { e164, providerNumberId } }),
      getTeam: (id: string, opts?: RequestOptions) => request<Team>(`${adminBusiness(id)}/team`, opts),
      invite: (id: string, email: string, role: MemberRole, opts?: RequestOptions) =>
        request<SentInvitation>(`${adminBusiness(id)}/invitations`, { ...opts, method: 'POST', body: { email, role } }),
      resendInvitation: (id: string, inviteId: string, opts?: RequestOptions) =>
        request<SentInvitation>(`${adminBusiness(id)}/invitations/${encodeURIComponent(inviteId)}/resend`, { ...opts, method: 'POST' }),
      revokeInvitation: (id: string, inviteId: string, opts?: RequestOptions) =>
        request<undefined>(`${adminBusiness(id)}/invitations/${encodeURIComponent(inviteId)}`, { ...opts, method: 'DELETE' }),
    },
  }
}

type Request = <T>(path: string, options?: RequestOptions) => Promise<T>

/** The menu endpoints under a prefix: the member's own (/api/menu) or a business in the admin area. */
function menuApi(request: Request, prefix: string) {
  return {
    live: (opts?: RequestOptions) => request<LiveMenu>(prefix, opts),
    draft: (opts?: RequestOptions) => request<MenuDraft>(`${prefix}/draft`, opts),
    saveDraft: (version: number, menu: Menu, opts?: RequestOptions) =>
      request<MenuDraft>(`${prefix}/draft`, { ...opts, method: 'PUT', body: { version, menu } }),
    publish: (draftVersion: number, opts?: RequestOptions) => request<LiveMenu>(`${prefix}/publish`, { ...opts, method: 'POST', body: { draftVersion } }),
    versions: (opts?: RequestOptions) => request<MenuVersion[]>(`${prefix}/versions`, opts),
    restore: (version: number, draftVersion: number, opts?: RequestOptions) =>
      request<MenuDraft>(`${prefix}/versions/${version}/restore`, { ...opts, method: 'POST', body: { draftVersion } }),
    setSoldOut: (itemId: string, soldOut: boolean, opts?: RequestOptions) =>
      request<LiveMenu>(`${prefix}/sold-out/${encodeURIComponent(itemId)}`, { ...opts, method: 'PUT', body: { soldOut } }),
    /** Without accept, or with problems: the preview. With accept and no problems: the new draft. */
    import: (csv: string, mode: MenuImportMode, accept: boolean, draftVersion: number, opts?: RequestOptions) =>
      request<MenuImportPreview | MenuDraft>(`${prefix}/import`, { ...opts, method: 'POST', body: { csv, mode, accept, draftVersion } }),
  }
}

export type MenuApi = ReturnType<typeof menuApi>

const adminBusiness = (id: string) => `/api/admin/businesses/${encodeURIComponent(id)}`

async function problemBody(response: Response): Promise<unknown> {
  try {
    return await response.json()
  } catch {
    return null // not a JSON body
  }
}

function problemTitle(problem: unknown, status: number): string {
  const title = (problem as { title?: unknown } | null)?.title
  return typeof title === 'string' && title.length > 0 ? title : `The request failed (${status}).`
}
