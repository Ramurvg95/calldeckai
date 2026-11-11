import { useEffect, useId, useState, type FormEvent } from 'react'
import { ApiError, UnauthorizedError } from '../api/client.ts'
import type { InvitationStatus, InvitationView, MemberRole, SentInvitation, Team, TeamMember } from '../api/types.ts'
import { Button } from '../components/Button.tsx'
import { Card } from '../components/Card.tsx'
import { Icon } from '../components/Icon.tsx'
import { Skeleton } from '../components/Skeleton.tsx'
import { StatusPill, type Tone } from '../components/StatusPill.tsx'
import { formatLocalDateTime } from '../format.ts'

/** What the panel can do: the member's own team (/api/team) or any business's from the admin area. */
export interface TeamActions {
  load: (opts: { signal: AbortSignal }) => Promise<Team>
  invite: (email: string, role: MemberRole) => Promise<SentInvitation>
  resend: (inviteId: string) => Promise<SentInvitation>
  revoke: (inviteId: string) => Promise<unknown>
  /** Absent: members cannot be removed here (the admin area). */
  remove?: (userId: string) => Promise<unknown>
}

const statusTones: Record<InvitationStatus, Tone> = { pending: 'info', accepted: 'success', revoked: 'neutral', expired: 'urgent' }

const roleLabel = (role: MemberRole) => (role === 'owner' ? 'Owner' : 'Staff')

function message(failure: unknown, fallback: string): string {
  return failure instanceof ApiError && [400, 404, 409].includes(failure.status) ? failure.message : fallback
}

/**
 * A business's members and invitations (business-team spec, tenant-onboarding design O6). With `canEdit`, owners (or
 * admins) invite, re-send, revoke and remove; without it, the team is shown read-only.
 */
export function TeamPanel({ actions, canEdit, defaultRole, timeZone }: { actions: TeamActions; canEdit: boolean; defaultRole: MemberRole; timeZone: string | null }) {
  const [attempt, setAttempt] = useState(0)
  const [team, setTeam] = useState<Team | null>(null)
  const [loadFailed, setLoadFailed] = useState(false)
  const [notice, setNotice] = useState<{ tone: 'error' | 'success'; text: string } | null>(null)
  const [sent, setSent] = useState<SentInvitation | null>(null)

  useEffect(() => {
    const controller = new AbortController()
    actions.load({ signal: controller.signal }).then(
      (loaded) => {
        setTeam(loaded)
        setLoadFailed(false)
      },
      (failure: unknown) => {
        if (!(failure instanceof UnauthorizedError) && !controller.signal.aborted) {
          setLoadFailed(true)
        }
      },
    )
    return () => controller.abort()
  }, [actions, attempt])

  const reload = () => setAttempt((n) => n + 1)

  async function run(action: () => Promise<unknown>, success: string, fallback: string) {
    setNotice(null)
    try {
      await action()
      setNotice({ tone: 'success', text: success })
      reload()
    } catch (failure: unknown) {
      if (!(failure instanceof UnauthorizedError)) {
        setNotice({ tone: 'error', text: message(failure, fallback) })
      }
    }
  }

  if (loadFailed) {
    return (
      <div role="alert" className="space-y-3 rounded-xl border border-safety-border bg-safety-bg p-5">
        <p className="text-safety-fg">The team could not be loaded.</p>
        <Button onClick={reload}>Try again</Button>
      </div>
    )
  }

  if (!team) {
    return <Skeleton label="Loading the team…" lines={4} />
  }

  return (
    <div className="space-y-6">
      {notice && (
        <p
          role={notice.tone === 'error' ? 'alert' : 'status'}
          className={`rounded-xl border px-4 py-3 text-sm ${notice.tone === 'error' ? 'border-safety-border bg-safety-bg text-safety-fg' : 'border-success-border bg-success-bg text-success-fg'}`}
        >
          {notice.text}
        </p>
      )}

      {canEdit && (
        <InviteForm
          defaultRole={defaultRole}
          onSent={(result) => {
            setNotice(null)
            setSent(result)
            reload()
          }}
          invite={actions.invite}
        />
      )}
      {sent && <SentLink sent={sent} onClose={() => setSent(null)} />}

      <Card title="Members" padded={false}>
        {team.members.length === 0 ? (
          <p className="px-5 py-6 text-sm text-slate-600">No one has joined yet.</p>
        ) : (
          <ul className="divide-y divide-slate-100">
            {team.members.map((member) => (
              <MemberRow
                key={member.userId}
                member={member}
                timeZone={timeZone}
                onRemove={canEdit && actions.remove ? () => run(() => actions.remove!(member.userId), `${member.email ?? 'The member'} was removed.`, 'The member could not be removed.') : undefined}
              />
            ))}
          </ul>
        )}
      </Card>

      <Card title="Invitations" padded={false}>
        {team.invitations.length === 0 ? (
          <p className="px-5 py-6 text-sm text-slate-600">No invitations yet.</p>
        ) : (
          <ul className="divide-y divide-slate-100">
            {team.invitations.map((invitation) => (
              <InvitationRow
                key={invitation.inviteId}
                invitation={invitation}
                timeZone={timeZone}
                canEdit={canEdit}
                onResend={async () => {
                  setNotice(null)
                  try {
                    setSent(await actions.resend(invitation.inviteId))
                    reload()
                  } catch (failure: unknown) {
                    if (!(failure instanceof UnauthorizedError)) {
                      setNotice({ tone: 'error', text: message(failure, 'The invitation could not be re-sent.') })
                    }
                  }
                }}
                onRevoke={() => run(() => actions.revoke(invitation.inviteId), `The invitation to ${invitation.email} was revoked.`, 'The invitation could not be revoked.')}
              />
            ))}
          </ul>
        )}
      </Card>
    </div>
  )
}

