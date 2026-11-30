// Local preview of the built website with the same addresses as the live site (SiteStack's request function):
// "/privacy" serves privacy.html, an old ".html" address redirects to the clean one, an unknown address gets 404.html.
// Usage: node website/build.mjs && node website/serve.mjs [port]   (then open http://localhost:8080)
import { createServer } from "node:http";
import { readFile } from "node:fs/promises";
import { extname, join, normalize, sep } from "node:path";
import { dirname } from "node:path";
import { fileURLToPath } from "node:url";

const root = join(dirname(fileURLToPath(import.meta.url)), "dist");
const port = Number(process.argv[2] ?? 8080);
const types = { ".html": "text/html; charset=utf-8", ".css": "text/css", ".txt": "text/plain" };

async function send(res, status, file) {
  const body = await readFile(file);
  res.writeHead(status, { "content-type": types[extname(file)] ?? "application/octet-stream" });
  res.end(body);
}

createServer(async (req, res) => {
  const url = new URL(req.url, "http://localhost");
  let path = decodeURIComponent(url.pathname);
  if (path.endsWith(".html")) {
    let clean = path.slice(0, -5);
    if (clean.endsWith("/index")) clean = clean.slice(0, -5);
    res.writeHead(301, { location: clean + url.search });
    return res.end();
  }
  if (path.endsWith("/")) path += "index";
  if (!path.slice(path.lastIndexOf("/") + 1).includes(".")) path += ".html";
  const file = normalize(join(root, path));
  try {
    if (!file.startsWith(root + sep) || path.endsWith("site-build.json")) throw new Error("outside the site");
    await send(res, 200, file);
  } catch {
    await send(res, 404, join(root, "404.html"));
  }
}).listen(port, "127.0.0.1", () => console.log(`Preview: http://localhost:${port}`));
