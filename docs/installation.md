# Installation and technical guide

[Back to README](../README.md) · [Français](installation.fr.md)

## Requirements

- Windows, GTA V Legacy, RAGE Plugin Hook and LSPDFR installed on the host PC.
- No Node.js runtime is needed while playing; Node.js 20.9 and npm are maintainer tools for optional local map/image generation only.
- Local game/plugin references required by `bridge/build.ps1`.
- A browser on the same trusted private network. Ultimate Backup, Stop The Ped and CompuLite provide optional integrations.

## Start the tablet

The RPH plugin starts HTTP/WebSocket on TCP 8787 when loaded. Internal game bridges use loopback-only ports 8788 and 8789. Open `http://PC-IP:8787/tablet/index.html` from a device on the same private LAN. If Windows Firewall prompts, allow RAGE Plugin Hook on private networks. No Node process or pairing code is involved.

Before building, inspect your game and plugin versions without modifying GTA files:

```powershell
.\tools\preflight.ps1 -GameRoot 'X:\Path\To\GTAV'
```

## Build and install the bridge

Replace the example path with your GTA V installation:

```powershell
.\bridge\build.ps1 -GameRoot 'X:\Path\To\GTAV'
```

The build outputs DLLs to `build\out` without modifying the game. Install the two game-facing DLLs in the following locations relative to the GTA root:

| File | Destination | Role |
| --- | --- | --- |
| `LSPDFRMobileCommandBridge.dll` | `Plugins` | RPH game state and supported commands, including off-duty state |
| `LSPDFRMobileCommandLspdfr.dll` | `Plugins\LSPDFR` | LSPDFR adapter for agency, pursuits and backup |
| `LSPDFRMobileCommandLogic.dll` | Local terminal cache via `bridge/publish-dev.ps1` | Replaceable development logic |
| `web`, `data\garage-emblems`, `data\garage-sources.json`, `tools\rage.exe` | Beside `LSPDFRMobileCommandBridge.dll` | UI, fallback visuals and vehicle catalog scan |

To assemble a ZIP without writing to the game directory:

```powershell
.\bridge\package.ps1 -GameRoot 'X:\Path\To\GTAV' -SdkArchive 'X:\Path\To\RAGEPluginHook-SDK.zip'
```

The script compiles and packages the two plugins and their resources under `build\release`. It refuses to create a package when the SDK file version differs from the installed RPH runtime. The archive does not contain GTA V, RPH or LSPDFR. The current local SDK does not match the installed 1.131 runtime, so its build output is not presented as in-game tested.

Start GTA V through RAGE Plugin Hook and make sure the RPH bridge is loaded. On the original development setup, `startup.rphs` already loads RPH plugins. Go on duty at a station; LSPDFR loads the adapter on the first duty session. Return to gameplay for dispatch to activate. Do not copy SDK or third-party game binaries from someone else's installation.

If an adapter DLL was replaced during a game session, restart/reload LSPDFR outside an intervention and go back on duty, or start a fresh session. The Force Duty button uses the RPH console shortcut from `RagePluginHook.ini`; GTA must be foregrounded, in gameplay, with the console initially closed.

Open `http://PC-IP:8787/tablet/index.html` on the second screen or `http://PC-IP:8787/` for the classic interface.

## Troubleshooting

| Symptom | Check |
| --- | --- |
| Tablet cannot connect | Both devices must be on the same private LAN; use the PC's LAN IP, not `127.0.0.1` on the tablet. Allow RAGE Plugin Hook on private networks and check TCP 8787. |
| Web UI loads but game commands are unavailable | Check that the RPH bridge is loaded and LSPDFR is on duty when required. Check the bridge and terminal logs. |
| Callout list missing after an update | The registry is restricted to the locally verified LSPDFR assembly; it needs revalidation after a version change. |
| Stop The Ped / CompuLite shortcut does not open | Keep GTA in the foreground; check the INI key. CompuLite also requires a vehicle GTA recognizes as police. A successful key transmission is not confirmation that its menu opened. |
| DLC vehicle cannot spawn | Check `dlclist.xml`; packs present on disk but not loaded can remain visible with spawning disabled. |
| GPS route missing | GTA must supply route points; not every location or third-party callout exposes a position. |

Logs and configuration:

- `%LOCALAPPDATA%\LSPDFRMobileCommand\data\logs\terminal.log`
- `%LOCALAPPDATA%\LSPDFRMobileCommand\data\logs\bridge.log`
- `%LOCALAPPDATA%\LSPDFRMobileCommand\config.json`
- Map, visual approvals, inventory and captures: `%LOCALAPPDATA%\LSPDFRMobileCommand\data`

## Integration notes

