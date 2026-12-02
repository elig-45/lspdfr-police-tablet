# Police Garage photo sources

The garage uses screenshots from the installed pack's own gallery only when the image was matched to both a spawn ID and its pack. The native plugin downloads missing verified sources in the background over HTTPS and caches them under `%LOCALAPPDATA%\LSPDFRMobileCommand\data\garage-photos`; the repository stores source URLs and credits, not redistributable copies. If a source is unavailable, the vehicle remains searchable and its card shows the missing-photo placeholder.

## Verified mappings

| Pack | Spawn ID | Source | Credit |
| --- | --- | --- | --- |
| Brute Centurion | `centurion` | [GTA5-Mods](https://www.gta5-mods.com/vehicles/lore-bearcat) | Jacobmaate |
| Brute Centurion | `riot3` | [GTA5-Mods](https://www.gta5-mods.com/vehicles/lore-bearcat) | Jacobmaate |
| Brute Centurion | `centurionlspd` | [GTA5-Mods](https://www.gta5-mods.com/vehicles/lore-bearcat) | Jacobmaate |
| Brute Centurion | `centurionlssd` | [GTA5-Mods](https://www.gta5-mods.com/vehicles/lore-bearcat) | Jacobmaate |
| LSPD Pack 3.1 | `polsadlerk9` | [GTA5-Mods](https://www.gta5-mods.com/vehicles/lspd-lssd-pack) | 11john11 et contributeurs |
| LSPD Pack 3.1 | `poleveron` | [GTA5-Mods](https://www.gta5-mods.com/vehicles/lspd-lssd-pack) | 11john11 et contributeurs |
| LSPD Pack 3.1 | `lspdb` | [GTA5-Mods](https://www.gta5-mods.com/vehicles/lspd-lssd-pack) | 11john11 et contributeurs |
| LSSD Pack 2.0b | `sheriffcq4` | [GTA5-Mods](https://www.gta5-mods.com/vehicles/los-santos-county-sheriff-department-pack) | 11john11 et contributeurs |
| LSSD Pack 2.0b | `sheriffinsurgent` | [GTA5-Mods](https://www.gta5-mods.com/vehicles/los-santos-county-sheriff-department-pack) | 11john11 et contributeurs |
| San Andreas Policing Overhaul | `afpolice` | [LCPDFR](https://www.lcpdfr.com/downloads/gta5mods/vehiclemodels/51142-san-andreas-policing-overhaul-vehicle-pack-lspd-lssd-more/) | 11john11, Pieske |
| State Park Ranger Pack | `prangerbu` | [GTA5-Mods](https://www.gta5-mods.com/vehicles/san-andreas-state-park-rangers-pack-add-on-replace-sounds-cargens) | Bravo-1-Charlie |
| State Park Ranger Pack | `prangerplane` | [GTA5-Mods](https://www.gta5-mods.com/vehicles/san-andreas-state-park-rangers-pack-add-on-replace-sounds-cargens) | Bravo-1-Charlie |
| State Park Ranger Pack | `parkbf400` | [GTA5-Mods](https://www.gta5-mods.com/vehicles/san-andreas-state-park-rangers-pack-add-on-replace-sounds-cargens) | Bravo-1-Charlie |
| State Park Ranger Pack | `saspsteed` | [GTA5-Mods](https://www.gta5-mods.com/vehicles/san-andreas-state-park-rangers-pack-add-on-replace-sounds-cargens) | Bravo-1-Charlie |
| State Park Ranger Pack | `prangerverus` | [GTA5-Mods](https://www.gta5-mods.com/vehicles/san-andreas-state-park-rangers-pack-add-on-replace-sounds-cargens) | Bravo-1-Charlie |
| State Park Ranger Pack | `proutlaw` | [GTA5-Mods](https://www.gta5-mods.com/vehicles/san-andreas-state-park-rangers-pack-add-on-replace-sounds-cargens) | Bravo-1-Charlie |

The Centurion source gallery image previously associated with `centurionfib` visibly carries an LSPD livery. That mapping was removed; it must remain without a photo until an exact FIB image is found or captured.

## Local scan snapshot

The installed fleet scan on 2 December 2026 returned 819 entries across all indexed vehicle data. Of those, 236 are assigned to a police or emergency-service agency: 16 have an exact verified photo and 220 remain without one. The broader count of 803 also includes base-game and other non-agency vehicle records, so it is not a manual police-photo capture list.

The installation-specific snapshot is in [`garage-photo-capture-queue.csv`](garage-photo-capture-queue.csv). The live list is available in **Garage → Visuels à vérifier → Photos de véhicules → Manquants**; each row includes the agency, spawn ID and pack when known. Refresh it after installing a pack. Use an in-game capture for rows with no correctly matched source image; do not reuse a visually similar vehicle or livery.