function MemberRow({ member, timeZone, onRemove }: { member: TeamMember; timeZone: string | null; onRemove?: () => Promise<void> }) {
  const [confirming, setConfirming] = useState(false)
  const name = member.email ?? `Member ${member.userId}`
  return (
    <li className="flex flex-wrap items-center justify-between gap-3 px-5 py-3">
      <span className="min-w-0">
        <span className="block truncate text-sm font-medium text-slate-900">
          {name}
          {member.you && <span className="ml-2 text-xs font-normal text-slate-500">(you)</span>}
        </span>
        <span className="block text-xs text-slate-500">{member.joinedAtUtc ? `Joined ${formatLocalDateTime(member.joinedAtUtc, timeZone)}` : 'Joined before invitations'}</span>
      </span>
      <span className="flex items-center gap-2">
        <StatusPill tone={member.role === 'owner' ? 'info' : 'neutral'} label={roleLabel(member.role)} />
        {onRemove && !confirming && (
          <Button variant="ghost" aria-label={`Remove ${name}`} onClick={() => setConfirming(true)}>
            Remove
          </Button>
        )}
      </span>
      {onRemove && confirming && (
        <div role="group" aria-label={`Remove ${name}?`} className="flex w-full flex-wrap items-center justify-between gap-2 rounded-lg bg-safety-bg px-3 py-2 text-sm text-safety-fg">
          <span>
            Remove {name}? {member.you ? 'You lose access straight away.' : 'They lose access straight away.'}
          </span>
          <span className="flex gap-2">
            <Button
              variant="primary"
              onClick={() => {
                setConfirming(false)
                void onRemove()
              }}
            >
              Remove
            </Button>
            <Button onClick={() => setConfirming(false)}>Cancel</Button>
          </span>
        </div>
      )}
    </li>
  )
}

function InvitationRow({
  invitation,
  timeZone,
  canEdit,
  onResend,
  onRevoke,
}: {
  invitation: InvitationView
  timeZone: string | null
  canEdit: boolean
  onResend: () => Promise<void>
  onRevoke: () => Promise<void>
}) {
  const open = invitation.status === 'pending' || invitation.status === 'expired'
  return (
    <li className="flex flex-wrap items-center justify-between gap-3 px-5 py-3">
      <span className="min-w-0">
        <span className="block truncate text-sm font-medium text-slate-900">{invitation.email}</span>
        <span className="block text-xs text-slate-500">
          {roleLabel(invitation.role)} ·{' '}
          {invitation.status === 'accepted' && invitation.acceptedAtUtc
            ? `Joined ${formatLocalDateTime(invitation.acceptedAtUtc, timeZone)}`
            : invitation.status === 'expired'
              ? `Expired ${formatLocalDateTime(invitation.expiresAtUtc, timeZone)}`
              : `Expires ${formatLocalDateTime(invitation.expiresAtUtc, timeZone)}`}
          {open && !invitation.emailSent && <span className="text-urgent-fg"> · Email not sent</span>}
        </span>
      </span>
      <span className="flex items-center gap-2">
        <StatusPill tone={statusTones[invitation.status]} label={invitation.status.charAt(0).toUpperCase() + invitation.status.slice(1)} />
        {canEdit && open && (
          <>
            <Button variant="ghost" aria-label={`Re-send the invitation to ${invitation.email}`} onClick={() => void onResend()}>
              Re-send
            </Button>
            {invitation.status === 'pending' && (
              <Button variant="ghost" aria-label={`Revoke the invitation to ${invitation.email}`} onClick={() => void onRevoke()}>
                Revoke
              </Button>
            )}
          </>
        )}
      </span>
    </li>
  )
}

