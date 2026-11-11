import { describe, expect, it } from 'vitest'
import css from '../index.css?raw'

// dashboard-redesign task 1.1: every status pill and text colour pair has at least 4.5:1 contrast (WCAG AA), read
// from the theme file itself, so this test checks exactly what the pages use.

function token(name: string): string {
  const match = new RegExp(`--color-${name}:\\s*(#[0-9a-f]{6})`, 'i').exec(css)
  if (!match?.[1]) {
    throw new Error(`Token --color-${name} not found`)
  }
  return match[1]
}

function channel(hex: string, at: number): number {
  const c = parseInt(hex.slice(at, at + 2), 16) / 255
  return c <= 0.04045 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4
}

function luminance(hex: string): number {
  return 0.2126 * channel(hex, 1) + 0.7152 * channel(hex, 3) + 0.0722 * channel(hex, 5)
}

function contrast(a: string, b: string): number {
  const [la, lb] = [luminance(a), luminance(b)]
  return (Math.max(la, lb) + 0.05) / (Math.min(la, lb) + 0.05)
}

describe('design tokens', () => {
  it.each(['safety', 'urgent', 'success', 'neutral', 'info'])('the %s pill is readable', (tone) => {
    expect(contrast(token(`${tone}-fg`), token(`${tone}-bg`))).toBeGreaterThanOrEqual(4.5)
  })

  it('brand text on white and white on brand buttons are readable', () => {
    expect(contrast(token('brand-600'), '#ffffff')).toBeGreaterThanOrEqual(4.5)
    expect(contrast('#ffffff', token('brand-700'))).toBeGreaterThanOrEqual(4.5)
  })

  it('computes contrast correctly', () => {
    expect(contrast('#000000', '#ffffff')).toBeCloseTo(21, 5)
    expect(contrast('#777777', '#ffffff')).toBeLessThan(4.5) // a classic failing grey
  })
})
