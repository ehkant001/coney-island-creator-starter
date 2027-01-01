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
