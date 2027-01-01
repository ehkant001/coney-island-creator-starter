// Creator Starter Plot — Flat Dual-Export Runtime (Creator SDK 4.0.50 BS.* + Node.js tests)
// Clean public template showcasing createSetupSanctuary & createModularSkinManager.
// Zero dependencies, zero low-poly mesh smoke/steam.
(function (root) {
  "use strict";

  const SPAWN_POS = { x: 0, y: 0.4, z: -6.5 };

  function createSetupSanctuary(options) {
    const opts = options || {};
    const graceMs = Math.max(0, Number.isFinite(opts.graceMs) ? opts.graceMs : 3000);
    const sanctuaryBounds = opts.sanctuaryBounds || null;
    let phase = opts.initialPhase || "setup";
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
      if (phase === "grace" && t >= graceUntilMs) phase = "active";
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
      return isInsideBounds(playerPos);
    }

    function canEnemyAttack(playerPos, nowMs) {
      return !isPlayerProtected(playerPos, nowMs);
    }

    return { enterSetup, startCombat, getState, isInsideBounds, isPlayerProtected, canEnemyAttack };
  }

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
   * UX Profile 1 — Action / Tactical (generic starter template profile).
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

    return { profile: "action-tactical", sanctuary, netGuard, selectLoadout, beginWave, recordCue, reset, getHudState };
  }

  /**
   * UX Profile 2 — District / Explorer (generic starter template profile).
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
   * UX Profile 3 — Ambient / Contemplative (generic starter template profile).
   * When dignityMode is true, rejects non-contemplative options.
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

  const SKINS = [
    { id: "daylight-studio", label: "Daylight Studio", rootObject: "Skin_DaylightStudio", accent: "#22d3ee" },
    { id: "sunset-coastal", label: "Sunset Coastal", rootObject: "Skin_SunsetCoastal", accent: "#fb923c" },
    { id: "starlight-showcase", label: "Starlight Showcase", rootObject: "Skin_StarlightShowcase", accent: "#a78bfa" },
  ];

  function createStarterApp(options) {
    const opts = options || {};
    const sanctuary = createSetupSanctuary({
      initialPhase: "setup",
      graceMs: Number.isFinite(opts.graceMs) ? opts.graceMs : 3000,
      sanctuaryBounds: { minX: -4.5, maxX: 4.5, minY: 0, maxY: 4, minZ: -4.5, maxZ: 4.5 },
    });
    const skinManager = createModularSkinManager({
      skins: SKINS,
      defaultSkin: opts.defaultSkin || "daylight-studio",
    });

    return {
      sanctuary,
      skinManager,
      spawnPos: Object.assign({}, SPAWN_POS),
      getSnapshot(pos, nowMs) {
        const st = sanctuary.getState(nowMs);
        return {
          phase: st.phase,
          graceRemainingMs: st.graceRemainingMs,
          protected: sanctuary.isPlayerProtected(pos || SPAWN_POS, nowMs),
          activeSkin: skinManager.getActive(),
        };
      },
    };
  }

  function bootBrowser() {
    if (typeof document === "undefined" || typeof window === "undefined") return;
    if (window.__starterBooted) return;
    window.__starterBooted = true;

    const scene = typeof BS !== "undefined" && BS.BanterScene ? BS.BanterScene.GetInstance() : null;
    const app = createStarterApp();
    window.CreatorStarterApp = app;

    const pill = document.getElementById("sanctuary-pill");
    const statusText = document.getElementById("status-text");
    const skinSelect = document.getElementById("skin-select");
    const btnPhase = document.getElementById("btn-toggle-phase");
    const btnSpawn = document.getElementById("btn-spawn");

    function render() {
      const snap = app.getSnapshot(app.spawnPos);
      if (pill) {
        pill.textContent = snap.phase === "setup" ? "Setup Sanctuary" : (snap.phase === "grace" ? "Grace Shield" : "Active Mode");
      }
      if (btnPhase) {
        btnPhase.textContent = snap.phase === "setup" ? "Enter Active Mode" : "Return to Setup";
      }
      if (statusText) {
        const skinName = snap.activeSkin ? snap.activeSkin.label : "Default";
        const gSec = (snap.graceRemainingMs / 1000).toFixed(1);
        statusText.textContent = snap.phase === "grace"
          ? `Grace shield active (${gSec}s remaining) — Skin: ${skinName}`
          : `${snap.protected ? "Protected" : "Active"} (${snap.phase}) — Skin: ${skinName}`;
      }
    }

    if (skinSelect) {
      skinSelect.addEventListener("change", () => {
        app.skinManager.apply(skinSelect.value, scene).then(render);
      });
    }
    if (btnPhase) {
      btnPhase.addEventListener("click", () => {
        const cur = app.sanctuary.getState().phase;
        if (cur === "setup") app.sanctuary.startCombat();
        else app.sanctuary.enterSetup();
        render();
      });
    }
    if (btnSpawn) {
      btnSpawn.addEventListener("click", () => {
        if (scene && typeof scene.TeleportTo === "function") {
          try {
            const res = scene.TeleportTo(app.spawnPos, 0, true);
            if (res && typeof res.catch === "function") res.catch(() => {});
          } catch (_) {}
        }
        app.sanctuary.enterSetup();
        render();
      });
    }

    const timerId = setInterval(() => {
      if (app.sanctuary.getState().phase === "grace") render();
    }, 250);
    window.addEventListener("pagehide", () => clearInterval(timerId));
    window.addEventListener("beforeunload", () => clearInterval(timerId));

    app.skinManager.apply("daylight-studio", scene).catch(() => {});
    render();
  }

  const api = {
    SPAWN_POS,
    SKINS,
    createSetupSanctuary,
    createModularSkinManager,
    createCircuitBreakerFetch,
    createActionTacticalProfile,
    createDistrictExplorerProfile,
    createAmbientContemplativeProfile,
    createStarterApp,
  };

  if (typeof module !== "undefined" && module.exports) {
    module.exports = api;
  }
  if (typeof root !== "undefined") {
    root.CreatorStarterWorld = api;
  }
  if (typeof document !== "undefined") {
    if (document.readyState === "loading") {
      document.addEventListener("DOMContentLoaded", bootBrowser);
    } else {
      bootBrowser();
    }
  }
})(typeof globalThis !== "undefined" ? globalThis : this);
