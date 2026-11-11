// @vitest-environment node
import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { afterEach, describe, expect, it } from 'vitest'
import { scanDirectory, userSecretValues } from './scan-bundle.ts'

const folders: string[] = []

function bundle(files: Record<string, string>): string {
  const dir = mkdtempSync(join(tmpdir(), 'scan-bundle-'))
  folders.push(dir)
  for (const [name, content] of Object.entries(files)) {
    mkdirSync(join(dir, name, '..'), { recursive: true })
    writeFileSync(join(dir, name), content)
  }
  return dir
}

afterEach(() => {
  for (const dir of folders.splice(0)) {
    rmSync(dir, { recursive: true, force: true })
  }
})

const cleanJs = 'const api="/api/conversations";fetch(api,{headers:{Authorization:"Bearer "+token}})'

describe('bundle secret scan', () => {
  it('passes on a bundle without secrets', () => {
    expect(scanDirectory(bundle({ 'index.html': '<html></html>', 'assets/app.js': cleanJs }), ['webhook-secret-123456'])).toEqual([])
  })

  it('finds a configured secret value anywhere in the bundle, without printing it', () => {
    const findings = scanDirectory(bundle({ 'assets/app.js': cleanJs + ';const s="webhook-secret-123456"' }), ['webhook-secret-123456'])

    expect(findings).toEqual([{ file: join('assets', 'app.js'), kind: 'configured secret value' }])
    expect(JSON.stringify(findings)).not.toContain('webhook-secret-123456')
  })

  it.each([
    ['AWS access key id', 'AKIAIOSFODNN7EXAMPLE'],
    ['private key', '-----BEGIN RSA PRIVATE KEY-----\nabc'],
    ['JSON web token', 'eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiJkZW1vLW93bmVyIn0.c2lnbmF0dXJlLXZhbHVl'],
    ['Stripe secret key', 'sk_live_51HxxxxxxxxxxxxxxxxxxxxX'],
    ['GitHub token', 'ghp_0123456789abcdefghijklmnopqrstuvwxyz'],
    ['Slack token', 'xoxb-1234567890-abcdefghij'],
    ['Google API key', 'AIzaSyA-0123456789abcdefghijklmnopqrstu'],
  ])('finds a %s', (kind, secret) => {
    expect(scanDirectory(bundle({ 'assets/app.js': `${cleanJs};x="${secret}"` }), [])).toContainEqual({
      file: join('assets', 'app.js'),
      kind,
    })
  })

  it('also scans source maps and nested files', () => {
    const findings = scanDirectory(bundle({ 'assets/deep/app.js.map': '{"sources":["AKIAIOSFODNN7EXAMPLE"]}' }), [])

    expect(findings).toEqual([{ file: join('assets', 'deep', 'app.js.map'), kind: 'AWS access key id' }])
  })

  it('ignores configured values too short to be meaningful', () => {
    expect(scanDirectory(bundle({ 'assets/app.js': cleanJs }), ['api', '', '  '])).toEqual([])
  })

  it('reads every value from the API project User Secrets', () => {
    const home = bundle({
      'project/DispatchAi.Api.csproj': '<Project><PropertyGroup><UserSecretsId>abc-123</UserSecretsId></PropertyGroup></Project>',
      '.microsoft/usersecrets/abc-123/secrets.json': JSON.stringify({
        'Vapi:WebhookSecret': 'webhook-value-1',
        Authentication: { Schemes: { Bearer: { SigningKeys: [{ Id: 'k1', Value: 'signing-key-2' }] } } },
      }),
    })

    const values = userSecretValues(join(home, 'project', 'DispatchAi.Api.csproj'), { HOME: home })

    expect(values).toEqual(expect.arrayContaining(['webhook-value-1', 'signing-key-2']))
  })

  it('reads User Secrets from %APPDATA% on Windows', () => {
    const appData = bundle({
      'project/Api.csproj': '<UserSecretsId>win-1</UserSecretsId>',
      'Microsoft/UserSecrets/win-1/secrets.json': '\uFEFF{"Vapi:WebhookSecret":"from-windows-1"}',
    })

    expect(userSecretValues(join(appData, 'project', 'Api.csproj'), { APPDATA: appData })).toEqual(['from-windows-1'])
  })

  it('has nothing to check when the project has no User Secrets', () => {
    expect(userSecretValues('/does/not/exist.csproj', { HOME: '/nowhere' })).toEqual([])
  })

  // dashboard-redesign task 5.2, spec "No third-party assets".
  it.each([
    ['a web font', '@font-face{src:url(https://fonts.gstatic.com/s/inter.woff2)}', 'external font'],
    ['a CDN script', 'import("https://cdn.jsdelivr.net/npm/x")', 'external CDN'],
    ['another origin script tag', '<script src="https://example.com/a.js"></script>', 'external script or stylesheet'],
    ['a CSS import', '@import url("https://example.com/a.css");', 'external CSS import'],
  ])('finds %s', (_, content, kind) => {
    expect(scanDirectory(bundle({ 'assets/app.css': content }), [])).toEqual([{ file: 'assets/app.css', kind }])
  })

  it('allows the dashboard\'s own assets and plain links in text', () => {
    const html = '<script type="module" src="/assets/index.js"></script><link rel="stylesheet" href="/assets/index.css">'
    expect(scanDirectory(bundle({ 'index.html': html, 'assets/app.js': 'const docs="see https://example.com in the text"' }), [])).toEqual([])
  })
})
