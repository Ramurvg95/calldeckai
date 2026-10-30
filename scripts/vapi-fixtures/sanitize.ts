// Turns raw Vapi webhook captures (task 6.3, git-ignored captures/ folder) into fixtures that are safe to commit
// (task 6.4). Run in WSL from the repository root with Node 24 or later, which runs TypeScript directly:
//
//   node scripts/vapi-fixtures/sanitize.ts <output folder> <capture file> [<capture file> ...]
//
// Every file given in one run shares one replacement table, so ids that link the messages of one call (call id,
// tool call id) stay consistent across its fixtures. Then run scripts/vapi-fixtures/check-pii.sh on the output.
//
// What is replaced, and why:
// - The raw SIP block (phoneCallProviderDetails): carrier ids, IP addresses and the caller's number. Dropped.
// - Every URL: presigned log and packet-capture URLs carry access tokens, and call.monitor URLs let anyone listen to
//   or control a live call. The tunnel URL becomes an example host (keeping the path); everything else a placeholder.
// - Every configured User Secret value (the webhook secret comes back in assistant.model.tools[].server.headers).
// - The caller's number in every form it appears (E.164, with or without +, national), in any string.
// - Every uuid except the Vapi phone-number id from seed/demo-tenant.json, which is already public and must keep
//   matching the seed. Replaced by 00000000-0000-4000-8000-<counter>.
// - The carrier's call ids (sbcCallSid, cid: 'digits@carrier host'), which identify the call at the carrier.
// - IPv4 addresses, by 192.0.2.x (the range reserved for documentation).
import { mkdirSync, readFileSync, writeFileSync } from 'node:fs'
import { basename, join, resolve } from 'node:path'
import { fileURLToPath } from 'node:url'
import { minimumValueLength, userSecretValues } from '../../web/scripts/scan-bundle.ts'

export const fictionalCaller = '+15555550123'
export const fixtureSecret = 'fixture-webhook-secret'
export const exampleTunnelHost = 'example-tunnel.trycloudflare.com'
export const redactedUrl = 'https://redacted.example.invalid/'

const uuidPattern = /[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/gi
const ipv4Pattern = /\b(?:\d{1,3}\.){3}\d{1,3}\b/g
const urlPattern = /\b(?:https?|wss?):\/\/[^\s"'<>]+/g
const carrierIdKeys = new Set(['sbcCallSid', 'cid', 'X-CID'])
export const redactedCarrierId = 'redacted-carrier-call-id'

export interface Options {
  secrets: readonly string[]
  keepUuids: readonly string[]
}

export class Sanitizer {
  private readonly uuids = new Map<string, string>()
  private readonly ips = new Map<string, string>()
  private readonly callerForms = new Set<string>()
  private readonly options: Options

  constructor(options: Options) {
    this.options = options
  }

  /** Returns the sanitised JSON text of one capture. */
  sanitize(captureText: string): string {
    const capture = JSON.parse(captureText) as unknown
    this.learnCaller(capture)
    return JSON.stringify(this.value(capture), null, 2) + '\n'
  }

  private learnCaller(capture: unknown): void {
    const message = (capture as { message?: Record<string, unknown> }).message ?? {}
    const call = (message.call ?? {}) as Record<string, unknown>
    for (const customer of [message.customer, call.customer]) {
      const number = (customer as { number?: unknown } | undefined)?.number
      if (typeof number === 'string' && /^\+\d{8,15}$/.test(number) && number !== fictionalCaller) {
        this.callerForms.add(number)
        this.callerForms.add(number.slice(1))
        if (number.startsWith('+1')) {
          this.callerForms.add(number.slice(2))
        }
      }
    }
  }

  private value(value: unknown): unknown {
    if (typeof value === 'string') {
      return this.text(value)
    }
    if (Array.isArray(value)) {
      return value.map((item) => this.value(item))
    }
    if (value !== null && typeof value === 'object') {
      return Object.fromEntries(
        Object.entries(value).map(([key, item]) => [
          key,
          key === 'phoneCallProviderDetails'
            ? { redacted: true }
            : carrierIdKeys.has(key) && typeof item === 'string'
              ? redactedCarrierId
              : this.value(item),
        ]),
      )
    }
    return value
  }

  private text(value: string): string {
    let result = value
    for (const secret of this.options.secrets) {
      if (secret.trim().length >= minimumValueLength) {
        result = result.split(secret).join(fixtureSecret)
      }
    }
    // Longest form first, so '+1' numbers are not half-replaced by their national form.
    for (const form of [...this.callerForms].sort((a, b) => b.length - a.length)) {
      const replacement = form.startsWith('+') ? fictionalCaller : form.length === 11 ? fictionalCaller.slice(1) : fictionalCaller.slice(2)
      result = result.split(form).join(replacement)
    }
    result = result.replace(urlPattern, (url) => {
      const tunnel = /^https:\/\/[a-z0-9-]+\.trycloudflare\.com(\/[^?#]*)?/.exec(url)
      return tunnel ? `https://${exampleTunnelHost}${tunnel[1] ?? ''}` : redactedUrl
    })
    result = result.replace(uuidPattern, (uuid) => {
      const lower = uuid.toLowerCase()
      if (this.options.keepUuids.includes(lower)) {
        return lower
      }
      if (!this.uuids.has(lower)) {
        this.uuids.set(lower, `00000000-0000-4000-8000-${String(this.uuids.size + 1).padStart(12, '0')}`)
      }
      return this.uuids.get(lower)!
    })
    return result.replace(ipv4Pattern, (ip) => {
      if (!this.ips.has(ip)) {
        this.ips.set(ip, `192.0.2.${this.ips.size + 1}`)
      }
      return this.ips.get(ip)!
    })
  }
}

/** The Vapi phone-number ids in the committed seed: public already, and the fixtures must keep matching them. */
export function seededNumberIds(seedFile: string): string[] {
  const seed = JSON.parse(readFileSync(seedFile, 'utf8')) as { phoneNumbers?: { providerNumberId?: string }[] }
  return (seed.phoneNumbers ?? []).map((n) => n.providerNumberId?.toLowerCase()).filter((id): id is string => !!id)
}

function main(): void {
  const [output, ...captures] = process.argv.slice(2)
  if (!output || captures.length === 0) {
    console.error('Usage: node scripts/vapi-fixtures/sanitize.ts <output folder> <capture file> [<capture file> ...]')
    process.exit(2)
  }

  const root = resolve(fileURLToPath(new URL('../..', import.meta.url)))
  const sanitizer = new Sanitizer({
    secrets: userSecretValues(join(root, 'src', 'DispatchAi.Api', 'DispatchAi.Api.csproj')),
    keepUuids: seededNumberIds(join(root, 'seed', 'demo-tenant.json')),
  })

  mkdirSync(output, { recursive: true })
  for (const capture of captures) {
    // Drops the capture timestamp, keeping the order: '20261030-180846-106-0003-tool-calls.json' -> '0003-tool-calls.json'.
    const name = basename(capture).replace(/^\d{8}-\d{6}-\d{3}-/, '')
    writeFileSync(join(output, name), sanitizer.sanitize(readFileSync(capture, 'utf8')))
    console.log(`${basename(capture)} -> ${join(output, name)}`)
  }
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  main()
}
