#!/usr/bin/env node
// Zero-dependency Altspace Assets/WebRoot validator (Node 20+).
// Usage: node check-webroot.mjs [Assets/WebRoot] [--allow-static] [--max-mb 10]
import fs from "node:fs";
import path from "node:path";
import { execFileSync } from "node:child_process";

const args = process.argv.slice(2);
const allowStatic = args.includes("--allow-static");
const maxMbIdx = args.indexOf("--max-mb");
const maxBytes = (maxMbIdx >= 0 ? Number(args[maxMbIdx + 1]) : 10) * 1024 * 1024;
const targetDir = path.resolve(args.find((a) => !a.startsWith("--") && (maxMbIdx < 0 || a !== args[maxMbIdx + 1])) || "Assets/WebRoot");

const SECRET_RE = /(?:sk-[A-Za-z0-9]{20,}|AIza[0-9A-Za-z_-]{30,}|ghp_[A-Za-z0-9]{30,}|xox[baprs]-[A-Za-z0-9-]{20,}|-----BEGIN (?:RSA|EC|OPENSSH|PRIVATE) KEY-----)/;
const ALLOWED_SKIP = new Set([".meta", ".world"]);

const errors = [];
const warnings = [];

if (!fs.existsSync(targetDir) || !fs.statSync(targetDir).isDirectory()) {
  console.error(`FAIL: WebRoot directory not found: ${targetDir}`);
  process.exit(1);
}

const entries = fs.readdirSync(targetDir, { withFileTypes: true });
const seenNormalized = new Map();
let hasIndex = false;
let hasScript = false;

for (const entry of entries) {
  if (entry.name.endsWith(".meta")) continue;
  if (entry.isDirectory()) {
    errors.push(`WebRoot must be flat; found subfolder '${entry.name}'.`);
    continue;
  }

  const fullPath = path.join(targetDir, entry.name);
  const ext = path.extname(entry.name).toLowerCase();
  const stat = fs.statSync(fullPath);

  if (entry.name.toLowerCase() === "bullshcript.js") {
    errors.push("Forbidden file 'bullshcript.js' found in WebRoot.");
  }

  const norm = entry.name.replaceAll("_", "-").toLowerCase();
  if (seenNormalized.has(norm)) {
    errors.push(`Filename collision (underscore/hyphen): '${seenNormalized.get(norm)}' vs '${entry.name}'.`);
  } else {
    seenNormalized.set(norm, entry.name);
  }

  if (entry.name === "index.html") {
    hasIndex = true;
    const html = fs.readFileSync(fullPath, "utf8");
    if (!/<html\b[^>]*\bworld-asset\b/i.test(html)) {
      errors.push("index.html is missing the bare 'world-asset' attribute on <html>.");
    }
    if (SECRET_RE.test(html)) {
      errors.push("Possible hardcoded secret detected in index.html.");
    }
    const localRefs = [];
    for (const m of html.matchAll(/<script\b[^>]*\bsrc\s*=\s*(?:"([^"]+)"|'([^']+)')/gi)) {
      localRefs.push({ kind: "script", raw: (m[1] || m[2] || "").trim() });
    }
    for (const m of html.matchAll(/<link\b[^>]*\brel\s*=\s*(?:"[^"]*stylesheet[^"]*"|'[^']*stylesheet[^']*')[^>]*\bhref\s*=\s*(?:"([^"]+)"|'([^']+)')/gi)) {
      localRefs.push({ kind: "stylesheet", raw: (m[1] || m[2] || "").trim() });
    }
    for (const m of html.matchAll(/<link\b[^>]*\bhref\s*=\s*(?:"([^"]+)"|'([^']+)')[^>]*\brel\s*=\s*(?:"[^"]*stylesheet[^"]*"|'[^']*stylesheet[^']*')/gi)) {
      localRefs.push({ kind: "stylesheet", raw: (m[1] || m[2] || "").trim() });
    }
    const checkedRefs = new Set();
    for (const ref of localRefs) {
      const raw = ref.raw;
      if (!raw || /^(?:https?:|\/\/|data:|blob:|#)/i.test(raw) || raw.includes("${") || raw.includes("<")) continue;
      const clean = raw.replace(/^\.\//, "").split(/[?#]/)[0];
      if (!clean || checkedRefs.has(clean)) continue;
      checkedRefs.add(clean);
      if (clean.includes("/")) {
        errors.push(`index.html ${ref.kind} ref '${raw}' uses a nested path; flat uploads require top-level WebRoot filenames.`);
      } else if (!fs.existsSync(path.join(targetDir, clean))) {
        errors.push(`index.html ${ref.kind} ref '${raw}' targets missing file '${clean}' in WebRoot.`);
      }
    }
  }

  if (entry.name === "script.js") hasScript = true;

  if (!ALLOWED_SKIP.has(ext) && stat.size > maxBytes) {
    errors.push(`File '${entry.name}' (${(stat.size / 1048576).toFixed(2)} MB) exceeds ${maxBytes / 1048576} MB limit.`);
  }

  if (ext === ".js" || ext === ".mjs" || ext === ".cjs") {
    try {
      execFileSync(process.execPath, ["--check", fullPath], { stdio: "pipe" });
    } catch (err) {
      errors.push(`JavaScript syntax error in '${entry.name}': ${String(err.stderr || err.message).trim().slice(0, 200)}`);
    }
    const content = fs.readFileSync(fullPath, "utf8");
    if (SECRET_RE.test(content)) {
      errors.push(`Possible hardcoded secret detected in '${entry.name}'.`);
    }
    if (/new\s+BS\.(?:Sphere|Box|Cylinder)\b/i.test(content) && /(?:smoke|steam|plume)[A-Za-z0-9_]*[^\n]{0,80}(?:puff|BS\.Sphere|BS\.Box|widthSegments\s*:\s*[0-9]\b)/i.test(content)) {
      errors.push(`Disallowed low-poly mesh steam/smoke detected in '${entry.name}' (see BLENDER_ASSET_STANDARD.md).`);
    }
  }

  if (ext === ".json") {
    try {
      const content = fs.readFileSync(fullPath, "utf8");
      JSON.parse(content);
      if (SECRET_RE.test(content)) errors.push(`Possible hardcoded secret detected in '${entry.name}'.`);
    } catch (err) {
      errors.push(`Invalid JSON in '${entry.name}': ${err.message}`);
    }
  }
}

if (!hasIndex) errors.push("Missing Assets/WebRoot/index.html.");
if (!hasScript && !allowStatic) warnings.push("No script.js found (pass --allow-static for static worlds).");

for (const w of warnings) console.warn(`WARN: ${w}`);
if (errors.length > 0) {
  for (const e of errors) console.error(`ERROR: ${e}`);
  process.exit(1);
}
console.log(`PASS: ${targetDir} (${seenNormalized.size} files checked, 0 errors, ${warnings.length} warnings)`);
