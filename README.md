# EnvyPlay v2 — ENVY (3nv7Gaming) 1-Click Game, Server & Failsafe Launcher

Standalone Windows desktop launcher (`EnvyPlayv2.exe`) built to launch your game runner (Vodka, Vodka-RDNA, VIctory, LarpCity, AmericasLauncher builds) **and** auto-connect straight into **ENVY (`proxy.3nv7.tech:30120`)** in one click — with a built-in **Launch Readiness Checklist**, **Updates & Failsafe Vault**, and **Emergency Direct-Join** even if everything upstream goes offline.

## Folder Contents
- `EnvyPlayv2.exe` — Standalone single-file executable (4K & all-DPI responsive, zero loose DLLs).
- `sixm-launcher\` — Bundled **FasterMP Windows Launcher** (`sixm-launcher.exe` + `launcher.bat`). Automatically synced by EnvyPlay v2 (`--install-only --runner`) whenever you click **Play & Fly Into ENVY** or **Sync FasterMP**, and keeps `%LOCALAPPDATA%\SixMLauncher\settings.json` in two-way sync.
- `scripts\get-runtimes.ps1` — Official signed Graphics Runtime installer (`D3D12`, `DLSS`, `Streamline`, `MFG`, `FSR`, `XeSS`, `SDL3`) triggered by 1-click from the Checklist tab.
- `mirror\manifest.json` — Ready-to-host Build 198 mirror manifest (upload to `https://cdn.3nv7.tech/envy/manifest.json` on Cloudflare R2/Pages for full independence).
- `mods\` — Local Offline Failsafe Vault (auto-populated on Mod Sync or via **Backup Working Mods** so players can restore verified `sixm.dll` & `sixm_host.dll` even with zero upstream mirrors).
- `src\` — Full C# / .NET 10 + WebView2 source code.

## Quick Setup for Players
1. Double-click **`EnvyPlayv2.exe`**.
2. Open the **Checklist** tab (✓) — pick your **Runner `.exe`** (e.g. `vodka.exe` / `victory.exe` from AmericasLauncher) and your **Game `.exe`**.
3. Click any **Fix** buttons (e.g., **Install Runtimes** or **Mod Sync**) until your checklist is green.
4. Click **`PLAY & FLY INTO ENVY`** — automatically passes `run "{gameExe}" --execute`, sets `LARP_NO_MODS=0` + DLSS/FSR/Streamline/XeSS/MFG paths, writes `launch-join.txt` with `SIXM_LAUNCH_JOIN=1`, and flies you straight into Leonida!

## Owner Failsafe Backup Guide
To keep your community playable forever even if GitHub, FasterMP, or upstream launchers disappear, keep your own backup (and optionally host on `cdn.3nv7.tech`):
1. `mirror\manifest.json` + Build 198 `sixm.dll` & `sixm_host.dll`
2. Your server files (`sixm-server.exe`, `sixm-server.key`, `sixm-server.cert`, `server.toml`, `resources/`)
3. Your compiled runner (`vodka.exe` + runtimes) & `EnvyPlayv2.exe`

