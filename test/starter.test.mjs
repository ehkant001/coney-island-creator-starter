import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import test from "node:test";
import { createRequire } from "node:module";
import { fileURLToPath } from "node:url";

const require = createRequire(import.meta.url);
const __dirname = path.dirname(fileURLToPath(import.meta.url));
const repoRoot = path.resolve(__dirname, "..");

const {
  SKINS,
  createStarterApp,
  createCircuitBreakerFetch,
  createActionTacticalProfile,
  createDistrictExplorerProfile,
  createAmbientContemplativeProfile,
} = require(path.join(repoRoot, "Assets", "WebRoot", "script.js"));

test("Setup Sanctuary protects player during setup, 3s grace shield, and inside center medallion", () => {
  const app = createStarterApp({ graceMs: 3000 });
  const outsidePos = { x: 8, y: 0.4, z: -8 };
  const insidePos = { x: 0, y: 0.4, z: 0 };

  assert.equal(app.sanctuary.isPlayerProtected(outsidePos, 1000), true);
  assert.equal(app.sanctuary.canEnemyAttack(outsidePos, 1000), false);

  app.sanctuary.startCombat(1000);
  assert.equal(app.sanctuary.getState(2000).phase, "grace");
  assert.equal(app.sanctuary.isPlayerProtected(outsidePos, 2000), true);
  assert.equal(app.sanctuary.canEnemyAttack(outsidePos, 2000), false);

  assert.equal(app.sanctuary.getState(4100).phase, "active");
  assert.equal(app.sanctuary.isPlayerProtected(outsidePos, 4100), false);
  assert.equal(app.sanctuary.canEnemyAttack(outsidePos, 4100), true);
  // Still protected inside the center Setup Sanctuary medallion
  assert.equal(app.sanctuary.isPlayerProtected(insidePos, 4100), true);
  assert.equal(app.sanctuary.canEnemyAttack(insidePos, 4100), false);
});

test("Modular Skin Manager toggles Skin_* root objects cleanly", async () => {
  const app = createStarterApp();
  const states = new Map();
  const mockScene = {
    Find(name) {
      return Promise.resolve({
        SetActive(flag) {
          states.set(name, flag);
          return Promise.resolve();
        },
      });
    },
  };

  for (const skin of SKINS) {
    const res = await app.skinManager.apply(skin.id, mockScene);
    assert.equal(res.ok, true);
    assert.equal(states.get(skin.rootObject), true);
    for (const other of SKINS) {
      if (other.id !== skin.id) assert.equal(states.get(other.rootObject), false);
    }
  }
  assert.equal((await app.skinManager.apply("missing", mockScene)).ok, false);
});

