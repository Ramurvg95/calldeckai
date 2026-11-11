import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { describe, expect, it } from 'vitest'
import type { InvitationView, Me, SentInvitation, Team } from '../api/types.ts'
import { demoBusiness, memberHandlers } from '../test/fixtures.ts'
import { renderApp } from '../test/renderApp.tsx'
import { server } from '../test/server.ts'

const signedIn = { token: 'good-token' }

const pending: InvitationView = {
  inviteId: 'a'.repeat(32),
  email: 'tech@rapid.example',
  role: 'staff',
  status: 'pending',
  sentAtUtc: '2026-11-10T15:00:00Z',
  expiresAtUtc: '2026-11-17T15:00:00Z', // 9:00 AM in Chicago
  emailSent: true,
  acceptedAtUtc: null,
}

const team: Team = {
  members: [
    { userId: 'demo-owner', email: 'owner@rapid.example', role: 'owner', joinedAtUtc: '2026-11-10T16:00:00Z', you: true },
    { userId: 'staff-1', email: 'helper@rapid.example', role: 'staff', joinedAtUtc: '2026-11-11T16:00:00Z', you: false },
  ],
  invitations: [pending, { ...pending, inviteId: 'b'.repeat(32), email: 'old@rapid.example', status: 'accepted', acceptedAtUtc: '2026-11-11T16:00:00Z' }],
}

/** Serves the team and records every change. */
function teamApi(current: Team = team, me: Me = demoBusiness) {
  const calls: string[] = []
  server.use(
    ...memberHandlers(me),
    http.get('/api/team', () => HttpResponse.json(current)),
    http.post('/api/team/invitations', async ({ request }) => {
      const body = (await request.json()) as { email: string; role: string }
      calls.push(`invite ${body.email} ${body.role}`)
      return HttpResponse.json<SentInvitation>({ invitation: { ...pending, email: body.email, role: body.role as 'staff' }, link: 'http://localhost:5173/join?code=new-code' }, { status: 201 })
    }),
    http.post('/api/team/invitations/:id/resend', ({ params }) => {
      calls.push(`resend ${String(params.id)}`)
      return HttpResponse.json<SentInvitation>({ invitation: { ...pending, emailSent: false }, link: 'http://localhost:5173/join?code=resent-code' })
    }),
    http.delete('/api/team/invitations/:id', ({ params }) => {
      calls.push(`revoke ${String(params.id)}`)
      return new HttpResponse(null, { status: 204 })
    }),
    http.delete('/api/team/members/:id', ({ params }) => {
      calls.push(`remove ${String(params.id)}`)
      return params.id === 'demo-owner'
        ? HttpResponse.json({ title: 'A business needs at least one owner. Make someone else an owner first.' }, { status: 409 })
        : new HttpResponse(null, { status: 204 })
    }),
  )
  return calls
}

async function openTeam() {
  renderApp('/team', signedIn)
  return within(await screen.findByRole('region', { name: 'Members' }))
}

