import { render, screen } from '@testing-library/react'
import { MemoryRouter } from 'react-router'
import { describe, expect, it } from 'vitest'
import { Button, ButtonLink } from './Button.tsx'
import { Card } from './Card.tsx'
import { EmptyState } from './EmptyState.tsx'
import { Icon } from './Icon.tsx'
import { Skeleton } from './Skeleton.tsx'
import { Stat } from './Stat.tsx'
import { OutcomePill, SafetyPill, StatusPill, UrgencyPill } from './StatusPill.tsx'

// dashboard-redesign task 1.1: the shared components' roles and text.
describe('status pills', () => {
  it('always carry their words, with a decorative icon', () => {
    const { container } = render(<SafetyPill level="escalated" />)

    expect(screen.getByText('Safety escalation')).toBeVisible()
    expect(container.querySelector('svg')).toHaveAttribute('aria-hidden', 'true')
  })

  it('show the same words for outcomes, urgency and safety everywhere', () => {
    render(
      <>
        <OutcomePill outcome="booked" />
        <OutcomePill outcome={null} />
        <UrgencyPill urgency="urgent" />
        <SafetyPill level="review" />
      </>,
    )

    expect(screen.getByText('Booked')).toBeInTheDocument()
    expect(screen.getByText('In progress')).toBeInTheDocument()
    expect(screen.getByText('Urgent')).toBeInTheDocument()
    expect(screen.getByText('Safety review')).toBeInTheDocument()
  })

  it('show nothing without a level or urgency', () => {
    const { container } = render(
      <>
        <SafetyPill level={null} />
        <UrgencyPill urgency={null} />
      </>,
    )

    expect(container).toBeEmptyDOMElement()
  })

  it('use the tone colours from the theme', () => {
    render(<StatusPill tone="safety" label="x" />)

    expect(screen.getByText('x')).toHaveClass('bg-safety-bg', 'text-safety-fg')
  })
})

describe('layout components', () => {
  it('a titled card is a region named by its title', () => {
    render(<Card title="Email alerts">content</Card>)

    expect(screen.getByRole('region', { name: 'Email alerts' })).toHaveTextContent('content')
  })

  it('a skeleton is announced with its label', () => {
    render(<Skeleton label="Loading calls…" />)

    expect(screen.getByRole('status')).toHaveTextContent('Loading calls…')
  })

  it('an empty state has a title and an explanation', () => {
    render(<EmptyState title="No calls yet">Calls appear here.</EmptyState>)

    expect(screen.getByText('No calls yet')).toBeVisible()
    expect(screen.getByText('Calls appear here.')).toBeVisible()
  })

  it('a stat is a term and its value', () => {
    render(
      <dl>
        <Stat label="Calls" value="7" icon="phone" />
      </dl>,
    )

    expect(screen.getByRole('term')).toHaveTextContent('Calls')
    expect(screen.getByRole('definition')).toHaveTextContent('7')
  })

  it('buttons default to type button, and links navigate', () => {
    render(
      <MemoryRouter>
        <Button>Retry</Button>
        <ButtonLink to="/calls">All calls</ButtonLink>
      </MemoryRouter>,
    )

    expect(screen.getByRole('button', { name: 'Retry' })).toHaveAttribute('type', 'button')
    expect(screen.getByRole('link', { name: 'All calls' })).toHaveAttribute('href', '/calls')
  })

  it('an icon with a title is an image with that name', () => {
    render(<Icon name="phone" title="Phone" />)

    expect(screen.getByRole('img', { name: 'Phone' })).toBeInTheDocument()
  })
})
