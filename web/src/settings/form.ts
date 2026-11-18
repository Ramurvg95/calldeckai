import type { BusinessSettings, OrderingSettings, SettingsHours, Weekday } from '../api/types.ts'

export const weekdays: Weekday[] = ['monday', 'tuesday', 'wednesday', 'thursday', 'friday', 'saturday', 'sunday']

export interface Interval {
  opens: string
  closes: string
}

/** One day of the week; no intervals means closed. */
export interface DayHours {
  day: Weekday
  intervals: Interval[]
}

/** The settings as the page edits them (business-settings design S4): hours by day, postal codes as text. */
export interface SettingsForm {
  businessName: string
  timeZone: string
  greeting: string
  announceAi: boolean
  serviceAreaDescription: string
  postalCodes: string
  enabledTrades: string[]
  approvedGuidance: string
  additionalInstructions: string
  notificationEmails: string[]
  transferNumber: string
  transferHoursMode: 'opening' | 'custom'
  hours: DayHours[]
  transferHours: DayHours[]
  /** Restaurants only (phone-ordering); null for home services. Numbers as typed, so a half-typed value stays. */
  ordering: OrderingForm | null
}

/** The phone-order settings as typed: the tax rate in percent and the largest order in dollars. */
export interface OrderingForm {
  acceptingOrders: boolean
  acceptOrdersAhead: boolean
  taxRatePercent: string
  prepMinutes: string
  lastOrderMinutesBeforeClose: string
  maxItems: string
  maxTotalDollars: string
}

/** The server's defaults, for a restaurant that has not set them yet. */
export const defaultOrdering: OrderingSettings = {
  acceptingOrders: true,
  taxRateBasisPoints: 0,
  prepMinutes: 20,
  lastOrderMinutesBeforeClose: 15,
  maxItems: 30,
  maxTotalCents: 30000,
  acceptOrdersAhead: false,
}

function toOrderingForm(o: OrderingSettings): OrderingForm {
  return {
    acceptingOrders: o.acceptingOrders,
    acceptOrdersAhead: o.acceptOrdersAhead ?? false, // saved before ordering-hours
    taxRatePercent: String(o.taxRateBasisPoints / 100),
    prepMinutes: String(o.prepMinutes),
    lastOrderMinutesBeforeClose: String(o.lastOrderMinutesBeforeClose),
    maxItems: String(o.maxItems),
    maxTotalDollars: String(o.maxTotalCents / 100),
  }
}

/**
 * A typed number, scaled and rounded to a whole number. Anything that is not a number becomes -1, which every
 * range refuses, so the server's message for that field is shown instead of a guess.
 */
function whole(text: string, scale = 1): number {
  const trimmed = text.trim().replace(/[$%,]/g, '')
  const value = trimmed.length > 0 ? Number(trimmed) : Number.NaN
  return Number.isFinite(value) ? Math.round(value * scale) : -1
}

function toOrdering(o: OrderingForm): OrderingSettings {
  return {
    acceptingOrders: o.acceptingOrders,
    acceptOrdersAhead: o.acceptOrdersAhead,
    taxRateBasisPoints: whole(o.taxRatePercent, 100),
    prepMinutes: whole(o.prepMinutes),
    lastOrderMinutesBeforeClose: whole(o.lastOrderMinutesBeforeClose),
    maxItems: whole(o.maxItems),
    maxTotalCents: whole(o.maxTotalDollars, 100),
  }
}

export const defaultInterval: Interval = { opens: '08:00', closes: '17:00' }

function byDay(hours: SettingsHours[]): DayHours[] {
  return weekdays.map((day) => ({ day, intervals: hours.filter((h) => h.day === day).map(({ opens, closes }) => ({ opens, closes })) }))
}

export function toForm(settings: BusinessSettings): SettingsForm {
  return {
    businessName: settings.businessName,
    timeZone: settings.timeZone,
    greeting: settings.greeting,
    announceAi: settings.announceAi ?? true,
    serviceAreaDescription: settings.serviceAreaDescription,
    postalCodes: settings.servicedPostalCodes.join(', '),
    enabledTrades: [...settings.enabledTrades],
    approvedGuidance: settings.approvedGuidance,
    additionalInstructions: settings.additionalInstructions,
    notificationEmails: [...settings.notificationEmails],
    transferNumber: settings.transferNumber ?? '',
    transferHoursMode: settings.transferHours ? 'custom' : 'opening',
    hours: byDay(settings.hours),
    transferHours: byDay(settings.transferHours ?? settings.hours),
    ordering: settings.businessType === 'restaurant' ? toOrderingForm(settings.ordering ?? defaultOrdering) : null,
  }
}

