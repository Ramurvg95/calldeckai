import { screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { describe, expect, it } from 'vitest'
import { memberHandlers } from '../test/fixtures.ts'
import { renderApp } from '../test/renderApp.tsx'
import { server } from '../test/server.ts'

const signedIn = { token: 'good-token' }

const emptyList = () => http.get('/api/conversations', () => HttpResponse.json({ items: [], nextCursor: null }))

// dashboard-redesign task 1.2: the app shell (design V2, spec "One layout for every signed-in page").
describe('app shell', () => {
  it('marks the current page for assistive technology', async () => {
    server.use(...memberHandlers(), emptyList())
    renderApp('/calls', signedIn)

    const nav = await screen.findByRole('navigation', { name: 'Main' })

    expect(within(nav).getByRole('link', { name: 'Calls' })).toHaveAttribute('aria-current', 'page')
    expect(within(nav).getByRole('link', { name: 'Calendar' })).not.toHaveAttribute('aria-current')
    expect(within(nav).getByRole('link', { name: 'Overview' })).not.toHaveAttribute('aria-current')
  })

  it('opens the phone menu from its button and closes it with Escape', async () => {
    server.use(...memberHandlers(), emptyList())
    renderApp('/calls', signedIn)

    const button = await screen.findByRole('button', { name: 'Open menu' })
    expect(button).toHaveAttribute('aria-expanded', 'false')
    expect(screen.queryByRole('navigation', { name: 'Menu' })).not.toBeInTheDocument()

    button.focus()
    await userEvent.keyboard('{Enter}')
    const menu = screen.getByRole('navigation', { name: 'Menu' })
    expect(screen.getByRole('button', { name: 'Close menu' })).toHaveAttribute('aria-expanded', 'true')
    expect(within(menu).getByRole('link', { name: 'Calendar' })).toBeInTheDocument()

    await userEvent.keyboard('{Escape}')
    expect(screen.queryByRole('navigation', { name: 'Menu' })).not.toBeInTheDocument()
  })

  it('closes the phone menu after navigating', async () => {
    server.use(...memberHandlers(), emptyList(), http.get('/api/calendar', () => HttpResponse.json({ connected: false, provider: null, calendarId: null, calendarName: null, status: null, connectedAtUtc: null })))
    renderApp('/calls', signedIn)

    await userEvent.click(await screen.findByRole('button', { name: 'Open menu' }))
    await userEvent.click(within(screen.getByRole('navigation', { name: 'Menu' })).getByRole('link', { name: 'Calendar' }))

    expect(await screen.findByRole('heading', { name: 'Calendar' })).toBeInTheDocument()
    expect(screen.queryByRole('navigation', { name: 'Menu' })).not.toBeInTheDocument()
  })

  it('shows the business name and signs out', async () => {
    server.use(...memberHandlers(), emptyList())
    renderApp('/calls', signedIn)

    expect(await screen.findByText('Main Street Home Services')).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Sign out' }))

    expect(await screen.findByRole('heading', { name: 'Sign in to Dispatch AI' })).toBeInTheDocument()
  })
})