test("Blender manifest exports beveled public starter assets with LOD siblings and zero proprietary references", () => {
  const manifestPath = path.join(repoRoot, "blender", "exports", "manifest.json");
  const manifest = JSON.parse(fs.readFileSync(manifestPath, "utf8"));
  assert.equal(manifest.publicTemplate, true);
  assert.ok(manifest.blenderVersion.startsWith("4.0"));
  assert.equal(manifest.assets.length, 2);

  for (const name of ["arch_creator_plot_plinth", "prop_welcome_signpost"]) {
    const entry = manifest.assets.find((a) => a.name === name);
    assert.ok(entry, `missing starter asset: ${name}`);
    assert.equal(entry.smoothNormals, true);
    assert.equal(entry.lowPolySmokeFree, true);
    assert.ok(entry.triangles > 500 && entry.triangles <= 12000);
    assert.ok(fs.existsSync(path.join(repoRoot, entry.fbx)));
    assert.ok(fs.existsSync(path.join(repoRoot, entry.fbx.replace(/\.fbx$/i, "_LOD1.fbx"))));
    assert.ok(fs.existsSync(path.join(repoRoot, entry.fbx.replace(/\.fbx$/i, "_LOD2.fbx"))));
    assert.ok(fs.existsSync(path.join(repoRoot, entry.glb)));
  }

  for (const ed of [
    "CreatorStarterSceneBuilder.cs",
    "AltspaceCreatorSdkBinder.cs",
    "AltspaceEyeLevelCapture.cs",
    "AltspaceQuestOptimizer.cs",
    "AltspaceWorldDoctor.cs",
  ]) {
    assert.ok(fs.existsSync(path.join(repoRoot, "Assets", "Editor", ed)), `missing Editor script: ${ed}`);
  }
  const builderSrc = fs.readFileSync(path.join(repoRoot, "Assets", "Editor", "CreatorStarterSceneBuilder.cs"), "utf8");
  assert.match(builderSrc, /AltspaceCreatorSdkBinder\.BindActiveScene\(false,\s*false\)/);
  assert.match(builderSrc, /AltspaceQuestOptimizer\.Run\(false\)/);

  const target = JSON.parse(fs.readFileSync(path.join(repoRoot, "Assets", "WebRoot", "world-target.json"), "utf8"));
  assert.equal(target.expectedStatus, 100);
  assert.equal(target.scenePath, "Assets/Scenes/CreatorStarter.unity");

  // Ensure zero proprietary branding or private-world references leaked into the public template
  const banned = /cyclone|wonder\s*wheel|coney\s*4427|coney4492|kantconsulting|4492|4427|times\s*square|dc\s*mall|lower\s*manhattan|rockefeller|ironfall|aegis-9|skydive|9\/11\s*memorial|vibe\s*forge|gravity\s*hearth/i;
  for (const rel of [
    "Assets/WebRoot/index.html",
    "Assets/WebRoot/script.js",
    "Assets/WebRoot/world-target.json",
    "Assets/Editor/CreatorStarterSceneBuilder.cs",
    "Assets/Editor/AltspaceCreatorSdkBinder.cs",
    "Assets/Editor/AltspaceEyeLevelCapture.cs",
    "Assets/Editor/AltspaceQuestOptimizer.cs",
    "Assets/Editor/AltspaceWorldDoctor.cs",
    "blender/scripts/build_starter_assets.py",
    "blender/exports/manifest.json",
  ]) {
    const text = fs.readFileSync(path.join(repoRoot, rel), "utf8");
    assert.equal(banned.test(text), false, `proprietary reference leaked in ${rel}`);
  }
});

test("Sanitized shared-kit UX profiles and circuit breaker fetch work cleanly", async () => {
  const action = createActionTacticalProfile({ loadouts: ["standard", "heavy"] });
  assert.equal(action.getHudState(0).profile, "action-tactical");
  assert.equal(action.selectLoadout("heavy").ok, true);
  assert.equal(action.beginWave(2, 1000).phase, "grace");

  const explorer = createDistrictExplorerProfile({
    mapStops: [
      { id: "plinth", category: "Landmarks", x: 0, y: 0, z: 0 },
      { id: "sign", category: "Activities", x: 3, y: 0, z: 4 },
    ],
    scooters: ["scooter-1"],
    docks: ["dock-1"],
  });
  assert.equal(explorer.setCategory("Landmarks").stops.length, 1);
  assert.equal(explorer.selectStop("sign", { x: 0, y: 0, z: 0 }).distanceM, 5);
  assert.equal(explorer.mountScooter("scooter-1").ok, true);
  assert.equal(explorer.dockScooter("dock-1").returnedScooterId, "scooter-1");

  const ambient = createAmbientContemplativeProfile({ dignityMode: true, plaques: [{ id: "p1" }, { id: "p2" }] });
  assert.equal(ambient.nextPlaque().id, "p2");
  assert.throws(() => createAmbientContemplativeProfile({ dignityMode: true, combat: true }), /dignityMode/);

  const cb = createCircuitBreakerFetch({ maxFailures: 1, cooldownMs: 5000, fetchImpl: async () => ({ ok: false, status: 503 }) });
  await cb.guardedFetch("https://example.invalid/ping");
  assert.equal((await cb.guardedFetch("https://example.invalid/ping")).reason, "circuit-open");
  cb.dispose();
});
