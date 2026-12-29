import fs from "node:fs"
import path from "node:path"
import { build } from "esbuild"
import postcss from "postcss"
import tailwind from "@tailwindcss/postcss"

const read = (file) => fs.readFileSync(file, "utf8")
const result = await build({
  entryPoints: ["main.tsx"], platform: "browser", bundle: true, minify: true,
  jsx: "automatic", target: "chrome120", write: false, metafile: true, legalComments: "inline",
  define: { "process.env.NODE_ENV": '"production"' },
})
let { css } = await postcss([tailwind({ optimize: true })]).process(read("styles.css"), {
  from: path.resolve("styles.css"),
})
for (const font of ["geist", "geist-mono"]) {
  const file = "node_modules/@fontsource-variable/" + font + "/files/" + font + "-latin-wght-normal.woff2"
  css = css.replaceAll(font + ".woff2", "data:font/woff2;base64," + fs.readFileSync(file).toString("base64"))
}

const html = [
  '<!doctype html><html lang="en"><head><meta charset="utf-8">',
  '<meta name="viewport" content="width=device-width, initial-scale=1">',
  `<meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; img-src data:; font-src data:; base-uri 'none'; form-action 'none'">`,
  "<title>Window Dimmer</title><style>", css, "</style></head><body><div id=\"root\"></div><script>",
  result.outputFiles[0].text.replaceAll(/<\/script/gi, "<\\/script"), "</script></body></html>"
].join("")
if (Buffer.byteLength(html) >= 2_000_000) throw new Error("WebView2 inline page limit exceeded")
fs.mkdirSync("dist", { recursive: true })
fs.writeFileSync("dist/index.html", html)
console.log("Embedded panel size", Buffer.byteLength(html), "bytes")

// Ship the licenses of libraries included in the browser bundle.
const packages = new Set(["@fontsource-variable/geist", "@fontsource-variable/geist-mono", "tailwindcss", "tw-animate-css"])
for (const file of Object.keys(result.metafile.inputs)) {
  const parts = file.split("node_modules/").at(-1).split("/")
  if (file.includes("node_modules/")) packages.add(parts.slice(0, parts[0].startsWith("@") ? 2 : 1).join("/"))
}
const notices = ["shadcn/ui\n" + read("components/ui/LICENSE.md")]
for (const pkg of [...packages].sort()) {
  const dir = path.join("node_modules", pkg)
  const license = fs.readdirSync(dir).find(file => /^licen[cs]e(\.(md|txt))?$/i.test(file))
  if (license) notices.push(pkg + "\n" + read(path.join(dir, license)))
}
fs.writeFileSync("dist/ui-notices.txt", notices.join("\n\n"))
