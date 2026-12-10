# ATOM RPG — Universal Weapon Mod Aligner & Framework (1.2.3 + Harmony)

A universal visual tool (Unity Editor) and standalone runtime mod (with **Harmony 2** embedded) for configuring weapon attachments on **any weapon in ATOM RPG 1.2.3** — including the **base game (vanilla)**, the **Plague Island DLC**, and **any Steam Workshop mod**.

---

## Features

1. **Universal support (Vanilla + DLC + Any Mod):**
   - Automatically discovers all weapons and attachments (`WeaponModProto`) found in the base game bundles (`game_entities`, `game_res`), the DLC (`dlc_island.bundle`), and any added mod AssetBundles.
   - Merges sockets without breaking other mods (also works alongside `Phenomenon123Patch`, regardless of load order).
2. **Per-Weapon Attachment Controls (via Harmony):**
   - Disable specific attachments within a group (e.g., keep the AK-47 in the `AssaultRifle` group while allowing **only** a specific sight in the `Scope` slot).
   - Choose **Group + Exceptions** mode (uncheck to block / check attachments from other groups to allow cross-group use) or **Selected Only (strict whitelist)**, with a one-click **"Current Preview Only"** button.
3. **Per-Attachment Fine-Tuning (Offsets):**
   - Visually adjust `ΔPos / ΔRot / ×Scale` for individual attachments (e.g., lower `sight8x` slightly compared to `Collimator_1`) in the Scene View using the `OFFSET_*` gizmo or numeric fields.
4. **Male/Female Meshes + Hidden Meshes (`hidden[]`):**
   - Automatic offset for the female mesh (`GenderLink`), with an optional manual override.
   - Select child meshes of the weapon to hide when a slot is equipped (e.g., hide the iron sight or original stock).
5. **Edit Weapon Configurations Without Recompiling (JSON):**
   - Export directly to `weapon_mods_config.json` (or distribute multiple packs in `presets/*.json` or `C:\Users\<user>\AppData\LocalLow\AtomTeam\Atom\Mods\weapon_mods_presets\*.json`).
   - `0Harmony.dll` is embedded in `UniversalWeaponModFramework.dll`, so only **one mod** appears in the game's mod menu.

---

## Project Structure

- `Runtime/` — Runtime mod C# code (`UniversalWeaponModConfig.cs`, `UniversalWeaponModPatcher.cs`, `UniversalWeaponModHarmony.cs`, `ModEntryPoint.cs`).
- `Editor/` — Unity Editor window (`UniversalWeaponModAlignerWindow.cs`).
- `Libs/0Harmony.dll` — Lib.Harmony 2.2.2 (`net472`), automatically embedded in the build.
- `build.ps1` — PowerShell script for compiling `Release/UniversalWeaponModFramework.dll`.
- `Release/` — Output folder, ready to copy to `C:\Users\<user>\AppData\LocalLow\AtomTeam\Atom\Mods\UniversalWeaponModFramework\` or publish to the Workshop.

---

## Installing the Aligner in the Unity Modkit

1. Copy the `Runtime/` folder (omit `ModEntryPoint.cs` if your project already has another one, or create a clean, new Modkit project) and the `Editor/` folder to `Assets/UniversalWeaponModAligner/` in your Unity Modkit. Also copy `Libs/0Harmony.dll` to `Assets/Plugins/`.
   - *Tip:* `ModEntryPoint` is inside the `UniversalWeaponModFramework` namespace, so it won't conflict with other scripts during compilation. However, to keep the `Phenomenon123Patch` project separate, it's best to use a dedicated Unity Modkit project for the Aligner. Alternatively, copy only `UniversalWeaponModConfig.cs`, `UniversalWeaponModPatcher.cs`, and `Editor/UniversalWeaponModAlignerWindow.cs` into the project; these files don't require `0Harmony.dll` in the Unity Editor.
2. In the Unity Editor, open **`Game -> Universal Weapon Mod Aligner`**.
3. Select the `AtomRPG_x64_Data` folder, add mod bundles if desired (or click **Auto Workshop**), then click **Load Bundles & Open 3D Preview**.
4. Configure the slots, individual filters, and offsets, then click **Export JSON** and choose `C:\Users\<user>\AppData\LocalLow\AtomTeam\Atom\Mods\UniversalWeaponModFramework\weapon_mods_config.json` (this path is pre-filled by default).

---

## Building the Standalone Mod

Run in PowerShell:
```powershell
.\build.ps1
```
The compiled file will be created at `Release\UniversalWeaponModFramework.dll`, alongside `Release\weapon_mods_config.json`.

## License

Copyright (C) 2026 Alexhcx.

This project is licensed under the GNU General Public License, version 3 or any later version. See [LICENSE](LICENSE) for the full text.
