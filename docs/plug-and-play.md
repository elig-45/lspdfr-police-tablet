# Plug & Play runtime (release candidate)

## Player installation (once the ZIP is built and validated)

1. Extract the complete release ZIP into the GTA V **Legacy** root directory. It contains `Plugins/LSPDFRMobileCommandBridge.dll`, `Plugins/LSPDFR/LSPDFRMobileCommandLspdfr.dll` and `Plugins/PoliceTablet/`.
2. Start GTA V normally through RAGE Plugin Hook. If RPH is configured to load its plugins at launch, the RPH bridge starts the hidden server automatically. The LSPDFR adapter also starts it when LSPDFR loads the adapter at the first duty session, if the RPH bridge has not already started it. RPH's normal selected-plugin policy still applies; this ZIP does not modify `startup.rphs` or RPH settings.
3. Run `PoliceTablet` in the RPH console, close the console and scan the on-screen pairing QR code from a device on the same trusted private network. Run the command again to hide it. The code expires after two minutes. If the RPH host has not been loaded or the overlay is unavailable, the host PC can open `http://127.0.0.1:8787/pairing` (use the actual UI port recorded in the log if 8787 is occupied). This fallback displays the QR and all detected private IPv4 addresses.
4. Open the saved tablet address in subsequent sessions. The browser retains its device cookie and existing local data on the same origin; a new IP address can require pairing again. A port change creates a different browser origin for locally stored records and preferences.

No PowerShell commands, npm install, Node installation, build, external application window or manual JSON configuration are required on the player's PC. Node and production dependencies are bundled in the ZIP and run without a console window. Windows Firewall or an isolated Wi-Fi network may still require an explicit one-time user action; never disable the firewall, use public-network rules or forward these ports to the Internet. The local HTTP pairing protects against unauthenticated LAN access but does not encrypt traffic. The host PC is trusted. The RPH bridge must actually be loaded before the in-game command can be used.

The native map and initial DLC inventory are prepared asynchronously when missing. A fresh large mod installation may take time to index. Existing map, inventory, visual caches and decisions are retained. The existing advanced asset generation scripts remain available to maintainers; full model preview rendering is not run automatically during startup because it may take a long time. OpenIV safety checks remain fail-closed and use a compiled copy of the existing probe in release mode. If OpenIV is editing an archive, the cache is used and the scan can be retried after editing stops.

Logs and persistent configuration remain at `%LOCALAPPDATA%\LSPDFRMobileCommand` (including `data\logs\bridge.log` and `terminal.log`). The existing local browser UI, URLs, game command contracts, WebSocket messages, and on-disk application data layout remain unchanged apart from the new pairing entry routes and device store. Development mode retains its original manual `start.ps1` / npm and live-reload workflow.

## Maintainer build (Windows only)

Use a trusted official Windows x64 Node.js ZIP (verify it against Node's published signed checksums), extract it, and supply its directory along with the local GTA and RPH SDK paths. This command is **only for developers packaging releases**:

```powershell
.\tools\package-release.ps1 -GameRoot 'X:\Games\GTAV' -SdkArchive 'X:\SDK\RAGEPluginHook.zip' -NodeDistribution 'X:\SDK\node-win-x64'
```

The script compiles both existing bridges and the native OpenIV safety probe, stages tracked application files, installs production dependencies using the existing lockfile, smoke-tests the runtime and produces a ZIP plus its SHA-256. It does not write into the local game installation. Review the redistribution rights of all third-party dependencies and RAGE CLI before publishing a binary release. Game-derived local files and user caches must never be shipped.

## Validation gate (do not merge or publish until passed)

Run `node --test tests/managed-runtime.test.js` and `node --test tests/managed-server.test.js` after `npm ci`. Verify no files under `web/` changed. Then compile and build on the actual Windows installation. The local automated tests cover port conflicts, pairing, token expiry and persistence, QR structure, and (with npm dependencies present) HTTP/WebSocket/bridge integration; they do not certify the game runtime.

Manual acceptance: clean Windows user/profile with RPH + LSPDFR but no installed Node; extract ZIP; launch; scan QR; reconnect; go on/off duty; callouts, dispatch (Code 2/3, K9, SWAT, air and panic), Fix & Clean, traffic stop, records, native/community map, stations/GPS, garage, add-on vehicles, livery/extras, visual review/import; optional Stop The Ped/CompuLite; verify all existing screens and interactions visually and compare performance. Check existing caches and preferences, occupied ports, no firewall privilege escalation, OpenIV edit-mode refusal, server crash recovery, reload and GTA shutdown with no orphaned runtime or extraction processes. Test RPH selected-plugin mode and multiple LAN interfaces. Test the overlay using actual RPH SDK/runtime: the QR matrix itself is validated independently, but in-game rendering and the SDK command registration must be verified.

Do not treat this patch as a published binary or a completed in-game non-regression certification.
