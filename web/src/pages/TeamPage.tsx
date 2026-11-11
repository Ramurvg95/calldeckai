import { useMemo } from 'react'
import { useApi } from '../api/context.ts'
import { useBusiness } from '../business/context.ts'
import { TeamPanel, type TeamActions } from '../team/TeamPanel.tsx'

/** The business's team (business-team spec): owners invite and remove people; staff see who is on it. */
export function TeamPage() {
  const api = useApi()
  const { role, businessName, timeZone } = useBusiness()
  const actions = useMemo<TeamActions>(
    () => ({
      load: (opts) => api.getTeam(opts),
      invite: (email, inviteRole) => api.invite(email, inviteRole),
      resend: (inviteId) => api.resendInvitation(inviteId),
      revoke: (inviteId) => api.revokeInvitation(inviteId),
      remove: (userId) => api.removeMember(userId),
    }),
    [api],
  )

  return (
    <section className="space-y-6">
      <header>
        <h1 className="text-2xl font-semibold tracking-tight">Team</h1>
        <p className="mt-1 text-sm text-slate-600">
          {role === 'owner'
            ? `Who can see ${businessName ?? 'this business'}. Invite staff to see calls, or another owner to manage everything.`
            : `Who can see ${businessName ?? 'this business'}. Only an owner can invite or remove people.`}
        </p>
      </header>
      <TeamPanel actions={actions} canEdit={role === 'owner'} defaultRole="staff" timeZone={timeZone} />
    </section>
  )
}