The development reference versions are recorded in the [README](../README.md#compatibility). The available RPH SDK archive was `RAGEPluginHook_1_130_1406_17682.zip` (included SDK version 1.124.1393.17586); bridge loading and coordinate reporting were checked with RPH runtime 1.131. This is not a general compatibility claim.

- Ultimate Backup 1.8.7.1 exposes Code 2/3, K9, SWAT, panic and cop detection; air support uses the LSPDFR AirUnit type because that Ultimate Backup version lacks an air support method. K9 uses Ultimate Backup rather than a native LSPDFR K9 type.
- Callouts use `Functions.StartCallout` and the registered callout list on duty. The list depends on actual registration; installed packs are not automatically guaranteed to expose their callouts.
- Patrol records are local to the tablet browser. CompuLite judicial records remain in CompuLite; there is no claimed record synchronization.
- Only positions exposed by the game and plugins are drawn. No invented markers for unavailable entities; Ultimate Backup cops are detected among spawned world peds with `isUltimateBackupCop`.
- Stop The Ped and CompuLite use configured keys as fallback; successful transmission does not prove that the menu opened.
- Native map uses six local `minimap_sea` textures (2048 × 3072, zoom 0–3). Optional community map supports zoom 0–5, source resolution up to one pixel per meter; its alignment with the player position still requires in-game validation.

## Maps, garage and local assets

Build the native map if necessary:

```powershell
npm ci
npm run map:game
```

Stage the optional community road map (Internet connection required during import):

```powershell
.\tools\install-community-map.ps1 -StageOnly
```

The script performs a sparse checkout of the pinned gtadb.org revision and copies the JPG tiles and license into local app data. Staging writes `map\community-map.json` without switching the active map. To activate the community map, stop the terminal, run the script without `-StageOnly` and restart the terminal. Native map tiles are retained in `map-tiles\game` with `map\native-map.json`.

Refresh the garage catalog only when OpenIV is not editing archives. The scan inspects `update\x64\dlcpacks` and `mods\update\x64\dlcpacks`, prioritizing the modded copy for identical archive paths. Temporary metadata is removed and the summarized inventory is stored as `data\dlc-inventory.json`. Available loadouts, agencies and DLC vehicles depend on the local setup.

The plugin automatically caches pack photos whose pack/spawn-ID mapping is verified in `data/garage-sources.json`. This first HTTPS download requires Internet access; files are then served from `%LOCALAPPDATA%\LSPDFRMobileCommand\data\garage-photos`. Offline, the model remains searchable with a placeholder, and a later catalog refresh retries the downloads. Node.js is not needed for this during gameplay. Agency emblems are extracted automatically from LSPDFR texture references; the 25 bundled emblems remain the fallback.

Photo sources and credits are listed in `docs/garage-photo-sources.md`; a local photo can be added when no exact source is available. Players are not asked to import agency logos. A vehicle without a photo remains searchable. Do not redistribute third-party images or extracted game assets without the necessary rights.

## Develop during a game session

Once the current adapter is loaded, publish a development logic module:

```powershell
.\bridge\publish-dev.ps1
```

The bridge validates the module on the game fiber and keeps the previous revision if validation fails. Inspect `game.developmentRevision` on `/api/status` and `bridge.log`. Revert with `-UseEmbedded`. Transport, startup and duty-cycle changes still require adapter reload. The bridge limits hot module loads to 24 per session because .NET Framework retains assemblies until the LSPDFR domain unloads. HTML/CSS/JS changes require browser refresh. C# host changes require a rebuild and plugin reload.

## Network and data

The RPH plugin hosts the UI, HTTP API, WebSocket, catalog scan and photo import on TCP 8787. It relays validated commands to C# game fibers through loopback-only ports 8788 and 8789. HTTP and network work stays off the GTA fiber; only validated game commands run there. Public requests remain limited to the private LAN and same origin, with no pairing code.

Do not forward ports or expose the web interface to the public Internet. Maps, asset approvals and logs stay on the host; browser-local records remain in the browser. Review logs before sharing.

## Credits and assets

- [RAGE CLI](https://github.com/VIRUXE/rage-cli), Unlicense; bundled license at `tools/third-party/RAGE-CLI-LICENSE`. The executable is checked against the project's published SHA-256.
- [Leaflet](https://leafletjs.com/) for the interactive map.
- [Material Design Icons](https://pictogrammers.com/library/mdi/) for interface icons, served locally.
- [gtadb.org](https://github.com/rolux/gtadb.org) and its contributors for the optional road map, CC BY 4.0; imported license stored as `GTADB-LICENSE-DATA`. Keep attribution visible.
- Native map assets are read from the user's local GTA V installation; the tool does not copy or rehost gta-5-map.com tiles. Vehicle photo sources are documented in the visual registry.

The generation and build scripts do not delete, move or replace GTA V files. Installing the compiled game-facing DLLs is a separate manual step.
