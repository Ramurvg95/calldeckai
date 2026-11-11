/**
 * Fails if the built dashboard contains a secret (dashboard-web spec, "Frontend holds no server secrets").
 *
 * Looks in every file under the bundle directory for:
 *  - configured secret values: every value in the API project's .NET User Secrets (for example the Vapi webhook secret
 *    and the dotnet user-jwts signing key), plus any newline-separated values in SECRET_SCAN_VALUES (for CI);
 *  - well-known secret formats (cloud and provider API keys, private keys, JWTs).
 *
 * Findings name the file and the kind of secret, never the secret itself.
 *
 * Usage: node scripts/scan-bundle.ts [bundle-dir]     (default: dist)
 */
import { existsSync, readdirSync, readFileSync, statSync } from 'node:fs'
import { homedir } from 'node:os'
import { join, relative, resolve } from 'node:path'
import { fileURLToPath } from 'node:url'

export interface Finding {
  file: string
  kind: string
}

/** Formats that are never legitimate in a browser bundle. */
export const secretPatterns: { kind: string; pattern: RegExp }[] = [
  { kind: 'AWS access key id', pattern: /\b(?:AKIA|ASIA)[0-9A-Z]{16}\b/ },
  { kind: 'AWS secret access key', pattern: /aws_secret_access_key/i },
  { kind: 'private key', pattern: /-----BEGIN (?:RSA |EC |DSA |OPENSSH |ENCRYPTED )?PRIVATE KEY-----/ },
  { kind: 'JSON web token', pattern: /\beyJ[A-Za-z0-9_-]{10,}\.eyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}/ },
  { kind: 'Stripe secret key', pattern: /\b(?:sk|rk)_(?:live|test)_[0-9A-Za-z]{16,}/ },
  { kind: 'GitHub token', pattern: /\b(?:gh[pousr]_[0-9A-Za-z]{30,}|github_pat_[0-9A-Za-z_]{30,})/ },
  { kind: 'Slack token', pattern: /\bxox[abprs]-[0-9A-Za-z-]{10,}/ },
  { kind: 'Google API key', pattern: /\bAIza[0-9A-Za-z_-]{35}\b/ },
]

/**
 * Assets loaded from third-party servers (dashboard-redesign spec "No third-party assets"): web fonts, CDNs, and any
 * script or stylesheet pulled from another origin. Reported like secrets, so the build fails.
 */
export const externalAssetPatterns: { kind: string; pattern: RegExp }[] = [
  { kind: 'external font', pattern: /fonts\.(?:googleapis|gstatic)\.com/ },
  { kind: 'external CDN', pattern: /\b(?:cdn\.jsdelivr\.net|unpkg\.com|cdnjs\.cloudflare\.com|cdn\.tailwindcss\.com)/ },
  { kind: 'external script or stylesheet', pattern: /<(?:script|link)\b[^>]*\b(?:src|href)=["']?(?:https?:)?\/\//i },
  { kind: 'external CSS import', pattern: /@import\s+(?:url\()?["']?(?:https?:)?\/\//i },
]

/** Configured values shorter than this would match by accident, so they are not scanned for. */
export const minimumValueLength = 8

export function scanDirectory(directory: string, configuredValues: readonly string[]): Finding[] {
  const values = [...new Set(configuredValues.map((v) => v.trim()).filter((v) => v.length >= minimumValueLength))]
  const findings: Finding[] = []

  for (const path of files(directory)) {
    const content = readFileSync(path, 'utf8')
    const file = relative(directory, path)
    for (const { kind, pattern } of [...secretPatterns, ...externalAssetPatterns]) {
      if (pattern.test(content)) {
        findings.push({ file, kind })
      }
    }
    if (values.some((value) => content.includes(value))) {
      findings.push({ file, kind: 'configured secret value' })
    }
  }

  return findings
}

/** Every string value in the API project's User Secrets (secrets.json), if it exists on this machine. */
export function userSecretValues(apiProjectFile: string, env: NodeJS.ProcessEnv = process.env): string[] {
  if (!existsSync(apiProjectFile)) {
    return []
  }

  const id = /<UserSecretsId>([^<]+)<\/UserSecretsId>/.exec(readFileSync(apiProjectFile, 'utf8'))?.[1]
  if (!id) {
    return []
  }

  const secretsFile = env.APPDATA
    ? join(env.APPDATA, 'Microsoft', 'UserSecrets', id, 'secrets.json')
    : join(env.HOME ?? homedir(), '.microsoft', 'usersecrets', id, 'secrets.json')
  if (!existsSync(secretsFile)) {
    return []
  }

  return stringLeaves(JSON.parse(readFileSync(secretsFile, 'utf8').replace(/^\uFEFF/, '')) as unknown)
}

function stringLeaves(value: unknown): string[] {
  if (typeof value === 'string') {
    return [value]
  }
  if (Array.isArray(value)) {
    return value.flatMap(stringLeaves)
  }
  if (value && typeof value === 'object') {
    return Object.values(value).flatMap(stringLeaves)
  }
  return []
}

function* files(directory: string): Generator<string> {
  for (const name of readdirSync(directory)) {
    const path = join(directory, name)
    if (statSync(path).isDirectory()) {
      yield* files(path)
    } else {
      yield path
    }
  }
}

function main(): void {
  const webRoot = resolve(fileURLToPath(new URL('..', import.meta.url)))
  const bundle = resolve(webRoot, process.argv[2] ?? 'dist')
  if (!existsSync(bundle)) {
    console.error(`Secret scan: ${bundle} does not exist. Build first.`)
    process.exit(2)
  }

  const configured = [
    ...userSecretValues(resolve(webRoot, '..', 'src', 'DispatchAi.Api', 'DispatchAi.Api.csproj')),
    ...(process.env.SECRET_SCAN_VALUES ?? '').split('\n'),
  ]
  const findings = scanDirectory(bundle, configured)

  if (findings.length > 0) {
    console.error('Secret scan FAILED: the bundle must not contain secrets.')
    for (const finding of findings) {
      console.error(`  ${finding.file}: ${finding.kind}`)
    }
    process.exit(1)
  }

  console.log(`Secret scan passed: no secrets in ${relative(webRoot, bundle) || '.'} (${configured.filter((v) => v.trim().length >= minimumValueLength).length} configured value(s) checked).`)
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  main()
}
