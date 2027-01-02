import assert from "node:assert/strict";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { execFileSync } from "node:child_process";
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

const {
  createDeterministicRoundMachine,
  createSeatOrStationLease,
} = require(path.join(repoRoot, "Assets", "WebRoot", "altspace-shared-kit.js"));

function createMockSpaceState() {
  const store = new Map();
  return {
    get(key) { return store.has(key) ? store.get(key) : null; },
    set(key, val) { store.set(key, String(val)); },
  };
}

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

test("Blender manifest exports beveled public starter assets with LOD siblings and v2.0 tooling", () => {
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
    "AltspaceShaderVariantStripper.cs",
    "AltspaceStaticMeshCombiner.cs",
    "AltspaceWorldDoctor.cs",
  ]) {
    assert.ok(fs.existsSync(path.join(repoRoot, "Assets", "Editor", ed)), `missing Editor script: ${ed}`);
  }
  const builderSrc = fs.readFileSync(path.join(repoRoot, "Assets", "Editor", "CreatorStarterSceneBuilder.cs"), "utf8");
  assert.match(builderSrc, /AltspaceCreatorSdkBinder\.BindActiveScene\(false,\s*false\)/);
  assert.match(builderSrc, /AltspaceQuestOptimizer\.Run\(false\)/);

  const optSrc = fs.readFileSync(path.join(repoRoot, "Assets", "Editor", "AltspaceQuestOptimizer.cs"), "utf8");
  assert.match(optSrc, /AltspaceStaticMeshCombiner\.CombineActiveScene/);
  assert.match(optSrc, /DisableKeyword\("_NORMALMAP"\)/);
  assert.doesNotMatch(optSrc, /ReflectionProbeMode\.Realtime/);
  assert.doesNotMatch(optSrc, /Shader\.Find\([^)]+\)\s*\?\?/);

  const stripperSrc = fs.readFileSync(path.join(repoRoot, "Assets", "Editor", "AltspaceShaderVariantStripper.cs"), "utf8");
  assert.match(stripperSrc, /IPreprocessShaders/);
  assert.match(stripperSrc, /_FORWARD_PLUS/);

  const combinerSrc = fs.readFileSync(path.join(repoRoot, "Assets", "Editor", "AltspaceStaticMeshCombiner.cs"), "utf8");
  assert.match(combinerSrc, /CombineActiveScene/);
  assert.match(combinerSrc, /lightmapIndex\s*>=\s*0/);

  const bakeSrc = fs.readFileSync(path.join(repoRoot, "blender", "scripts", "bake_pbr_atlas.py"), "utf8");
  assert.match(bakeSrc, /_BaseColorAO\.png/);
  assert.match(bakeSrc, /_MetallicRoughness\.png/);
  assert.doesNotMatch(bakeSrc, /_NORMALMAP/);

  const licenseSrc = fs.readFileSync(path.join(repoRoot, "LICENSE"), "utf8");
  assert.match(licenseSrc, /MIT License/);

  const target = JSON.parse(fs.readFileSync(path.join(repoRoot, "Assets", "WebRoot", "world-target.json"), "utf8"));
  assert.equal(target.expectedStatus, 100);
  assert.equal(target.scenePath, "Assets/Scenes/CreatorStarter.unity");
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

test("altspace-shared-kit v2.0 round machine and station lease enforce sync, expiry, and dedup", () => {
  const spaceState = createMockSpaceState();
  let now = 1000;
  const host = createDeterministicRoundMachine({
    roundId: "starter-demo",
    spaceState,
    lockTimeoutMs: 45000,
    nowMs: () => now,
  });
  const lateJoiner = createDeterministicRoundMachine({
    roundId: "starter-demo",
    spaceState,
    lockTimeoutMs: 45000,
    nowMs: () => now,
  });

  const setup = host.transition("Setup", { userId: "alice", nowMs: now });
  assert.equal(setup.ok, true);
  assert.equal(host.transition("Active", { userId: "bob", nowMs: now + 1000 }).ok, false);
  assert.equal(lateJoiner.hydrate().state.phase, "Setup");

  // 45s stale-owner expiry allows bob to take over cleanly
  now = 47000;
  const takeover = lateJoiner.transition("Active", { userId: "bob", nowMs: now });
  assert.equal(takeover.ok, true);
  assert.equal(takeover.leaseExpiredPrev, true);

  const runId = takeover.runId;
  assert.equal(lateJoiner.claimRewardOnce(runId, "bob", now).ok, true);
  assert.equal(host.claimRewardOnce(runId, "bob", now + 100).duplicate, true);
  assert.equal(lateJoiner.reset({ userId: "bob", nowMs: now + 200 }).state.phase, "Idle");

  const distances = new Map([["alice", 1.0], ["bob", 0.5]]);
  const station = createSeatOrStationLease({
    stationId: "console-a",
    maxOccupants: 1,
    releaseDistanceM: 4.0,
    lockTimeoutMs: 60000,
    spaceState,
    getUserDistanceM: (uid) => distances.get(uid) ?? 0,
    nowMs: () => now,
  });

  assert.equal(station.acquire("alice", now).ok, true);
  assert.equal(station.acquire("bob", now + 500).reason, "station-full");
  distances.set("alice", 6.5);
  assert.equal(station.acquire("bob", now + 1000).ok, true);
  assert.equal(station.release("bob", "manual", now + 2000).released, true);
});

test("tools/check-webroot.mjs rejects nested and missing local HTML refs", () => {
  const tmp = fs.mkdtempSync(path.join(os.tmpdir(), "starter-webroot-test-"));
  try {
    fs.writeFileSync(
      path.join(tmp, "index.html"),
      '<!doctype html><html lang="en" world-asset><head></head><body><script src="sub/missing.js"></script><script src="absent.js"></script></body></html>',
      "utf8",
    );
    let failed = false;
    let stderr = "";
    try {
      execFileSync(process.execPath, [path.join(repoRoot, "tools", "check-webroot.mjs"), tmp], {
        stdio: "pipe",
        encoding: "utf8",
      });
    } catch (err) {
      failed = true;
      stderr = String(err.stderr || "");
    }
    assert.equal(failed, true);
    assert.match(stderr, /nested path/);
    assert.match(stderr, /missing file/);
  } finally {
    fs.rmSync(tmp, { recursive: true, force: true });
  }
});