/** Postal codes typed one per line or separated by commas or spaces. */
export function postalCodeList(text: string): string[] {
  return text
    .split(/[\s,;]+/)
    .map((code) => code.trim())
    .filter((code) => code.length > 0)
}

function flatten(days: DayHours[]): SettingsHours[] {
  return days.flatMap(({ day, intervals }) => intervals.map(({ opens, closes }) => ({ day, opens, closes })))
}

export function toSettings(form: SettingsForm): BusinessSettings {
  const transferNumber = form.transferNumber.trim()
  return {
    businessName: form.businessName,
    timeZone: form.timeZone,
    hours: flatten(form.hours),
    serviceAreaDescription: form.serviceAreaDescription,
    servicedPostalCodes: postalCodeList(form.postalCodes),
    greeting: form.greeting,
    announceAi: form.announceAi,
    approvedGuidance: form.approvedGuidance,
    additionalInstructions: form.additionalInstructions,
    enabledTrades: form.enabledTrades,
    notificationEmails: form.notificationEmails,
    transferNumber: transferNumber.length > 0 ? transferNumber : null,
    transferHours: form.transferHoursMode === 'custom' ? flatten(form.transferHours) : null,
    ...(form.ordering ? { ordering: toOrdering(form.ordering) } : {}),
  }
}

/**
 * Where the server's error on interval `index` of the flattened list (`hours[index]`) is on the page: the day and the
 * interval within it. The page sends intervals Monday to Sunday, in the order shown.
 */
export function intervalAt(days: DayHours[], index: number): { day: Weekday; interval: number } | null {
  let i = index
  for (const { day, intervals } of days) {
    if (i < intervals.length) {
      return { day, interval: i }
    }
    i -= intervals.length
  }
  return null
}

/** Problems the page can show at once (design S5); the server stays the authority. Keyed by interval index. */
export function dayProblems(day: DayHours): { intervals: Map<number, string>; overlap: boolean } {
  const intervals = new Map<number, string>()
  day.intervals.forEach((interval, i) => {
    if (interval.opens && interval.closes && interval.closes <= interval.opens) {
      intervals.set(i, 'Closes must be after opens.')
    }
  })
  const sorted = [...day.intervals.filter((_, i) => !intervals.has(i))].sort((a, b) => a.opens.localeCompare(b.opens))
  const overlap = sorted.some((interval, i) => i > 0 && interval.opens < sorted[i - 1]!.closes)
  return { intervals, overlap }
}

const disclosesAi = /\b(AI|A\.I\.|artificial intelligence|virtual assistant)\b/i

function oneLine(text: string, maxLength: number): string {
  return text.trim().slice(0, maxLength).replace(/\s+/g, ' ').trim()
}

/**
 * The assistant's first words, as the server builds them (AssistantPromptBuilder.SpokenGreeting): the greeting, with
 * the AI disclosure in front when it does not say it is an AI, unless the business switched that off. A preview while
 * typing; the saved greeting is the server's.
 */
export function spokenGreeting(
  businessName: string,
  greeting: string,
  limits: { businessName: number; greeting: number },
  announceAi = true,
): string {
  const spoken = oneLine(greeting, limits.greeting)
  if (!announceAi) {
    return spoken.length > 0 ? spoken : `Thanks for calling ${oneLine(businessName, limits.businessName)}. How can I help?`
  }
  if (disclosesAi.test(spoken)) {
    return spoken
  }
  const disclosure = `Hi, you've reached the AI assistant for ${oneLine(businessName, limits.businessName)}.`
  return spoken.length > 0 ? `${disclosure} ${spoken}` : disclosure
}

export function sameForm(a: SettingsForm, b: SettingsForm): boolean {
  return JSON.stringify(a) === JSON.stringify(b)
}

/** Time zones for the picker: the US zones first, then every zone the browser knows, always including the current one. */
export function timeZoneOptions(current: string): { us: string[]; others: string[] } {
  const us = ['America/New_York', 'America/Chicago', 'America/Denver', 'America/Phoenix', 'America/Los_Angeles', 'America/Anchorage', 'Pacific/Honolulu']
  const all = typeof Intl.supportedValuesOf === 'function' ? Intl.supportedValuesOf('timeZone') : []
  const others = all.filter((zone) => !us.includes(zone))
  if (current && !us.includes(current) && !others.includes(current)) {
    others.unshift(current)
  }
  return { us, others }
}