// tenant-onboarding task 5.3: the Team page (business-team spec).
describe('team page', () => {
  it('lists members and invitations', async () => {
    teamApi()
    const members = await openTeam()

    expect(members.getByText('owner@rapid.example')).toBeInTheDocument()
    expect(members.getByText('(you)')).toBeInTheDocument()
    expect(members.getByText('helper@rapid.example')).toBeInTheDocument()
    const invitations = within(screen.getByRole('region', { name: 'Invitations' }))
    expect(invitations.getByText('tech@rapid.example')).toBeInTheDocument()
    expect(invitations.getByText(/Expires Nov 17, 2026, 9:00 AM/)).toBeInTheDocument()
    expect(invitations.getByText('Accepted')).toBeInTheDocument()
    expect(invitations.queryByRole('button', { name: 'Revoke the invitation to old@rapid.example' })).not.toBeInTheDocument()
  })

  it('invites someone as staff by default and shows the link once', async () => {
    const calls = teamApi()
    await openTeam()

    await userEvent.type(screen.getByLabelText('Email address'), 'new@rapid.example')
    await userEvent.click(screen.getByRole('button', { name: 'Send invitation' }))

    expect(await screen.findByText('Invitation emailed to new@rapid.example.')).toBeInTheDocument()
    expect(calls).toEqual(['invite new@rapid.example staff'])
    expect(screen.getByLabelText(/Join link/)).toHaveValue('http://localhost:5173/join?code=new-code')
    await userEvent.click(screen.getByRole('button', { name: 'Done' }))
    expect(screen.queryByLabelText(/Join link/)).not.toBeInTheDocument()
  })

  it('invites another owner when chosen', async () => {
    const calls = teamApi()
    await openTeam()

    await userEvent.type(screen.getByLabelText('Email address'), 'partner@rapid.example')
    await userEvent.selectOptions(screen.getByLabelText('Role'), 'owner')
    await userEvent.click(screen.getByRole('button', { name: 'Send invitation' }))

    await waitFor(() => expect(calls).toEqual(['invite partner@rapid.example owner']))
  })

  it("shows the server's message for a bad address", async () => {
    teamApi()
    server.use(
      http.post('/api/team/invitations', () =>
        HttpResponse.json({ title: 'Some values are not valid. Nothing was sent.', errors: { email: ["'x@y' is not a valid email address."] } }, { status: 400 }),
      ),
    )
    await openTeam()

    await userEvent.type(screen.getByLabelText('Email address'), 'x@y.z')
    await userEvent.click(screen.getByRole('button', { name: 'Send invitation' }))

    expect(await screen.findByRole('alert')).toHaveTextContent("'x@y' is not a valid email address.")
  })

  it('re-sends an invitation, and says when the email could not be sent', async () => {
    const calls = teamApi()
    await openTeam()

    await userEvent.click(screen.getByRole('button', { name: 'Re-send the invitation to tech@rapid.example' }))

    expect(await screen.findByText(/could not be sent\. Send them this link another way\./)).toBeInTheDocument()
    expect(screen.getByLabelText(/Join link/)).toHaveValue('http://localhost:5173/join?code=resent-code')
    expect(calls).toEqual([`resend ${'a'.repeat(32)}`])
  })

  it('revokes an invitation', async () => {
    const calls = teamApi()
    await openTeam()

    await userEvent.click(screen.getByRole('button', { name: 'Revoke the invitation to tech@rapid.example' }))

    expect(await screen.findByRole('status')).toHaveTextContent('The invitation to tech@rapid.example was revoked.')
    expect(calls).toEqual([`revoke ${'a'.repeat(32)}`])
  })

  it('removes a member after asking, and can cancel', async () => {
    const calls = teamApi()
    const members = await openTeam()

    await userEvent.click(members.getByRole('button', { name: 'Remove helper@rapid.example' }))
    const confirm = members.getByRole('group', { name: 'Remove helper@rapid.example?' })
    expect(confirm).toHaveTextContent('They lose access straight away.')
    await userEvent.click(within(confirm).getByRole('button', { name: 'Cancel' }))
    expect(calls).toEqual([])

    await userEvent.click(members.getByRole('button', { name: 'Remove helper@rapid.example' }))
    await userEvent.click(within(members.getByRole('group', { name: 'Remove helper@rapid.example?' })).getByRole('button', { name: 'Remove' }))

    expect(await screen.findByRole('status')).toHaveTextContent('helper@rapid.example was removed.')
    expect(calls).toEqual(['remove staff-1'])
  })

  it('explains why the last owner cannot be removed', async () => {
    teamApi()
    const members = await openTeam()

    await userEvent.click(members.getByRole('button', { name: 'Remove owner@rapid.example' }))
    await userEvent.click(within(members.getByRole('group', { name: 'Remove owner@rapid.example?' })).getByRole('button', { name: 'Remove' }))

    expect(await screen.findByRole('alert')).toHaveTextContent('A business needs at least one owner. Make someone else an owner first.')
  })

  it('shows staff the team read-only', async () => {
    teamApi(team, { ...demoBusiness, role: 'staff' })
    await openTeam()

    expect(screen.queryByRole('region', { name: 'Invite someone' })).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: /^Remove/ })).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: /^Re-send|^Revoke/ })).not.toBeInTheDocument()
    expect(screen.getByText(/Only an owner can invite or remove people/)).toBeInTheDocument()
  })
})
