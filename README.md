# Creator Starter Plot v2.0 (Public Template)

Clean, public **Unity `6000.3.21f1` URP + SideQuest Creator SDK `4.0.50` + headless Blender `4.0.2` baked-PBR** starter plot template. Contains **zero proprietary assets, textures, or branding**.

## What's Included in v2.0
- **Blender 4.0.2 Starter Models & Baked-PBR Atlas Pipeline (`blender/scripts/` + `Assets/Starter/Models/`):**
  - `build_starter_assets.py` — generates beveled `arch_creator_plot_plinth` and `prop_welcome_signpost` with `_LOD1.fbx` / `_LOD2.fbx` siblings, GLBs, and `blender/exports/manifest.json`
  - `bake_pbr_atlas.py` — headless CPU Cycles PBR atlas baker with 10 procedural Principled-BSDF presets (`limestone`, `dark_granite`, `brick`, `terracotta`, `weathered_steel`, `brushed_metal`, `white_oak_bark`, `foliage`, `curtain_wall_glass`, `basalt_obsidian`). Outputs `1024×1024` `<name>_BaseColorAO.png` (`_BaseMap`) and `<name>_MetallicRoughness.png` (`_MetallicGlossMap` with alpha smoothness) plus `_LOD1.fbx` (50%) and `_LOD2.fbx` (22%) — **zero `_NORMALMAP` / bump bloat**
- **Unity 6 URP Editor Tooling (`Assets/Editor/`):**
  - `CreatorStarterSceneBuilder.cs` — one-click scene builder (`Tools/Creator Starter/Build Starter Scene`)
  - `AltspaceLowPolyPurge.cs` — removes disallowed low-poly mesh smoke/steam
  - `AltspaceQuestOptimizer.cs` — ensures active URP pipeline asset, caps realtime lights (`<= 4`, no point shadows), strips legacy micro-normal maps (`_NORMALMAP` bloat), enables GPU instancing, deduplicates identical opaque materials, wires sibling `LODGroup`s (`0.45 / 0.18 / 0.03`), enforces Android ASTC caps, sets baked-safe reflection probes, and invokes static mesh combining during headless builds (`OptimizeActiveScene`)
  - `AltspaceStaticMeshCombiner.cs` — spatial `32 m` grid static mesh combiner preserving baked lightmaps, multi-material meshes, negative-scale transforms, transparent shaders, `BS.BSObjectId`, and `BS.BSSpawn`
  - `AltspaceShaderVariantStripper.cs` — `IPreprocessShaders` stripper dropping unused Forward+, SSAO, DBuffer decals, GBuffer, extra shadow/probe variants, and debug keywords during headless exports
  - `AltspaceWorldDoctor.cs` — flat WebRoot, spawn floor raycast, camera/listener, and smoke check
  - `AltspaceCreatorSdkBinder.cs`, `AltspaceEyeLevelCapture.cs`, and `AltspacePrivatePublish.cs` — Creator SDK binding, capture, and private/WIP headless publishing helpers
- **Flat `Assets/WebRoot/` Runtime (`index.html`, `script.js`, `altspace-shared-kit.js`, `world-target.json`):**
  - `script.js` — `createSetupSanctuary` (3s grace shield + center medallion), `createModularSkinManager` (`Daylight Studio`, `Sunset Coastal`, `Starlight Showcase`), circuit-breaker fetch, and 3 starter UX profiles
  - `altspace-shared-kit.js` v2.0 — reusable zero-dependency `BS.*`-compatible primitives including:
    - `createDeterministicRoundMachine` (`Idle -> Setup -> Active -> Complete -> Reset`, `SpaceState` sync + in-memory fallback, `45 s` stale-owner lease expiry, late-join hydration, reconnect-safe `claimRewardOnce(runId, userId)` dedup)
    - `createSeatOrStationLease` (`maxOccupants` contention cap, walk-away `releaseDistanceM` auto-release, `lockTimeoutMs` disconnect expiry)
    - Sanctuary, enemy rig animator, skin manager, circuit-breaker fetch, sky/cloud rig, fireworks show, and arrival plaque helpers
