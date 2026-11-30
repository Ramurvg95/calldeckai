# Company website

A small static site (Home, Privacy Policy, SMS Terms, Contact) that phone carriers review before they approve
business texting (10DLC brand and campaign, or toll-free verification). It has no scripts and no tracking.

## What carriers check, and where it is

| Requirement | Where |
|---|---|
| Live site on the company's own domain, with https | hosting |
| Legal name, address, phone and email matching the Brand form | footer of every page, Contact |
| Email on the same domain as the website | `build.mjs` refuses to build otherwise |
| Privacy Policy with the "no sharing of mobile information" sentence | `privacy.html` |
| SMS Terms: program, how people agree (by voice), frequency, rates, STOP, HELP, carrier liability | `sms-terms.html` |
| Privacy Policy and SMS Terms linked from every page | footer |

## Build

1. Copy `site.config.example.json` to `site.config.json` and fill in the real details. `site.config.json` is
   git-ignored: real business details stay out of the repository.
2. `node website/build.mjs` writes the finished pages to `website/dist/` (also git-ignored).

## Preview locally

`node website/build.mjs && node website/serve.mjs`, then open http://localhost:8080. The pages link with clean
addresses (`/privacy`), which only a server resolves: opening `dist/index.html` as a file leaves the links broken.
`serve.mjs` answers like the live site (clean addresses, old `.html` addresses redirected, 404 page).

## Host (AWS)

The site is deployed as its own stack, `DispatchAiSite`: see "Company website" in
[docs/aws-pilot.md](../docs/aws-pilot.md). `cdk synth`/`cdk deploy` run this build first. A build from the example
details is deployed only as an explicit preview (`-c sitePreview=true`).

The sample messages in `src/sms-terms.html` must match the samples in the texting application word for word.