function InviteForm({ defaultRole, invite, onSent }: { defaultRole: MemberRole; invite: TeamActions['invite']; onSent: (sent: SentInvitation) => void }) {
  const emailId = useId()
  const roleId = useId()
  const errorId = useId()
  const [email, setEmail] = useState('')
  const [role, setRole] = useState<MemberRole>(defaultRole)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)

  async function submit(event: FormEvent) {
    event.preventDefault()
    setBusy(true)
    setError(null)
    try {
      onSent(await invite(email.trim(), role))
      setEmail('')
    } catch (failure: unknown) {
      if (!(failure instanceof UnauthorizedError)) {
        const errors = (failure instanceof ApiError ? (failure.problem as { errors?: Record<string, string[]> } | null)?.errors : undefined) ?? {}
        setError(errors.email?.[0] ?? message(failure, 'The invitation could not be sent.'))
      }
    } finally {
      setBusy(false)
    }
  }

  return (
    <Card title="Invite someone">
      <form onSubmit={(e) => void submit(e)} className="flex flex-wrap items-end gap-3">
        <div className="min-w-0 flex-1 basis-64">
          <label htmlFor={emailId} className="block text-sm font-medium text-slate-800">
            Email address
          </label>
          <input
            id={emailId}
            type="email"
            required
            value={email}
            onChange={(e) => setEmail(e.target.value)}
            aria-invalid={error ? true : undefined}
            aria-describedby={error ? errorId : undefined}
            className="mt-1.5 block w-full rounded-lg border border-slate-300 bg-white px-3 py-2 text-sm shadow-sm focus:border-brand-600"
          />
        </div>
        <div>
          <label htmlFor={roleId} className="block text-sm font-medium text-slate-800">
            Role
          </label>
          <select
            id={roleId}
            value={role}
            onChange={(e) => setRole(e.target.value as MemberRole)}
            className="mt-1.5 block rounded-lg border border-slate-300 bg-white px-3 py-2 text-sm shadow-sm"
          >
            <option value="staff">Staff: calls and calendar</option>
            <option value="owner">Owner: everything, including settings</option>
          </select>
        </div>
        <Button type="submit" variant="primary" disabled={busy}>
          {busy ? 'Sending…' : 'Send invitation'}
        </Button>
        {error && (
          <p id={errorId} role="alert" className="w-full text-sm text-safety-fg">
            {error}
          </p>
        )}
      </form>
    </Card>
  )
}

/** The join link of a new or re-sent invitation: shown once, so it can be passed on if the email does not arrive. */
function SentLink({ sent, onClose }: { sent: SentInvitation; onClose: () => void }) {
  const linkId = useId()
  const [copied, setCopied] = useState(false)
  return (
    <div role="status" className="space-y-3 rounded-xl border border-success-border bg-success-bg p-5 text-sm text-success-fg">
      <p className="flex items-center gap-2 font-medium">
        <Icon name={sent.invitation.emailSent ? 'check' : 'alert'} className="h-4 w-4" />
        {sent.invitation.emailSent
          ? `Invitation emailed to ${sent.invitation.email}.`
          : `The email to ${sent.invitation.email} could not be sent. Send them this link another way.`}
      </p>
      <div>
        <label htmlFor={linkId} className="block text-xs font-medium text-slate-700">
          Join link (shown only now; it works once and expires in 7 days)
        </label>
        <div className="mt-1 flex flex-wrap gap-2">
          <input id={linkId} readOnly value={sent.link} className="min-w-0 flex-1 rounded-lg border border-slate-300 bg-white px-3 py-2 font-mono text-xs text-slate-800" />
          <Button
            onClick={() => {
              void navigator.clipboard?.writeText(sent.link).then(
                () => setCopied(true),
                () => setCopied(false),
              )
            }}
          >
            {copied ? 'Copied' : 'Copy link'}
          </Button>
          <Button variant="ghost" onClick={onClose}>
            Done
          </Button>
        </div>
      </div>
    </div>
  )
}
