// Builds the public company website (for 10DLC / toll-free texting approval) into website/dist.
// Usage: node website/build.mjs [config.json] [outDir]
// Links use clean addresses (/privacy, not privacy.html): CloudFront serves them (SiteStack), and so does serve.mjs locally.
// Default config: website/site.config.json (real details, git-ignored), else site.config.example.json.
import { readFileSync, writeFileSync, mkdirSync, rmSync, existsSync, copyFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const here = dirname(fileURLToPath(import.meta.url));
const configPath = process.argv[2]
  ?? (existsSync(join(here, "site.config.json")) ? join(here, "site.config.json") : join(here, "site.config.example.json"));
const config = JSON.parse(readFileSync(configPath, "utf8"));

// Contact on the site is the company name and the support email only (owner decision 2026-11-30: no address or phone).
const required = ["brand", "legalName", "domain", "email", "effectiveDate"];
const missing = required.filter((k) => typeof config[k] !== "string" || config[k].trim() === "");
if (missing.length) {
  console.error(`Missing in ${configPath}: ${missing.join(", ")}`);
  process.exit(1);
}
if (!config.email.toLowerCase().endsWith("@" + config.domain.toLowerCase())) {
  console.error(`email (${config.email}) must be on the website's domain (${config.domain}); reviewers check this.`);
  process.exit(1);
}

const esc = (s) => s.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;");
const fill = (text) => text.replace(/\{\{(\w+)\}\}/g, (m, key) => {
  if (!(key in config)) throw new Error(`Unknown placeholder ${m}`);
  return esc(config[key]);
});

const pages = [
  // Privacy Policy and SMS Terms are linked from the footer of every page, not the header.
  { file: "index.html", path: "/", title: "{{brand}} · AI phone receptionist for local businesses", nav: "Home", inHeader: true },
  { file: "privacy.html", path: "/privacy", title: "Privacy Policy · {{brand}}", nav: "Privacy Policy", inHeader: false },
  { file: "sms-terms.html", path: "/sms-terms", title: "SMS Terms · {{brand}}", nav: "SMS Terms", inHeader: false },
  { file: "contact.html", path: "/contact", title: "Contact · {{brand}}", nav: "Contact", inHeader: true },
  // Served by CloudFront for any unknown address.
  { file: "404.html", path: "/404", title: "Page not found · {{brand}}", nav: "Not found", inHeader: false },
];
const usedExample = configPath.endsWith("site.config.example.json");
// The header shows a short name (owner decision 2026-11-30: "Calldeck"); everything else names the full brand.
config.shortName = (config.shortName ?? "").trim() || config.brand;

const header = (current) => `<header class="site-header"><div class="wrap">
  <a class="logo" href="/"><span class="logo-mark" aria-hidden="true">${esc(config.shortName.trim()[0].toUpperCase())}</span>{{shortName}}</a>
  <nav class="site-nav" aria-label="Main">${pages.filter((p) => p.inHeader).map((p) =>
    `<a href="${p.path}"${p.file === current ? ' aria-current="page"' : ""}>${p.nav}</a>`).join("")}</nav>
</div></header>`;

const footer = `<footer class="site-footer"><div class="wrap">
  <nav class="footer-links" aria-label="Legal">
    <a href="/privacy">Privacy Policy</a><a href="/sms-terms">SMS Terms</a><a href="/contact">Contact</a>
  </nav>
  <p style="margin:0">© {{year}} {{legalName}}. {{brand}} is a product of {{legalName}}.<br><a href="mailto:{{email}}">{{email}}</a></p>
</div></footer>`;

config.year = String(new Date().getFullYear());
const out = process.argv[3] ?? join(here, "dist"); // tests build into a temporary folder
rmSync(out, { recursive: true, force: true });
mkdirSync(out, { recursive: true });

for (const p of pages) {
  const body = readFileSync(join(here, "src", p.file), "utf8");
  const html = `<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
${p.file === "404.html" ? '<meta name="robots" content="noindex">\n' : ""}<title>${p.title}</title>
<meta name="description" content="{{brand}} answers business phone calls with a natural AI voice, takes orders and sends them to your team.">
<link rel="canonical" href="https://{{domain}}${p.path}">
<link rel="icon" href="data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 32 32'%3E%3Crect width='32' height='32' rx='8' fill='%233b3bd6'/%3E%3C/svg%3E">
<link rel="stylesheet" href="/styles.css">
</head>
<body>
${header(p.file)}
${body}
${footer}
</body>
</html>
`;
  const filled = fill(html);
  if (/\{\{|\}\}/.test(filled)) throw new Error(`Unfilled placeholder left in ${p.file}`);
  writeFileSync(join(out, p.file), filled);
}
copyFileSync(join(here, "src", "styles.css"), join(out, "styles.css"));
writeFileSync(join(out, "robots.txt"), "User-agent: *\nAllow: /\n");
// Read by infra (Program.cs) to decide whether the site may be deployed; never uploaded (SiteStack excludes it).
writeFileSync(join(out, "site-build.json"), JSON.stringify({ brand: config.brand, domain: config.domain, example: usedExample }, null, 2) + "\n");
console.log(`Built ${pages.length} pages for ${config.brand} (${config.domain}) from ${configPath} into ${out}` +
  (usedExample ? " [EXAMPLE details: not deployable without -c sitePreview=true]" : ""));
