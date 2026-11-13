import { useEffect, useRef, useState } from 'react'
import { useLocation, useNavigate } from 'react-router'
import { useAuth } from '../auth/context.ts'
import { completeSignIn, SignInError } from '../auth/hostedSignIn.ts'
import { Button } from '../components/Button.tsx'
import { useSession } from '../session/context.ts'
import { SignInFrame } from './SignInPage.tsx'

/**
 * Where the hosted sign-in page sends people back (deploy-aws-pilot H6): checks the state, exchanges the code for the
 * ID token, and goes on to the page they came from. Any problem: an explanation and a fresh sign-in.
 */
export function AuthCallbackPage() {
  const { config } = useAuth()
  const { signIn } = useSession()
  const navigate = useNavigate()
  const { search } = useLocation()
  const [error, setError] = useState<string | null>(null)
  const started = useRef(false) // the code can be exchanged once: StrictMode runs effects twice in development

  useEffect(() => {
    if (started.current) {
      return
    }
    started.current = true
    if (!config) {
      void navigate('/sign-in', { replace: true })
      return
    }
    completeSignIn(config, search)
      .then(({ token, returnTo }) => {
        signIn({ token })
        void navigate(returnTo, { replace: true })
      })
      .catch((failure: unknown) =>
        setError(failure instanceof SignInError ? failure.message : 'Sign-in could not be completed. Check your connection and try again.'),
      )
  }, [config, search, signIn, navigate])

  return (
    <SignInFrame title={error ? 'Sign-in did not finish' : 'Signing you in…'} subtitle="">
      {error ? (
        <div className="space-y-5">
          <p role="alert" className="rounded-lg border border-safety-border bg-safety-bg px-3 py-2 text-sm text-safety-fg">
            {error}
          </p>
          <Button variant="primary" className="w-full" onClick={() => void navigate('/sign-in', { replace: true })}>
            Sign in again
          </Button>
        </div>
      ) : (
        <p role="status" className="text-sm text-slate-600">
          One moment.
        </p>
      )}
    </SignInFrame>
  )
}
