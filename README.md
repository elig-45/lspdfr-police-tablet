<div align="center">
  <img src="docs/branding/banner.svg" alt="LSPDFR Police Tablet — Your second screen. Your patrol." width="100%" />

  <h1>LSPDFR Police Tablet</h1>
  <p><strong>Turn a tablet into your dedicated LSPDFR patrol terminal.</strong></p>
  <p>Request backup, follow your live GPS, browse callouts, check patrol records and select your next vehicle — from a browser connected to your game.</p>
  <p>
    <img alt="Development preview" src="https://img.shields.io/badge/status-development%20preview-3778B6?style=flat-square" />
    <img alt="GTA V Legacy" src="https://img.shields.io/badge/GTA%20V-Legacy-202B3C?style=flat-square" />
    <img alt="LSPDFR" src="https://img.shields.io/badge/LSPDFR-0.4.9-202B3C?style=flat-square" />
    <a href="README.fr.md"><img alt="Lire en français" src="https://img.shields.io/badge/FR-Fran%C3%A7ais-3778B6?style=flat-square" /></a>
  </p>
  <p><a href="#quick-start">Quick start</a> · <a href="README.fr.md">Français</a> · <a href="#features">Features</a> · <a href="#compatibility">Compatibility</a> · <a href="https://github.com/elig-45/lspdfr-police-tablet/issues">Feedback</a></p>
</div>

> **Development preview.** The current repository contains the source and build tools; no packaged public release has been published yet. Documentation describes implemented functionality, not a guarantee of compatibility with every mod setup. The current interface is in French; this README is in English.

## Why a police tablet?

Keep your game on your main screen and move patrol controls to a second one. Designed around actual LSPDFR gameplay, Police Tablet brings dispatch, callouts, a live map, traffic-stop information and your garage together in a browser-based interface. Use a tablet or another device on the same trusted local network as your GTA V PC.

- **Less menu switching:** keep frequently used patrol actions close at hand.
- **A live connection to the game:** a RAGE Plugin Hook bridge provides game state and processes supported commands.
- **Built around your setup:** detected agencies, callout packs, station files and installed vehicles shape the experience.

<!-- SCREENSHOT_GALLERY: Add real, current gameplay screenshots once captured. See docs/screenshots/README.md. Do not publish broken image paths. -->

## Features

| Module | What you can do |
| --- | --- |
| **Dispatch** | Request Code 2/3 backup, tactical support, air support and emergency assistance. Responses adapt to pursuit state where supported; K9 is offered during an eligible traffic stop. |
| **Callouts** | Search and filter registered callouts by pack, then request them through LSPDFR. |
| **Traffic stops & records** | View available information about the person being stopped, search recorded people and vehicles by name or plate, and revisit browser-local patrol records. |
| **Live GPS map** | Follow your position, display police stations, set a waypoint and view GTA's GPS route when available. Choose native map tiles or locally imported community road tiles. |
| **Garage** | Browse vehicles by agency and DLC pack, search model IDs, inspect images and request spawning of available vehicles. Unloaded DLC models are flagged. |
| **Patrol status** | Display the active agency, use the Force Duty command and adapt controls to supported game states. |
| **Plugin shortcuts** | Access Stop The Ped and CompuLite through their configured keys when a suitable public menu API is not available. |
| **Local visual library** | Review, approve or import agency emblems and vehicle photos; assets and decisions stay on the host PC. |

Some commands depend on installed plugin versions and in-game conditions. See [integration notes](docs/installation.md#integration-notes) for important limits.

## Quick start

### 1. Prepare the host PC

You need Windows, GTA V **Legacy** for PC, a compatible RAGE Plugin Hook / LSPDFR installation, Node.js **20.9 or newer**, and the complete project folder. Use a checkout or source archive until a packaged release is available.

From the project directory, open PowerShell:

```powershell
Set-ExecutionPolicy -Scope Process Bypass
.\start.ps1
```

The script installs npm dependencies and prints the host's local addresses. If needed, set `gamePath` in `%LOCALAPPDATA%\LSPDFRMobileCommand\config.json` to your own GTA V folder, then restart the terminal.

### 2. Build and install the game bridge

Use the bridge build instructions in the [installation guide](docs/installation.md#build-and-install-the-bridge) to compile the DLLs against your local game/plugin references and place them in the appropriate RAGE Plugin Hook and LSPDFR folders. A development checkout is not a ready-to-play binary release.

### 3. Connect your second screen

Start GTA V through RAGE Plugin Hook and go on duty in LSPDFR. Open the following address on a tablet or another device connected to the same trusted network (replace `PC-IP` with the address printed by the server):

```text
http://PC-IP:8787/tablet/index.html
```

The classic interface is available at `http://PC-IP:8787/`. Game commands become available when the bridge supplies data. If Windows prompts you, allow Node.js on **private networks only**.

[Full installation and troubleshooting guide →](docs/installation.md)

## Compatibility

The existing development installation has the following versions. This is a reference setup, not an exhaustive compatibility certification.

| Component | Development reference |
| --- | --- |
| GTA V | Legacy 1.0.3889.0 |
| RAGE Plugin Hook | 1.131.1424.17745 |
| LSPDFR | 0.4.9 |
| Ultimate Backup | 1.8.7.1 (optional integration) |
| Stop The Ped | 4.9.5.4 (optional shortcut) |
| CompuLite | 1.5.2.8 (optional shortcut) |

GTA V Enhanced, other plugin versions and browser/device combinations are not certified. Use a trusted local network; do not expose the terminal's ports to the Internet.

## Help shape the project

If you encounter a problem, [open an issue](https://github.com/elig-45/lspdfr-police-tablet/issues/new) with your game version, RPH/LSPDFR versions, the affected module, steps to reproduce and relevant logs (remove private information). Feature suggestions and feedback from real patrol sessions are welcome.

If the project is useful to you, consider starring the repository and sharing it with other LSPDFR players once it is public.

## Credits

Independent community project for GTA V Legacy and LSPDFR. Not affiliated with Rockstar Games, RAGE Plugin Hook, LSPDFR or the authors of third-party plugins. Map and visual sources, attribution and development details are documented in the [technical guide](docs/installation.md#credits-and-assets).
