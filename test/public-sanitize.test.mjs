import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import test from "node:test";
import { fileURLToPath } from "node:url";

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const repoRoot = path.resolve(__dirname, "..");

const ALLOWED_REPO_SLUG = "coney-island-creator-starter";
const SKIP_EXTENSIONS = new Set([".fbx", ".glb", ".png", ".jpg", ".jpeg", ".webp", ".wav", ".ogg", ".mp3", ".pyc", ".ico"]);
const SKIP_DIRS = new Set([".git", "node_modules", "__pycache__"]);
const SELF_REL = path.join("test", "public-sanitize.test.mjs");

// Literal proprietary tokens forbidden across the public MIT starter template.
const BANNED_SUBSTRINGS = [
  "4492", "4427", "6097", "8627", "8974", "8802", "6932", "7514",
  "9030", "8955", "8963", "9032", "9039", "9041", "9043", "9045",
  "9050", "9089", "90caf3",
  "coneyisland-preview", "worldspace.host", "192.168.",
  "Ironfall", "Jaeger", "Kaiju", "Nathan's", "Cyclone", "Astroland",
  "Bowery", "Rockefeller", "Times Square", "National Mall",
  "Emergency Shelter", "Boyarsky", "SkyDive", "Skyfall",
  "ehkadmin", "trustedops", "1994",
  "wonder wheel", "kantconsulting", "dc mall", "lower manhattan",
  "aegis-9", "9/11 memorial", "vibe forge", "gravity hearth",
  "altconey",
];

const BANNED_REGEXES = [
  { label: "KL1-KL4 host alias", re: /\bkl[1-4]\b/i },
  { label: "coney outside repo slug", re: /coney/i },
  { label: "orbital world ref", re: /\borbital\b/i },
  { label: "doom world ref", re: /\bdoom\b/i },
];

function walkFiles(dir) {
  const results = [];
  for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
    if (SKIP_DIRS.has(entry.name)) continue;
    const full = path.join(dir, entry.name);
    if (entry.isDirectory()) {
      results.push(...walkFiles(full));
    } else if (entry.isFile()) {
      results.push(full);
    }
  }
  return results;
}

test("Public MIT starter contains zero proprietary world names, IDs, slugs, or internal hosts", () => {
  const files = walkFiles(repoRoot);
  const violations = [];

  for (const full of files) {
    const rel = path.relative(repoRoot, full);
    if (rel === SELF_REL) continue;
    if (SKIP_EXTENSIONS.has(path.extname(full).toLowerCase())) continue;

    let text = fs.readFileSync(full, "utf8");
    if (text.includes("\0")) continue;

    // Allow only the literal repository slug where package/link metadata requires it.
    const scrubbed = text.replaceAll(ALLOWED_REPO_SLUG, "");
    const lower = scrubbed.toLowerCase();

    for (const token of BANNED_SUBSTRINGS) {
      if (lower.includes(token.toLowerCase())) {
        violations.push(`${rel}: contains banned token "${token}"`);
      }
    }
    for (const { label, re } of BANNED_REGEXES) {
      if (re.test(scrubbed)) {
        violations.push(`${rel}: matches banned pattern (${label})`);
      }
    }
  }

  assert.deepEqual(violations, [], `Public sanitization violations:\n${violations.join("\n")}`);
});
