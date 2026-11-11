import { useEffect, useState } from 'react'
import { useNavigate, useSearchParams } from 'react-router'
import { ApiError, UnauthorizedError } from '../api/client.ts'
import { useApi } from '../api/context.ts'
import type { InvitationPreview } from '../api/types.ts'
import { Button } from '../components/Button.tsx'
import { Skeleton } from '../components/Skeleton.tsx'
import { formatLocalDateTime } from '../format.ts'
import { useSession } from '../session/context.ts'
import { SignInFrame } from './SignInPage.tsx'

type JoinState =
  | { status: 'loading' }
  | { status: 'ready'; preview: InvitationPreview }
  | { status: 'accepting'; preview: InvitationPreview }
  | { status: 'failed'; message: string }

function failureMessage(failure: unknown): string {
  if (failure instanceof ApiError && failure.status === 429) {
    return 'Too many attempts. Wait a minute, then try again.'
  }
  if (failure instanceof ApiError && failure.status === 400) {
    return failure.message // the API's own words: not valid, or sign in with the invited address
  }
  return 'The invitation could not be checked. Check your connection and try again.'
}

/**
 * Joining a business from an invitation link (tenant-onboarding design O6): <c>/join?code=…</c>. Signing in comes
 * first (the session guard keeps the link). The code stays in the address and in memory only, never in storage, and
 * leaves the address once the invitation is accepted.
 */
export function JoinPage() {
  const api = useApi()
  const navigate = useNavigate()
  const { selectBusiness } = useSession()
  const [params] = useSearchParams()
  const code = params.get('code') ?? ''
  const [state, setState] = useState<JoinState>(code ? { status: 'loading' } : { status: 'failed', message: 'This link has no invitation in it. Open the link from your email again.' })

  useEffect(() => {
    if (!code) {
      return
    }
    const controller = new AbortController()
    api.previewInvitation(code, { signal: controller.signal }).then(
      (preview) => setState({ status: 'ready', preview }),
      (failure: unknown) => {
        if (!(failure instanceof UnauthorizedError) && !controller.signal.aborted) {
          setState({ status: 'failed', message: failureMessage(failure) })
        }
      },
    )
    return () => controller.abort()
  }, [api, code])

  async function accept(preview: InvitationPreview) {
    setState({ status: 'accepting', preview })
    try {
      const { tenantId } = await api.acceptInvitation(code)
      selectBusiness(tenantId)
      void navigate('/', { replace: true }) // replace: the code leaves the address and the history
    } catch (failure: unknown) {
      if (!(failure instanceof UnauthorizedError)) {
        setState({ status: 'failed', message: failureMessage(failure) })
      }
    }
  }

  return (
    <SignInFrame title="Join your business" subtitle="Accept the invitation to see its calls, bookings and settings.">
      {state.status === 'loading' && <Skeleton label="Checking the invitation…" />}

      {(state.status === 'ready' || state.status === 'accepting') && (
        <div className="space-y-5">
          <p className="text-slate-700">
            You are invited to join <strong className="text-slate-900">{state.preview.businessName}</strong> as{' '}
            {state.preview.role === 'owner' ? 'an owner' : 'a member of staff'}.
          </p>
          <p className="text-sm text-slate-500">The invitation expires on {formatLocalDateTime(state.preview.expiresAtUtc, null)}.</p>
          <Button variant="primary" className="w-full" disabled={state.status === 'accepting'} onClick={() => void accept(state.preview)}>
            {state.status === 'accepting' ? 'Joining…' : 'Accept and join'}
          </Button>
        </div>
      )}

      {state.status === 'failed' && (
        <p role="alert" className="rounded-lg border border-safety-border bg-safety-bg px-3 py-2 text-sm text-safety-fg">
          {state.message}
        </p>
      )}
    </SignInFrame>
  )
}
