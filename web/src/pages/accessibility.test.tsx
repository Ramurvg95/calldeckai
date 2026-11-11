import { screen } from '@testing-library/react'
import { http, HttpResponse } from 'msw'
import { describe, expect, it } from 'vitest'
import { call, detail, meHandler, overview, overviewHandler } from '../test/fixtures.ts'
import { renderApp } from '../test/renderApp.tsx'
import { server } from '../test/server.ts'

const signedIn = { token: 'good-token' }

/** Heading levels in document order. */
function headingLevels(): number[] {
  return [...document.querySelectorAll('h1, h2, h3, h4, h5, h6')].map((h) => Number(h.tagName[1]))
}

function expectAccessible() {
  // Every button and link has an accessible name.
  for (const role of ['button', 'link'] as const) {
    const all = screen.queryAllByRole(role)
    expect(screen.queryAllByRole(role, { name: /\S/ })).toHaveLength(all.length)
  }

  // Headings start at level 1 and never skip a level going down.
  const levels = headingLevels()
  expect(levels[0]).toBe(1)
  levels.forEach((level, i) => {
    if (i > 0) {
      expect(level - levels[i - 1]!).toBeLessThanOrEqual(1)
    }
  })

  // Every form control has a label.
  for (const control of document.querySelectorAll('input, select, textarea')) {
    expect((control as HTMLInputElement).labels?.length || control.getAttribute('aria-label')).toBeTruthy()
  }
}

// dashboard-redesign task 5.2: headings, names and labels on every page (spec "Pages are accessible").
describe('accessibility', () => {
  it('sign-in', async () => {
    renderApp('/sign-in')
    await screen.findByRole('heading', { name: 'Sign in to Dispatch AI' })
    expectAccessible()
  })

  it('overview', async () => {
    server.use(
      meHandler(),
      overviewHandler(
        overview({
          week: { calls: 1, booked: 1, callbacks: 0, safety: 0, abandoned: 0, afterHours: 0, averageReplyMs: 2000 },
          recent: [call()],
          followUp: [{ id: 'conv-1', startedAtUtc: '2026-11-30T15:00:00Z', reason: 'callback_requested', callerName: 'Ram', callerNumber: '***6295', problem: null }],
        }),
      ),
    )
    renderApp('/', signedIn)
    await screen.findByRole('region', { name: 'Needs follow-up' })
    expectAccessible()
  })

  it('calls', async () => {
    server.use(meHandler(), http.get('/api/conversations', () => HttpResponse.json({ items: [call({ outcome: 'safety_escalated', safetyFlags: ['life_safety'] })], nextCursor: 'c' })))
    renderApp('/calls?q=ram', signedIn)
    await screen.findByRole('table')
    expectAccessible()
  })

  it('call detail', async () => {
    server.use(
      meHandler(),
      http.get('/api/conversations/:id', () =>
        HttpResponse.json(detail({ notifications: [{ kind: 'urgent_booking', status: 'sent', sentAtUtc: '2026-11-30T15:02:00Z', recipients: 1, reason: null }] })),
      ),
    )
    renderApp('/conversations/conv-1', signedIn)
    await screen.findByRole('region', { name: 'Transcript' })
    expectAccessible()
  })

  it('calendar', async () => {
    server.use(
      meHandler(),
      http.get('/api/calendar', () => HttpResponse.json({ connected: false, provider: null, calendarId: null, calendarName: null, status: null, connectedAtUtc: null })),
    )
    renderApp('/calendar', signedIn)
    await screen.findByRole('button', { name: 'Connect Google Calendar' })
    expectAccessible()
  })

  it('settings', async () => {
    const hours = [
      { day: 'monday', opens: '08:00', closes: '12:00' },
      { day: 'monday', opens: '13:00', closes: '17:00' },
    ]
    server.use(
      meHandler(),
      http.get('/api/settings', () =>
        HttpResponse.json({
          version: 1,
          updatedAtUtc: null,
          updatedBy: null,
          greetingAsSpoken: '',
          limits: { businessName: 100, greeting: 300, serviceAreaDescription: 500, approvedGuidance: 2000, additionalInstructions: 1000, servicedPostalCodes: 500, notificationEmails: 5 },
          availableTrades: ['electrical', 'hvac', 'plumbing'],
          settings: {
            businessName: 'Main Street',
            timeZone: 'America/Chicago',
            hours,
            serviceAreaDescription: '',
            servicedPostalCodes: [],
            greeting: '',
            approvedGuidance: '',
            additionalInstructions: '',
            enabledTrades: ['plumbing'],
            notificationEmails: ['owner@example.com'],
            transferNumber: '+12175550199',
            transferHours: hours,
          },
        }),
      ),
    )
    renderApp('/settings', signedIn)
    await screen.findByRole('region', { name: 'Transfers' })
    expectAccessible()
  })
})
