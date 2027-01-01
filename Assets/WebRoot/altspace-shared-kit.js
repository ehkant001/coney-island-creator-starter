// AltspaceVR Shared Fleet Kit (BS.* Dual-Export Runtime Module)
// Works identically in Node.js CommonJS unit tests and AltspaceVR Assets/WebRoot/ browser scripts.
// Zero dependencies, zero low-poly mesh smoke/steam, zero extra BS.Browser bloat.
(function (root) {
  "use strict";

  function clamp(v, lo, hi) {
    return Math.max(lo, Math.min(hi, v));
  }

  /**
   * Setup / Loadout / Armory Sanctuary guard.
   * Prevents enemies from targeting, winding up, or damaging players while configuring loadouts,
   * inside lobby/setup/paused phases, during spawn graceMs, or inside sanctuaryBounds.
   */
  function createSetupSanctuary(options) {
    const opts = options || {};
    const graceMs = Math.max(0, Number.isFinite(opts.graceMs) ? opts.graceMs : 3000);
    const sanctuaryBounds = opts.sanctuaryBounds || null;
    let phase = opts.initialPhase || "setup"; // "setup" | "grace" | "active" | "paused"
    let graceUntilMs = 0;

    function isInsideBounds(pos) {
      if (!sanctuaryBounds || !pos) return false;
      const x = Number(pos.x);
      const y = Number.isFinite(Number(pos.y)) ? Number(pos.y) : null;
      const z = Number(pos.z);
      if (!Number.isFinite(x) || !Number.isFinite(z)) return false;
      const inX = x >= sanctuaryBounds.minX && x <= sanctuaryBounds.maxX;
      const inZ = z >= sanctuaryBounds.minZ && z <= sanctuaryBounds.maxZ;
      const inY = y === null || (
        (sanctuaryBounds.minY === undefined || y >= sanctuaryBounds.minY) &&
        (sanctuaryBounds.maxY === undefined || y <= sanctuaryBounds.maxY)
      );
      return inX && inZ && inY;
    }

    function enterSetup() {
      phase = "setup";
      graceUntilMs = 0;
      return phase;
    }

    function pause() {
      phase = "paused";
      return phase;
    }

    function startCombat(nowMs) {
      const t = Number.isFinite(nowMs) ? nowMs : Date.now();
      if (graceMs > 0) {
        phase = "grace";
        graceUntilMs = t + graceMs;
      } else {
        phase = "active";
        graceUntilMs = 0;
      }
      return phase;
    }

    function syncPhase(nowMs) {
      const t = Number.isFinite(nowMs) ? nowMs : Date.now();
      if (phase === "grace" && t >= graceUntilMs) {
        phase = "active";
      }
      return phase;
    }

    function getState(nowMs) {
      const cur = syncPhase(nowMs);
      const t = Number.isFinite(nowMs) ? nowMs : Date.now();
      return {
        phase: cur,
        graceRemainingMs: cur === "grace" ? Math.max(0, graceUntilMs - t) : 0,
        sanctuaryBounds,
      };
    }

    function isPlayerProtected(playerPos, nowMs) {
      const cur = syncPhase(nowMs);
      if (cur !== "active") return true;
      if (isInsideBounds(playerPos)) return true;
      return false;
    }

    function canEnemyAttack(playerPos, nowMs) {
      return !isPlayerProtected(playerPos, nowMs);
    }

    return {
      enterSetup,
      pause,
      startCombat,
      getState,
      isInsideBounds,
      isPlayerProtected,
      canEnemyAttack,
    };
  }

  /**
   * Quest-safe throttled articulated enemy animation & state evaluator (default 20 Hz).
   * Drives patrol orbits, leg/arm strides, torso yaw tracking, attack wind-up telegraphs,
   * hit stagger flashes, death collapse, and wave respawn without ever attacking during setup.
   */
  function createEnemyRigAnimator(options) {
    const opts = options || {};
    const tickHz = clamp(Number.isFinite(opts.tickHz) ? opts.tickHz : 20, 1, 60);
    const minStepMs = 1000 / tickHz;
    let lastTickMs = -Infinity;

    function computeYawDeg(dx, dz) {
      return (Math.atan2(dx, dz) * 180) / Math.PI;
    }

    function evaluate(enemy, context) {
      const ctx = context || {};
      const tSec = Number.isFinite(ctx.timeSec) ? ctx.timeSec : 0;
      const dtSec = clamp(Number.isFinite(ctx.dtSec) ? ctx.dtSec : 0.05, 0.001, 0.25);
      const nowMs = Number.isFinite(ctx.nowMs) ? ctx.nowMs : tSec * 1000;
      const playerPos = ctx.playerPos || { x: 0, y: 0, z: 0 };
      const sanctuary = ctx.sanctuary || null;
      const canAttack = sanctuary ? sanctuary.canEnemyAttack(playerPos, nowMs) : (ctx.canAttack !== false);

      const hp = Number.isFinite(enemy.hp) ? enemy.hp : 100;
      const maxHp = Math.max(1, Number.isFinite(enemy.maxHp) ? enemy.maxHp : 100);
      const anchor = enemy.anchor || { x: 0, y: 0, z: 0 };
      const patrolRadius = Math.max(0, Number.isFinite(enemy.patrolRadius) ? enemy.patrolRadius : 4);
      const patrolSpeed = Number.isFinite(enemy.patrolSpeed) ? enemy.patrolSpeed : 0.9;
      const phaseOffset = Number.isFinite(enemy.phaseOffset) ? enemy.phaseOffset : 0;
      const attackRange = Number.isFinite(enemy.attackRange) ? enemy.attackRange : 28;
      const windupSec = Number.isFinite(enemy.windupSec) ? enemy.windupSec : 0.65;
      const attackCooldownSec = Number.isFinite(enemy.attackCooldownSec) ? enemy.attackCooldownSec : 2.2;
      const hoverHeight = Number.isFinite(enemy.hoverHeight) ? enemy.hoverHeight : 0;

      if (hp <= 0) {
        return {
          id: enemy.id,
          state: "dead",
          x: anchor.x,
          y: anchor.y,
          z: anchor.z,
          yawDeg: enemy.lastYawDeg || 0,
          torsoPitchDeg: -72,
          leftArmPitchDeg: 35,
          rightArmPitchDeg: 35,
          leftLegPitchDeg: 0,
          rightLegPitchDeg: 0,
          emissivePulse: 0.05,
          isAttackFrame: false,
          collapseProgress: clamp((Number.isFinite(enemy.deadElapsedSec) ? enemy.deadElapsedSec : 0.5) / 0.5, 0, 1),
        };
      }

      if ((enemy.staggerUntilMs || 0) > nowMs) {
        return {
          id: enemy.id,
          state: "stagger",
          x: Number.isFinite(enemy.x) ? enemy.x : anchor.x,
          y: Number.isFinite(enemy.y) ? enemy.y : anchor.y + hoverHeight,
          z: Number.isFinite(enemy.z) ? enemy.z : anchor.z,
          yawDeg: enemy.lastYawDeg || 0,
          torsoPitchDeg: -16,
          leftArmPitchDeg: -35,
          rightArmPitchDeg: -20,
          leftLegPitchDeg: -8,
          rightLegPitchDeg: 10,
          emissivePulse: 1.0,
          isAttackFrame: false,
          collapseProgress: 0,
        };
      }

      const angle = tSec * patrolSpeed + phaseOffset;
      const px = anchor.x + Math.sin(angle) * patrolRadius;
      const pz = anchor.z + Math.cos(angle * 0.7) * (patrolRadius * 0.65);
      const bob = hoverHeight > 0
        ? hoverHeight + Math.sin(tSec * 2.4 + phaseOffset) * 0.35
        : Math.abs(Math.sin(tSec * patrolSpeed * 4.0 + phaseOffset)) * 0.06;
      const py = anchor.y + bob;

      const dx = playerPos.x - px;
      const dz = playerPos.z - pz;
      const dist = Math.hypot(dx, dz);

      let state = patrolRadius > 0.05 ? "patrol" : "idle";
      let yawDeg = patrolRadius > 0.05
        ? computeYawDeg(Math.cos(angle) * patrolRadius, -Math.sin(angle * 0.7) * patrolRadius * 0.455)
        : (enemy.lastYawDeg || 0);
      let torsoPitchDeg = Math.sin(tSec * 1.8 + phaseOffset) * 3;
      let leftArmPitchDeg = 0;
      let rightArmPitchDeg = 0;
      let leftLegPitchDeg = 0;
      let rightLegPitchDeg = 0;
      let emissivePulse = 0.35 + 0.15 * Math.sin(tSec * 2.2 + phaseOffset);
      let isAttackFrame = false;

      if (state === "patrol") {
        const stride = Math.sin(tSec * patrolSpeed * 4.0 + phaseOffset);
        leftLegPitchDeg = stride * 24;
        rightLegPitchDeg = -stride * 24;
        leftArmPitchDeg = -stride * 18;
        rightArmPitchDeg = stride * 18;
      }

      // Hard gate: never aggro, windup, or fire while player is protected in setup sanctuary!
      if (canAttack && dist <= attackRange) {
        yawDeg = computeYawDeg(dx, dz);
        const cyclePeriod = Math.max(0.5, windupSec + attackCooldownSec);
        const cyclePos = (tSec + phaseOffset) % cyclePeriod;
        if (cyclePos >= attackCooldownSec - 0.12 && cyclePos < attackCooldownSec) {
          state = "attack";
          torsoPitchDeg = 12;
          leftArmPitchDeg = -58;
          rightArmPitchDeg = -64;
          emissivePulse = 1.0;
          isAttackFrame = (nowMs - (enemy.lastAttackMs || -Infinity)) >= attackCooldownSec * 850;
          if (isAttackFrame && ctx.mutateEnemy) {
            enemy.lastAttackMs = nowMs;
          }
        } else if (cyclePos >= attackCooldownSec - windupSec && cyclePos < attackCooldownSec - 0.12) {
          state = "windup";
          const charge = (cyclePos - (attackCooldownSec - windupSec)) / Math.max(0.05, windupSec - 0.12);
          torsoPitchDeg = -8 * charge;
          leftArmPitchDeg = -40 * charge;
          rightArmPitchDeg = -45 * charge;
          emissivePulse = 0.6 + 0.4 * charge;
        } else {
          state = "aggro";
          torsoPitchDeg = 4;
          emissivePulse = 0.55 + 0.15 * Math.sin(tSec * 5.0);
        }
      }

      if (ctx.mutateEnemy) {
        enemy.x = px;
        enemy.y = py;
        enemy.z = pz;
        enemy.lastYawDeg = yawDeg;
      }

      return {
        id: enemy.id,
        state,
        x: px,
        y: py,
        z: pz,
        yawDeg,
        torsoPitchDeg,
        leftArmPitchDeg,
        rightArmPitchDeg,
        leftLegPitchDeg,
        rightLegPitchDeg,
        emissivePulse,
        hpRatio: clamp(hp / maxHp, 0, 1),
        isAttackFrame,
        collapseProgress: 0,
        dtSec,
      };
    }

    function stepBatch(enemies, context, force) {
      const ctx = context || {};
      const nowMs = Number.isFinite(ctx.nowMs) ? ctx.nowMs : Date.now();
      if (!force && nowMs - lastTickMs < minStepMs) {
        return { skipped: true, poses: [] };
      }
      lastTickMs = nowMs;
      const list = Array.isArray(enemies) ? enemies : [];
      return {
        skipped: false,
        poses: list.map((e) => evaluate(e, ctx)),
      };
    }

    return { tickHz, minStepMs, evaluate, stepBatch };
  }

  /**
   * Modular Skin_* root switcher shared across worlds (Evergreen, NYE Ball Drop, Solar Storm, etc.).
   */
  function createModularSkinManager(config) {
    const cfg = config || {};
    const skins = Array.isArray(cfg.skins) ? cfg.skins : [];
    const byId = new Map(skins.map((s) => [s.id, s]));
    let activeId = byId.has(cfg.defaultSkin) ? cfg.defaultSkin : (skins[0] ? skins[0].id : "");

    function getActive() {
      return byId.get(activeId) || null;
    }

    function list() {
      return skins.slice();
    }

    async function apply(id, scene) {
      if (!byId.has(id)) return { ok: false, reason: "unknown-skin" };
      activeId = id;
      if (scene && typeof scene.Find === "function") {
        for (const s of skins) {
          if (!s.rootObject) continue;
          const obj = await Promise.resolve(scene.Find(s.rootObject)).catch(() => null);
          if (obj && typeof obj.SetActive === "function") {
            await Promise.resolve(obj.SetActive(s.id === activeId)).catch(() => null);
          }
        }
      }
      return { ok: true, skin: byId.get(activeId) };
    }

    return { list, getActive, apply };
  }

  /**
   * Bounded fetch wrapper with per-origin circuit breaker and teardown abort support.
   * Stops unreachable/CORS-blocked endpoints from flooding Player.log.
   */
  function createCircuitBreakerFetch(options) {
    const opts = options || {};
    const fetchImpl = opts.fetchImpl || (typeof fetch === "function" ? fetch : null);
    const maxFailures = Math.max(1, Number.isFinite(opts.maxFailures) ? opts.maxFailures : 2);
    const cooldownMs = Math.max(1000, Number.isFinite(opts.cooldownMs) ? opts.cooldownMs : 30000);
    const timeoutMs = Math.max(500, Number.isFinite(opts.timeoutMs) ? opts.timeoutMs : 4000);
    const nowFn = opts.nowFn || (() => Date.now());
    const states = new Map();
    const timers = new Set();
    let disposed = false;

    function originOf(url) {
      try {
        return new URL(String(url), "https://local.invalid").origin;
      } catch {
        return String(url);
      }
    }

    function getState(url) {
      const key = originOf(url);
      if (!states.has(key)) states.set(key, { failures: 0, openUntilMs: 0, suppressed: 0 });
      return states.get(key);
    }

    async function guardedFetch(url, init) {
      if (disposed) return { ok: false, skipped: true, reason: "disposed" };
      if (!fetchImpl) return { ok: false, skipped: true, reason: "fetch-unavailable" };
      const st = getState(url);
      const now = nowFn();
      if (st.openUntilMs > now) {
        st.suppressed += 1;
        return { ok: false, skipped: true, reason: "circuit-open", retryAtMs: st.openUntilMs };
      }

      const controller = typeof AbortController === "function" ? new AbortController() : null;
      const tHandle = controller ? setTimeout(() => controller.abort(), timeoutMs) : null;
      try {
        const res = await fetchImpl(url, controller ? Object.assign({}, init, { signal: controller.signal }) : init);
        if (res && res.ok) {
          st.failures = 0;
          st.openUntilMs = 0;
          return { ok: true, response: res };
        }
        st.failures += 1;
        if (st.failures >= maxFailures) st.openUntilMs = nowFn() + cooldownMs;
        return { ok: false, skipped: false, status: res ? res.status : 0, response: res };
      } catch (err) {
        st.failures += 1;
        if (st.failures >= maxFailures) st.openUntilMs = nowFn() + cooldownMs;
        return { ok: false, skipped: false, reason: "network-error", error: String(err && err.message ? err.message : err) };
      } finally {
        if (tHandle !== null) clearTimeout(tHandle);
      }
    }

    function trackInterval(fn, ms) {
      if (disposed) return null;
      const id = setInterval(() => {
        if (!disposed) fn();
      }, ms);
      timers.add(id);
      return id;
    }

    function dispose() {
      disposed = true;
      for (const id of timers) clearInterval(id);
      timers.clear();
    }

    function snapshot() {
      const out = {};
      for (const [k, v] of states.entries()) out[k] = Object.assign({}, v);
      return { disposed, origins: out };
    }

    return { guardedFetch, trackInterval, dispose, snapshot };
  }

  /**
   * UX Profile 1 — Action / Tactical (arenas, flight ranges, and drill venues).
   * Guarantees Setup Sanctuary (>= 3s grace), waist-high helm/loadout switcher, wave/objective HUD state,
   * clean reset handler, and throttled hit/pickup cues.
   */
  function createActionTacticalProfile(options) {
    const opts = options || {};
    const graceMs = Math.max(3000, Number.isFinite(opts.graceMs) ? opts.graceMs : 3000);
    const sanctuary = opts.sanctuary || createSetupSanctuary({
      sanctuaryBounds: opts.sanctuaryBounds || null,
      graceMs,
      initialPhase: opts.initialPhase || "setup",
    });
    const loadouts = Array.isArray(opts.loadouts) ? opts.loadouts.slice() : ["standard"];
    let activeLoadout = loadouts.includes(opts.defaultLoadout) ? opts.defaultLoadout : loadouts[0];
    let wave = 1;
    let score = 0;
    let objective = opts.initialObjective || "Ready at Setup Sanctuary";
    let lastCueMs = -Infinity;
    const minCueIntervalMs = Math.max(50, Number.isFinite(opts.minCueIntervalMs) ? opts.minCueIntervalMs : 120);
    const netGuard = opts.netGuard || null;
    const onReset = typeof opts.onReset === "function" ? opts.onReset : null;
    const onAction = typeof opts.onAction === "function" ? opts.onAction : null;

    function selectLoadout(id) {
      if (!loadouts.includes(id)) return { ok: false, reason: "unknown-loadout" };
      activeLoadout = id;
      return { ok: true, loadout: activeLoadout };
    }

    function beginWave(waveNum, nowMs, objectiveText) {
      wave = Math.max(1, Number.isFinite(waveNum) ? Math.floor(waveNum) : wave);
      if (objectiveText) objective = String(objectiveText);
      const phase = sanctuary.startCombat(nowMs);
      return { phase, wave, objective };
    }

    function recordCue(kind, deltaScore, nowMs) {
      const t = Number.isFinite(nowMs) ? nowMs : Date.now();
      if (Number.isFinite(deltaScore)) score += deltaScore;
      if (t - lastCueMs < minCueIntervalMs) return { throttled: true, score };
      lastCueMs = t;
      if (onAction) onAction({ kind, deltaScore: deltaScore || 0, score, wave, t });
      return { throttled: false, kind, score, wave };
    }

    function reset(nowMs) {
      wave = 1;
      score = 0;
      objective = opts.initialObjective || "Ready at Setup Sanctuary";
      sanctuary.enterSetup();
      if (onReset) onReset({ nowMs: Number.isFinite(nowMs) ? nowMs : Date.now() });
      return getHudState(nowMs);
    }

    function getHudState(nowMs) {
      const st = sanctuary.getState(nowMs);
      return {
        profile: "action-tactical",
        helmId: opts.helmId || "Helm_Main",
        hudId: opts.hudId || "HUD_Tactical",
        phase: st.phase,
        graceRemainingMs: st.graceRemainingMs,
        loadout: activeLoadout,
        wave,
        score,
        objective,
      };
    }

    return {
      profile: "action-tactical",
      sanctuary,
      netGuard,
      selectLoadout,
      beginWave,
      recordCue,
      reset,
      getHudState,
    };
  }

  /**
   * UX Profile 2 — District / Explorer (parks, plazas, waterfronts, and civic districts).
   * Composes rideable scooter/dock checkout & return state, filterable clickable Wayfinding Map Board
   * (All / Landmarks / Activities), live 3D distance HUD, modular Skin Switcher, and circuit-breaker fetch.
   */
  function createDistrictExplorerProfile(options) {
    const opts = options || {};
    const stops = Array.isArray(opts.mapStops) ? opts.mapStops.slice() : [];
    const categories = Array.isArray(opts.categories) && opts.categories.length > 0
      ? opts.categories.slice()
      : ["All", "Landmarks", "Activities"];
    const scooters = Array.isArray(opts.scooters) ? opts.scooters.slice() : [];
    const docks = Array.isArray(opts.docks) ? opts.docks.slice() : [];
    const skinManager = opts.skinManager || null;
    const netGuard = opts.netGuard || createCircuitBreakerFetch();
    let activeCategory = categories[0];
    let activeScooterId = null;
    let selectedStopId = stops[0] ? stops[0].id : null;

    function setCategory(cat) {
      if (!categories.includes(cat)) return { ok: false, reason: "unknown-category" };
      activeCategory = cat;
      return { ok: true, category: activeCategory, stops: getFilteredStops() };
    }

    function getFilteredStops() {
      if (activeCategory === "All") return stops.slice();
      return stops.filter((s) => String(s.category || "").toLowerCase() === activeCategory.toLowerCase());
    }

    function selectStop(stopId, playerPos) {
      const target = stops.find((s) => s.id === stopId);
      if (!target) return { ok: false, reason: "unknown-stop" };
      selectedStopId = target.id;
      return { ok: true, stop: target, distanceM: distanceToStop(target, playerPos) };
    }

    function distanceToStop(stop, playerPos) {
      if (!stop || !playerPos) return null;
      const sx = Number(stop.x);
      const sy = Number.isFinite(Number(stop.y)) ? Number(stop.y) : 0;
      const sz = Number(stop.z);
      const px = Number(playerPos.x);
      const py = Number.isFinite(Number(playerPos.y)) ? Number(playerPos.y) : 0;
      const pz = Number(playerPos.z);
      if (!Number.isFinite(sx) || !Number.isFinite(sz) || !Number.isFinite(px) || !Number.isFinite(pz)) return null;
      return Math.round(Math.hypot(sx - px, sy - py, sz - pz) * 10) / 10;
    }

    function mountScooter(scooterId) {
      const found = scooters.find((s) => (typeof s === "string" ? s : s.id) === scooterId);
      if (!found && scooters.length > 0) return { ok: false, reason: "unknown-scooter" };
      activeScooterId = scooterId;
      return { ok: true, scooterId: activeScooterId };
    }

    function dockScooter(dockId) {
      const validDock = docks.length === 0 || docks.some((d) => (typeof d === "string" ? d : d.id) === dockId);
      if (!validDock) return { ok: false, reason: "unknown-dock" };
      const returned = activeScooterId;
      activeScooterId = null;
      return { ok: true, returnedScooterId: returned, dockId: dockId || null };
    }

    function getHudState(playerPos) {
      const selected = stops.find((s) => s.id === selectedStopId) || null;
      return {
        profile: "district-explorer",
        categories: categories.slice(),
        activeCategory,
        visibleStopCount: getFilteredStops().length,
        selectedStopId,
        distanceToSelectedM: selected ? distanceToStop(selected, playerPos) : null,
        activeScooterId,
        activeSkin: skinManager ? skinManager.getActive() : null,
      };
    }

    return {
      profile: "district-explorer",
      skinManager,
      netGuard,
      setCategory,
      getFilteredStops,
      selectStop,
      distanceToStop,
      mountScooter,
      dockScooter,
      getHudState,
    };
  }

  /**
   * UX Profile 3 — Ambient / Contemplative (dignity-guarded plazas, lounges, gardens, and academies).
   * Quiet diegetic plaques/tour progression + lighting/season Skin Switcher + guarded networking.
   * When dignityMode is true, rejects any combat, enemy, scoring, or arcade feature configuration.
   */
  function createAmbientContemplativeProfile(options) {
    const opts = options || {};
    const dignityMode = opts.dignityMode === true;
    if (dignityMode) {
      const forbidden = ["enemies", "combat", "weapons", "score", "scoring", "arcade", "leaderboard", "wave"];
      for (const key of forbidden) {
        if (opts[key]) {
          throw new Error("dignityMode forbids non-contemplative option: " + key);
        }
      }
    }
    const plaques = Array.isArray(opts.plaques) ? opts.plaques.slice() : [];
    const skinManager = opts.skinManager || null;
    const netGuard = opts.netGuard || createCircuitBreakerFetch();
    let currentIndex = 0;

    function getCurrentPlaque() {
      return plaques[currentIndex] || null;
    }

    function nextPlaque() {
      if (plaques.length === 0) return null;
      currentIndex = (currentIndex + 1) % plaques.length;
      return getCurrentPlaque();
    }

    function prevPlaque() {
      if (plaques.length === 0) return null;
      currentIndex = (currentIndex - 1 + plaques.length) % plaques.length;
      return getCurrentPlaque();
    }

    function selectPlaque(id) {
      const idx = plaques.findIndex((p) => p && p.id === id);
      if (idx < 0) return { ok: false, reason: "unknown-plaque" };
      currentIndex = idx;
      return { ok: true, plaque: plaques[idx] };
    }

    function getState() {
      return {
        profile: "ambient-contemplative",
        dignityMode,
        plaqueIndex: currentIndex,
        plaqueCount: plaques.length,
        currentPlaque: getCurrentPlaque(),
        activeSkin: skinManager ? skinManager.getActive() : null,
      };
    }

    return {
      profile: "ambient-contemplative",
      dignityMode,
      skinManager,
      netGuard,
      getCurrentPlaque,
      nextPlaque,
      prevPlaque,
      selectPlaque,
      getState,
    };
  }

  /**
   * Locks sky cloud drift strictly to the horizontal world XZ wind plane (vy === 0, zero pitch/roll)
   * so clouds never drift sideways across vertical axes regardless of prefab rotation.
   */
  function createNaturalSkyCloudRig(options) {
    const opts = options || {};
    const windHeadingDeg = Number.isFinite(opts.windHeadingDeg) ? opts.windHeadingDeg : 72;
    const speedMps = clamp(Number.isFinite(opts.speedMps) ? opts.speedMps : 1.4, 0, 25);
    const altitudeM = Number.isFinite(opts.altitudeM) ? opts.altitudeM : 95;
    const boundsRadiusM = Math.max(40, Number.isFinite(opts.boundsRadiusM) ? opts.boundsRadiusM : 480);
    const rad = (windHeadingDeg * Math.PI) / 180;
    const vx = Math.cos(rad) * speedMps;
    const vz = Math.sin(rad) * speedMps;

    function getVelocity() {
      return { x: vx, y: 0, z: vz };
    }

    function getRotationEuler(yawDeg) {
      return { x: 0, y: Number.isFinite(yawDeg) ? yawDeg : 0, z: 0 };
    }

    function stepCloud(pos, dtSec) {
      const p = pos || { x: 0, y: altitudeM, z: 0 };
      const dt = clamp(Number.isFinite(dtSec) ? dtSec : 0, 0, 5);
      const span = boundsRadiusM * 2;
      let nx = (Number.isFinite(p.x) ? p.x : 0) + vx * dt;
      let nz = (Number.isFinite(p.z) ? p.z : 0) + vz * dt;
      while (nx > boundsRadiusM) nx -= span;
      while (nx < -boundsRadiusM) nx += span;
      while (nz > boundsRadiusM) nz -= span;
      while (nz < -boundsRadiusM) nz += span;
      return {
        x: nx,
        y: Number.isFinite(p.y) ? p.y : altitudeM,
        z: nz,
      };
    }

    return {
      windHeadingDeg,
      speedMps,
      altitudeM,
      boundsRadiusM,
      getVelocity,
      getRotationEuler,
      stepCloud,
    };
  }

  /**
   * Leader-elected synchronized celebration display runtime (SpaceState + OneShot clock).
   * Enforces >= 16x12 high-segment starburst shells (default 20x14), <= 4 active point lights,
   * smooth dusk/daylight intensity curve, and hard rejection when dignityMode is true.
   */
  function createSharedFireworksShow(options) {
    const opts = options || {};
    if (opts.dignityMode === true) {
      throw new Error("dignityMode forbids fireworks shows");
    }
    const segs = opts.sparkSegments || { width: 20, height: 14 };
    const width = Number.isFinite(segs.width) ? Math.floor(segs.width) : 20;
    const height = Number.isFinite(segs.height) ? Math.floor(segs.height) : 14;
    if (width < 16 || height < 12) {
      throw new Error("Low-poly spark spheres forbidden; use >= 16x12 starburst geometry");
    }
    const channel = typeof opts.channel === "string" && opts.channel ? opts.channel : "shared-fireworks-v1";
    const stateKey = typeof opts.stateKey === "string" && opts.stateKey ? opts.stateKey : "shared_fireworks_state";
    const maxRealtimeLights = clamp(Number.isFinite(opts.maxRealtimeLights) ? Math.floor(opts.maxRealtimeLights) : 2, 0, 4);
    const durationSec = clamp(Number.isFinite(opts.durationSec) ? opts.durationSec : 180, 10, 1800);
    const duskRampSec = clamp(Number.isFinite(opts.duskRampSec) ? opts.duskRampSec : 12, 1, 60);
    const sites = Array.isArray(opts.sites) && opts.sites.length > 0
      ? opts.sites.map((s, idx) => ({
          id: (s && s.id) || "site-" + (idx + 1),
          x: Number.isFinite(Number(s && s.x)) ? Number(s.x) : idx * 18 - 9,
          y: Number.isFinite(Number(s && s.y)) ? Number(s.y) : 0,
          z: Number.isFinite(Number(s && s.z)) ? Number(s.z) : 40,
          burstHeightM: clamp(Number.isFinite(Number(s && s.burstHeightM)) ? Number(s.burstHeightM) : 52, 18, 140),
        }))
      : [{ id: "site-1", x: 0, y: 0, z: 45, burstHeightM: 55 }];
    const cuePlan = Array.isArray(opts.cuePlan) && opts.cuePlan.length > 0
      ? opts.cuePlan.slice()
      : [
          { tSec: 0, siteIndex: 0, colorHex: "#ffbe55", style: "chrysanthemum", radiusM: 12 },
          { tSec: 3.5, siteIndex: 0, colorHex: "#5ce1ff", style: "willow", radiusM: 14 },
          { tSec: 7.0, siteIndex: 0, colorHex: "#ff6b9d", style: "peony", radiusM: 13 },
          { tSec: 11.0, siteIndex: 0, colorHex: "#b6ff70", style: "brocade", radiusM: 15 },
        ];

    let activeState = { running: false, startedAtMs: 0, leaderId: null };
    let disposed = false;

    function start(nowMs, leaderId) {
      if (disposed) return { ok: false, reason: "disposed" };
      const t = Number.isFinite(nowMs) ? nowMs : Date.now();
      activeState = { running: true, startedAtMs: t, leaderId: leaderId || "local" };
      return { ok: true, state: { ...activeState } };
    }

    function stop() {
      activeState = { running: false, startedAtMs: 0, leaderId: null };
      return { ok: true, state: { ...activeState } };
    }

    function applySpaceState(remote) {
      if (disposed || !remote || typeof remote !== "object") return false;
      activeState = {
        running: Boolean(remote.running),
        startedAtMs: Number.isFinite(remote.startedAtMs) ? remote.startedAtMs : 0,
        leaderId: typeof remote.leaderId === "string" ? remote.leaderId : null,
      };
      return true;
    }

    function getSpaceState() {
      return { ...activeState, channel, stateKey };
    }

    function evaluateFrame(nowMs) {
      if (disposed || !activeState.running) {
        return { running: false, elapsedSec: 0, duskFactor: 0, activeCues: [], activeLights: 0 };
      }
      const t = Number.isFinite(nowMs) ? nowMs : Date.now();
      const elapsedSec = Math.max(0, (t - activeState.startedAtMs) / 1000);
      if (elapsedSec >= durationSec) {
        activeState.running = false;
        return { running: false, elapsedSec, duskFactor: 0, activeCues: [], activeLights: 0 };
      }
      const fadeIn = clamp(elapsedSec / duskRampSec, 0, 1);
      const fadeOut = clamp((durationSec - elapsedSec) / duskRampSec, 0, 1);
      const duskFactor = Math.round(Math.min(fadeIn, fadeOut) * 1000) / 1000;
      const cycleLen = Math.max(4, cuePlan[cuePlan.length - 1].tSec + 4);
      const cycleT = elapsedSec % cycleLen;
      const activeCues = [];
      for (let i = 0; i < cuePlan.length; i++) {
        const cue = cuePlan[i];
        const age = cycleT - cue.tSec;
        if (age >= 0 && age <= 2.6) {
          const site = sites[(cue.siteIndex || 0) % sites.length];
          activeCues.push({
            siteId: site.id,
            x: site.x,
            y: site.y + site.burstHeightM,
            z: site.z,
            colorHex: cue.colorHex || "#ffbe55",
            style: cue.style || "chrysanthemum",
            progress: Math.round((age / 2.6) * 1000) / 1000,
            radiusM: cue.radiusM || 12,
            sparkSegments: { width, height },
          });
        }
      }
      return {
        running: true,
        elapsedSec,
        duskFactor,
        activeCues,
        activeLights: Math.min(maxRealtimeLights, activeCues.length),
      };
    }

    function dispose() {
      disposed = true;
      activeState = { running: false, startedAtMs: 0, leaderId: null };
    }

    return {
      channel,
      stateKey,
      sites,
      cuePlan,
      sparkSegments: { width, height },
      maxRealtimeLights,
      durationSec,
      start,
      stop,
      applySpaceState,
      getSpaceState,
      evaluateFrame,
      dispose,
    };
  }

  /**
   * Surface 3 in-world VR Work-In-Progress arrival plaque spec + BS.* mounter.
   * Placed waist-high (y = 0.98 m) and side-offset (|x| >= 2.0 m) so hero spawn sightlines stay clear.
   * Uses understated architectural bronze/slate palette when dignityMode is true.
   */
  function createWipArrivalPlaque(options) {
    const opts = options || {};
    const dignityMode = opts.dignityMode === true;
    const rawX = Number.isFinite(opts.x) ? opts.x : 2.8;
    const safeX = Math.abs(rawX) < 2.0 ? (rawX < 0 ? -2.4 : 2.4) : rawX;
    const safeY = clamp(Number.isFinite(opts.y) ? opts.y : 0.98, 0.78, 1.32);
    const safeZ = Number.isFinite(opts.z) ? opts.z : 2.4;
    const yawDeg = Number.isFinite(opts.yawDeg) ? opts.yawDeg : (safeX > 0 ? -22 : 22);
    const title = String(opts.title || "Live World — WIP").trim();
    const badge = String(opts.badge || (dignityMode ? "QUIET PREVIEW · WIP" : "WORK IN PROGRESS · LIVE BUILD")).trim();
    const notes = String(opts.notes || (dignityMode ? "Respectful work-in-progress tribute environment." : "Live public build updated automatically as features ship.")).trim();
    const revision = String(opts.revision || "live").trim();
    const palette = dignityMode
      ? { frame: [0.24, 0.25, 0.27, 1], face: [0.09, 0.10, 0.12, 1], accent: [0.68, 0.56, 0.36, 1], text: [0.92, 0.91, 0.88, 1] }
      : { frame: [0.16, 0.21, 0.30, 1], face: [0.07, 0.09, 0.14, 1], accent: [0.96, 0.68, 0.22, 1], text: [0.96, 0.97, 0.99, 1] };
    const placement = { x: safeX, y: safeY, z: safeZ, yawDeg };

    async function mountBs(BS, scene) {
      if (!BS || !BS.GameObject || !BS.Vector3) return null;
      const v3 = (x, y, z) => new BS.Vector3(x, y, z);
      const v4 = (c) => new BS.Vector4(c[0], c[1], c[2], c[3]);
      const rootObj = await new BS.GameObject({
        name: "WIP_Arrival_Plaque_Root",
        localPosition: v3(placement.x, placement.y, placement.z),
      }).Async();
      if (rootObj.SetEulerAngles) await rootObj.SetEulerAngles(v3(0, placement.yawDeg, 0));
      const post = await new BS.GameObject({ name: "WIP_Plaque_Post", parent: rootObj, localPosition: v3(0, -0.49, 0.03) }).Async();
      await post.AddComponent(new BS.Box({ width: 0.08, height: 0.98, depth: 0.08 }));
      await post.AddComponent(new BS.Material({ color: v4(palette.frame) }));

      const board = await new BS.GameObject({ name: "WIP_Plaque_Panel", parent: rootObj, localPosition: v3(0, 0.08, 0) }).Async();
      await board.AddComponent(new BS.Box({ width: 1.06, height: 0.58, depth: 0.05 }));
      await board.AddComponent(new BS.Material({ color: v4(palette.face) }));

      const bar = await new BS.GameObject({ name: "WIP_Plaque_Banner", parent: board, localPosition: v3(0, 0.22, -0.03) }).Async();
      await bar.AddComponent(new BS.Box({ width: 0.98, height: 0.09, depth: 0.015 }));
      await bar.AddComponent(new BS.Material({ color: v4(palette.accent) }));

      if (BS.Text) {
        const label = await new BS.GameObject({ name: "WIP_Plaque_Text", parent: board, localPosition: v3(0, -0.03, -0.035) }).Async();
        await label.AddComponent(new BS.Text({
          text: badge + "\n" + title + "\n" + notes + "\nBuild: " + revision,
          fontSize: 0.9,
          color: v4(palette.text),
          width: 0.94,
          height: 0.42,
        }));
      }
      return rootObj;
    }

    return {
      title,
      badge,
      notes,
      revision,
      dignityMode,
      palette,
      placement,
      mountBs,
    };
  }

  const api = {
    createSetupSanctuary,
    createEnemyRigAnimator,
    createModularSkinManager,
    createCircuitBreakerFetch,
    createActionTacticalProfile,
    createDistrictExplorerProfile,
    createAmbientContemplativeProfile,
    createNaturalSkyCloudRig,
    createSharedFireworksShow,
    createWipArrivalPlaque,
  };

  if (typeof module !== "undefined" && module.exports) {
    module.exports = api;
  }
  if (typeof root !== "undefined") {
    root.AltspaceSharedKit = api;
  }
})(typeof globalThis !== "undefined" ? globalThis : this);
