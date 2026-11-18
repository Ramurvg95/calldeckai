import { describe, expect, it } from 'vitest'
import { dayProblems, intervalAt, postalCodeList, spokenGreeting, toForm, toSettings, type DayHours } from './form.ts'
import type { BusinessSettings } from '../api/types.ts'

const limits = { businessName: 100, greeting: 300 }

describe('settings form', () => {
  // The same cases as the server's AssistantBuilderTests.A_greeting_without_an_ai_disclosure_gets_one: the preview
  // must say what the call says.
  it.each([
    ['Thanks for calling. How can I help?', "Hi, you've reached the AI assistant for Main Street Plumbing. Thanks for calling. How can I help?"],
    ['Hello, this is the Main Street virtual assistant.', 'Hello, this is the Main Street virtual assistant.'],
    ["Hi! I'm an AI assistant. What's going on?", "Hi! I'm an AI assistant. What's going on?"],
    ["Thanks for calling, I'm AIDEN.", "Hi, you've reached the AI assistant for Main Street Plumbing. Thanks for calling, I'm AIDEN."],
    ['  Thanks   for\ncalling.  ', "Hi, you've reached the AI assistant for Main Street Plumbing. Thanks for calling."],
    ['', "Hi, you've reached the AI assistant for Main Street Plumbing."],
  ])('previews %j as the assistant says it', (greeting, expected) => {
    expect(spokenGreeting('Main Street Plumbing', greeting, limits)).toBe(expected)
  })

  it('reads postal codes typed on lines or with commas', () => {
    expect(postalCodeList('62701\n62702, 62703 ;62704\n\n')).toEqual(['62701', '62702', '62703', '62704'])
  })

  it('round-trips the API shape, Monday to Sunday', () => {
    const settings: BusinessSettings = {
      businessName: 'A',
      timeZone: 'America/Chicago',
      hours: [
        { day: 'monday', opens: '08:00', closes: '12:00' },
        { day: 'monday', opens: '13:00', closes: '17:00' },
        { day: 'friday', opens: '09:00', closes: '15:00' },
      ],
      serviceAreaDescription: '',
      servicedPostalCodes: ['62701'],
      greeting: '',
      approvedGuidance: '',
      additionalInstructions: '',
      enabledTrades: ['plumbing'],
      notificationEmails: [],
      transferNumber: null,
      transferHours: null,
      announceAi: false,
    }
    expect(toSettings(toForm(settings))).toEqual(settings)
    // natural-greeting: settings from a server without the field read as on.
    const older: BusinessSettings = { ...settings }
    delete older.announceAi
    expect(toSettings(toForm(older)).announceAi).toBe(true)
  })

  it('finds the day and interval of a server error on the flattened hours', () => {
    const days: DayHours[] = [
      { day: 'monday', intervals: [{ opens: '08:00', closes: '12:00' }, { opens: '13:00', closes: '17:00' }] },
      { day: 'tuesday', intervals: [] },
      { day: 'wednesday', intervals: [{ opens: '08:00', closes: '17:00' }] },
    ]
    expect(intervalAt(days, 1)).toEqual({ day: 'monday', interval: 1 })
    expect(intervalAt(days, 2)).toEqual({ day: 'wednesday', interval: 0 })
    expect(intervalAt(days, 3)).toBeNull()
  })

  it('points out hours that close before they open, and overlaps', () => {
    const problems = dayProblems({ day: 'monday', intervals: [{ opens: '17:00', closes: '08:00' }, { opens: '08:00', closes: '12:00' }, { opens: '11:00', closes: '14:00' }] })
    expect([...problems.intervals]).toEqual([[0, 'Closes must be after opens.']])
    expect(problems.overlap).toBe(true)
  })

  // phone-ordering task 5.1: typed values become whole cents and basis points; anything else, a value the server refuses.
  it.each([
    ['8.25', 825],
    ['0.07', 7],
    ['7.5%', 750],
    [' 10 ', 1000],
    ['lots', -1],
    ['', -1],
  ])('sends the tax rate %j as %i basis points', (typed, basisPoints) => {
    const base: BusinessSettings = {
      businessName: 'Hyderabadi House', timeZone: 'America/Chicago', hours: [], serviceAreaDescription: '', servicedPostalCodes: [], greeting: '',
      approvedGuidance: '', additionalInstructions: '', enabledTrades: [], notificationEmails: [], transferNumber: null, transferHours: null,
      businessType: 'restaurant', ordering: null,
    }
    const form = toForm(base)
    const sent = toSettings({ ...form, ordering: { ...form.ordering!, taxRatePercent: typed, maxTotalDollars: '19.99' } })
    expect(sent.ordering?.taxRateBasisPoints).toBe(basisPoints)
    expect(sent.ordering?.maxTotalCents).toBe(1999)
  })
})
