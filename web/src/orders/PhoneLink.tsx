import { useState } from 'react'
import { formatPhone } from '../format.ts'

/**
 * A number to call back (kitchen-callbacks): a Call link that dials on a phone (`tel:`), and Copy for a tablet or
 * computer without a line. The name says who is called, for screen readers.
 */
export function PhoneLink({ phone, who }: { phone: string; who?: string | null }) {
  const [copied, setCopied] = useState(false)
  const shown = formatPhone(phone)

  async function copy() {
    try {
      await navigator.clipboard.writeText(phone)
      setCopied(true)
      setTimeout(() => setCopied(false), 2000)
    } catch {
      // Clipboard not allowed: the number is on screen to read.
    }
  }

  return (
    <span className="inline-flex flex-wrap items-center gap-2">
      <a
        href={`tel:${phone}`}
        aria-label={`Call ${who ? `${who} at ` : ''}${shown}`}
        className="inline-flex min-h-9 items-center rounded-lg border border-brand-600 px-3 font-medium text-brand-700 hover:bg-brand-50"
      >
        Call {shown}
      </a>
      <button
        type="button"
        onClick={() => void copy()}
        aria-label={`Copy ${shown}`}
        className="min-h-9 rounded-lg border border-slate-300 px-3 text-sm text-slate-700 hover:bg-slate-50"
      >
        {copied ? 'Copied' : 'Copy'}
      </button>
    </span>
  )
}
