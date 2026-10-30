import { http, HttpResponse } from 'msw'
import { describe, expect, it, vi } from 'vitest'
import { server } from '../test/server.ts'
import { ApiError, createApiClient, UnauthorizedError } from './client.ts'

function client(session: { token: string; tenantId?: string } | null = { token: 'tok' }) {
  const onUnauthorized = vi.fn()
  return { api: createApiClient({ getSession: () => session, onUnauthorized }), onUnauthorized }
}

describe('API client', () => {
  it('sends the bearer token and the chosen business', async () => {
    let headers: Headers | undefined
    server.use(
      http.get('/api/me', ({ request }) => {
        headers = request.headers
        return HttpResponse.json({ userId: 'u', tenantId: 't' })
      }),
    )

    await client({ token: 'tok', tenantId: 'tenant-b' }).api.getMe()

    expect(headers?.get('Authorization')).toBe('Bearer tok')
    expect(headers?.get('X-Tenant-Id')).toBe('tenant-b')
  })

  it('sends no X-Tenant-Id when none was chosen', async () => {
    let tenant: string | null = 'unset'
    server.use(
      http.get('/api/me', ({ request }) => {
        tenant = request.headers.get('X-Tenant-Id')
        return HttpResponse.json({ userId: 'u', tenantId: 't' })
      }),
    )

    await client().api.getMe()

    expect(tenant).toBeNull()
  })

  it('passes the page size and cursor for the list', async () => {
    let url: URL | undefined
    server.use(
      http.get('/api/conversations', ({ request }) => {
        url = new URL(request.url)
        return HttpResponse.json({ items: [], nextCursor: null })
      }),
    )

    await client().api.listConversations({ limit: 10, cursor: 'abc+/=' })

    expect(url?.searchParams.get('limit')).toBe('10')
    expect(url?.searchParams.get('cursor')).toBe('abc+/=')
  })

  it('escapes the conversation id in the path', async () => {
    let path: string | undefined
    server.use(
      http.get('/api/conversations/:id', ({ request }) => {
        path = new URL(request.url).pathname
        return HttpResponse.json({})
      }),
    )

    await client().api.getConversation('a/b#c')

    expect(path).toBe('/api/conversations/a%2Fb%23c')
  })

  it('calls onUnauthorized and throws on 401', async () => {
    server.use(http.get('/api/me', () => new HttpResponse(null, { status: 401 })))
    const { api, onUnauthorized } = client()

    await expect(api.getMe()).rejects.toBeInstanceOf(UnauthorizedError)
    expect(onUnauthorized).toHaveBeenCalledOnce()
  })

  it('does not redirect on 401 when asked not to (signing in)', async () => {
    server.use(http.get('/api/me', () => new HttpResponse(null, { status: 401 })))
    const { api, onUnauthorized } = client()

    await expect(api.getMe({ redirectOnUnauthorized: false })).rejects.toBeInstanceOf(UnauthorizedError)
    expect(onUnauthorized).not.toHaveBeenCalled()
  })

  it('turns other failures into ApiError with the status and problem title', async () => {
    server.use(
      http.get('/api/conversations', () => HttpResponse.json({ title: 'The cursor is not valid.' }, { status: 400 })),
      http.get('/api/conversations/:id', () => new HttpResponse('boom', { status: 500 })),
    )
    const { api, onUnauthorized } = client()

    await expect(api.listConversations({ cursor: 'bad' })).rejects.toMatchObject({ status: 400, message: 'The cursor is not valid.' })
    const failure = await api.getConversation('x').catch((e: unknown) => e)
    expect(failure).toBeInstanceOf(ApiError)
    expect((failure as ApiError).status).toBe(500)
    expect(onUnauthorized).not.toHaveBeenCalled()
  })
})
