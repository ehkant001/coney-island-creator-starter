# Creator Starter Plot (Public Template)

Clean, public **Unity `6000.3.21f1` URP + SideQuest Creator SDK `4.0.50` + headless Blender `4.0.2`** starter plot template. Contains **zero proprietary assets, textures, or branding**.

## What's Included
- **Blender 4.0.2 Starter Models (`Assets/Starter/Models/` + `blender/exports/glb/` + `manifest.json`):**
  - `arch_creator_plot_plinth.fbx` — beveled 24 m × 24 m exhibition plot plinth with center medallion and 4 corner bollards
  - `prop_welcome_signpost.fbx` — smooth beveled signpost with twin display panels and directional blade
- **Unity Editor Tooling (`Assets/Editor/`):**
  - `CreatorStarterSceneBuilder.cs` — one-click scene builder (`Tools/Creator Starter/Build Starter Scene`)
  - `AltspaceLowPolyPurge.cs` — removes disallowed low-poly mesh smoke/steam
  - `AltspaceQuestOptimizer.cs` — Quest 2/3 renderer, realtime-light, and collider budget audit
  - `AltspaceWorldDoctor.cs` — flat WebRoot, spawn floor raycast, camera/listener, and smoke check
  - `AltspacePrivatePublish.cs` — headless private-world build/upload helper
- **Flat `Assets/WebRoot/` Runtime (`index.html`, `script.js`):**
  - `createSetupSanctuary`: safe setup/loadout gating, 3s grace shield, and spatial medallion protection
  - `createModularSkinManager`: instant `Skin_*` root switching (`Daylight Studio`, `Sunset Coastal`, `Starlight Showcase`)

## Quick Start (Step-by-Step)
1. **Generate 3D models** (optional — pre-exported FBX/GLB models are already committed):
   ```bash
   blender --background --python blender/scripts/build_starter_assets.py
   ```
2. **Run local checks & unit tests**:
   ```bash
   npm run check
   ```
3. **Open in Unity `6000.3.21f1`**:
   - Open this repository folder in Unity Hub (`Packages/manifest.json` installs `com.sidequest.creator-sdk@4.0.50` and URP `17.3.0`).
   - Run **Tools → Creator Starter → Build Starter Scene** to generate `Assets/Scenes/CreatorStarter.unity`.
   - Add your own beveled Blender FBX models under `Assets/Starter/Models/` and customize `Assets/WebRoot/script.js` skins under `Skins_Root`.
4. **Verify before publishing**:
   - Run **Tools → Altspace Fleet → Verify World** (`AltspaceWorldDoctor.VerifyAndReport`).
   - Keep `Assets/WebRoot/` completely flat (no subfolders, `<html lang="en" world-asset hide-space-info>`).
   - Run `AltspacePrivatePublish.BuildAndUpload` against your own private Creator SDK world ID before opening your plot to visitors.

## License
MIT — free to fork, remix, and build upon.
