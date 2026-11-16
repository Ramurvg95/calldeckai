import { http, HttpResponse } from 'msw'
import type { AuthConfig } from '../auth/hostedSignIn.ts'
import type { ConversationDetail, ConversationListItem, LinkedOrder, Me, Overview, OverviewFigures, SessionInfo } from '../api/types.ts'

export const demoBusiness: Me = {
  userId: 'demo-owner',
  tenantId: 'demo-main-street',
  businessName: 'Main Street Home Services',
  timeZone: 'America/Chicago',
  notificationsConfigured: true,
  role: 'owner',
  businessType: 'home_services',
}

const zero: OverviewFigures = { calls: 0, booked: 0, callbacks: 0, safety: 0, abandoned: 0, afterHours: 0, averageReplyMs: null }

/** /api/overview: a quiet week unless overridden. */
export function overview(overrides: Partial<Overview> = {}): Overview {
  return {
    timeZone: 'America/Chicago',
    today: zero,
    week: zero,
    perDay: ['2026-11-24', '2026-11-25', '2026-11-26', '2026-11-27', '2026-11-28', '2026-11-29', '2026-11-30'].map((date) => ({ date, calls: 0 })),
    followUp: [],
    recent: [],
    businessNumber: null,
    ...overrides,
  }
}

export const overviewHandler = (body: Overview = overview()) => http.get('/api/overview', () => HttpResponse.json(body))

/** /api/me for a signed-in member of the demo business. */
export const meHandler = (me: Me = demoBusiness) => http.get('/api/me', () => HttpResponse.json(me))

/** /api/session for a member of exactly that one business (tenant-onboarding), with or without the admin area. */
export const sessionHandler = (me: Me = demoBusiness, platformAdmin = false) =>
  http.get('/api/session', () =>
    HttpResponse.json<SessionInfo>({ userId: me.userId, platformAdmin, businesses: [{ tenantId: me.tenantId, name: me.businessName ?? me.tenantId, role: me.role, businessType: me.businessType }] }),
  )

/** What the signed-in shell loads first: the session, then the business. */
export const memberHandlers = (me: Me = demoBusiness) => [sessionHandler(me), meHandler(me)]

export function call(overrides: Partial<ConversationListItem> = {}): ConversationListItem {
  return {
    id: 'conv-1',
    startedAtUtc: '2026-11-30T15:00:00Z', // 09:00 in Chicago
    callerNumber: '***0123',
    durationSeconds: 184,
    trade: 'plumbing',
    urgency: 'urgent',
    outcome: 'booked',
    safetyFlags: [],
    callerName: null,
    problem: null,
    ...overrides,
  }
}

export function detail(overrides: Partial<ConversationDetail> = {}): ConversationDetail {
  return {
    id: 'conv-1',
    startedAtUtc: '2026-11-30T15:00:00Z', // 09:00 in Chicago
    endedAtUtc: '2026-11-30T15:03:04Z',
    durationSeconds: 184,
    endedReason: 'customer-ended-call',
    callerNumber: '+15555550123',
    outcome: 'booked',
    safetyFlags: [],
    transcriptTruncated: false,
    transcript: [
      { speaker: 'assistant', text: "Thanks for calling. I'm an AI assistant.", offsetSeconds: 0.4 },
      { speaker: 'caller', text: 'Water is coming through my ceiling.', offsetSeconds: 3.1 },
      { speaker: 'assistant', text: 'Is water actively flowing right now?', offsetSeconds: 65.2 },
    ],
    summary: {
      trade: 'plumbing',
      categoryId: 'active_leak',
      categoryLabel: 'Active water leak',
      urgency: 'urgent',
      safetyFlags: [],
      escalatedRuleId: null,
      answers: [
        { questionId: 'leak_location', label: 'leak location', value: 'ceiling', uncertain: false },
        { questionId: 'started_when', label: 'started when', value: 'this morning', uncertain: true },
        { questionId: 'near_electrical', label: 'near electrical', value: null, uncertain: true },
      ],
      unansweredOptional: ['heater_age'],
      technicianSummary: 'Customer reports active water leak (plumbing); leak location: ceiling. Urgency: urgent.',
    },
    appointment: {
      id: 'appt-p',
      startLocal: '2026-11-30T14:00:00-06:00',
      endLocal: '2026-11-30T16:00:00-06:00',
      spoken: 'Monday, November 30 at 2 PM',
      status: 'confirmed',
      customerName: 'Pat Caller',
      customerPhone: '+15555550123',
      serviceAddress: '1 Main St, Springfield 62701',
    },
    lead: null,
    notifications: [],
    transfer: null,
    latency: null,
    ...overrides,
  }
}

/** A restaurant call's placed order: two biryanis and a lassi with an allergy note (phone-ordering). */
export function placedOrder(overrides: Partial<LinkedOrder> = {}): LinkedOrder {
  return {
    id: 'ord_1',
    number: 'C-101',
    status: 'placed',
    pickupLocal: '2026-11-30T18:20:00-06:00',
    lines: [
      { itemName: 'Chicken biryani', quantity: 2, choices: ['Family', 'Hot'], note: null, allergy: false, lineTotalCents: 5200 },
      { itemName: 'Mango lassi', quantity: 1, choices: [], note: 'peanut allergy', allergy: true, lineTotalCents: 450 },
      { itemName: 'Gulab jamun', quantity: 1, choices: [], note: 'extra syrup', allergy: false, lineTotalCents: 500 },
    ],
    subtotalCents: 6150,
    taxCents: 507,
    totalCents: 6657,
    taxRateBasisPoints: 825,
    customerName: 'Priya',
    customerPhone: '+12175550142',
    ...overrides,
  }
}

export const restaurantBusiness: Me = { ...demoBusiness, tenantId: 'hyderabadi-house', businessName: 'Hyderabadi House', businessType: 'restaurant' }

/** A hosted sign-in config as the pilot stack writes it to /config.json (deploy-aws-pilot H4). */
export const pilotAuth: AuthConfig = {
  domain: 'https://dispatch-pilot.auth.us-east-2.amazoncognito.com',
  clientId: 'client-123',
  redirectUri: 'https://d111.cloudfront.net/auth/callback',
  logoutUri: 'https://d111.cloudfront.net/',
}