- **CI & Automated Hygiene (`tools/check-webroot.mjs` + `test/`):**
  - `tools/check-webroot.mjs` — validates flat `Assets/WebRoot/`, bare `world-asset` attribute on `<html>`, top-level local `<script>`/`<link>` references (no nested/missing paths), JS syntax, hardcoded secret patterns, JSON validity, and low-poly mesh smoke rules
  - `test/starter.test.mjs` — unit tests for sanctuary, skins, Blender LOD manifest, v2.0 round/lease primitives, and tooling invariants
  - `test/public-sanitize.test.mjs` — enforces zero proprietary world names, IDs, slugs, internal hosts, or private references across the entire public template

## v2.0 Quickstart (Step-by-Step)
1. **Bake PBR atlases & generate LODs (Blender `4.0.2`, headless CPU Cycles, zero `_NORMALMAP` bloat)**:
   ```bash
   # Starter plot props (pre-exported FBX/GLB models are already committed):
   blender --background --python blender/scripts/build_starter_assets.py

   # Baked-PBR 1024x1024 atlas + _LOD1/_LOD2 exporter smoke test:
   blender --background --factory-startup --python blender/scripts/bake_pbr_atlas.py -- \
     --smoke-test --out-dir /tmp/pbr_atlas_smoke --resolution 1024 --samples 16

   # Bake a custom preset atlas (e.g., limestone):
   blender --background --factory-startup --python blender/scripts/bake_pbr_atlas.py -- \
     --preset limestone --name plaza_pier --out-dir /tmp/plaza_out --resolution 1024 --samples 16
   ```
2. **Run local checks, WebRoot validation, sanitization & unit tests**:
   ```bash
   npm run check
   # or individually:
   python3 -m py_compile blender/scripts/*.py
   node tools/check-webroot.mjs Assets/WebRoot
   node --test test/*.test.mjs
   ```
3. **Open in Unity `6000.3.21f1`**:
   - Open this repository folder in Unity Hub (`Packages/manifest.json` installs `com.sidequest.creator-sdk@4.0.50` and URP `17.3.0`).
   - Run **Tools → Creator Starter → Build Starter Scene** to generate `Assets/Scenes/CreatorStarter.unity`.
   - `AltspaceShaderVariantStripper.cs` activates automatically during headless AssetBundle builds.
   - Run **Tools → Altspace Shared Kit → Optimize Scene for Quest 2 & 3** (or headless `-executeMethod AltspaceQuestOptimizer.OptimizeActiveScene`, which also invokes `AltspaceStaticMeshCombiner.CombineActiveScene(32f)` unless `ALTSPACE_DISABLE_STATIC_COMBINE=1`).
4. **Use `BS.*` Round & Station-Lease Primitives in `Assets/WebRoot/`**:
   ```js
   const { createDeterministicRoundMachine, createSeatOrStationLease } = globalThis.AltspaceSharedKit;

   const round = createDeterministicRoundMachine({
     roundId: "showcase-round",
     spaceState: bsSpaceState, // optional SpaceState handle; falls back to in-memory
     lockTimeoutMs: 45000,
     getLocalUserId: () => localUserId,
   });

   const station = createSeatOrStationLease({
     stationId: "console-a",
     maxOccupants: 1,
     releaseDistanceM: 4.0,
     lockTimeoutMs: 60000,
     spaceState: bsSpaceState,
     getUserDistanceM: (uid) => distanceToConsole(uid),
   });
   ```
   Remember: if you reference `altspace-shared-kit.js` from `index.html`, keep it top-level inside `Assets/WebRoot/` and verify with `node tools/check-webroot.mjs Assets/WebRoot`.
5. **Verify before publishing**:
   - Run **Tools → Altspace Fleet → Verify World** (`AltspaceWorldDoctor.VerifyAndReport`).
   - Keep `Assets/WebRoot/` completely flat (no subfolders, `<html lang="en" world-asset hide-space-info>`).
   - Run `AltspacePrivatePublish.BuildAndUpload` against your own private Creator SDK world ID before opening your plot to visitors.

## License
MIT — free to fork, remix, and build upon.
