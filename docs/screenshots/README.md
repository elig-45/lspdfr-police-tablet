# Screenshot gallery — capture checklist

Use real screenshots of the current application, ideally in English once the interface is localized. Do not use concept art as proof of implemented features. Capture at 1920 × 1080 (or 1600 × 900), landscape, without browser chrome or personal information. Save as WebP or PNG; use the names below or update the links accordingly.

| Filename | What to capture |
| --- | --- |
| `dispatch.webp` | On-duty dispatch with active agency, game position and primary controls. |
| `pursuit.webp` | Active pursuit with context-aware backup controls. |
| `traffic-stop.webp` | Live controlled-person record, relevant actions and access to records. |
| `map.webp` | Actual player position, stations, and GTA GPS route if available. |
| `garage.webp` | Agency sidebar, vehicle gallery and visible model IDs. |
| `callouts.webp` | Registered callout list and pack filters. |

On the host PC, open the real tablet view at `http://127.0.0.1:8787/tablet/index.html`, maximize the browser and enter full screen (F11 on Edge/Chrome). Use Windows screenshot capture (Win+Shift+S), crop to the full interface, and save the image. Connect the bridge and reproduce the applicable game state for each screen. If a feature is unavailable in the test session, omit its screenshot rather than simulate a live state.

After the files exist, replace the `SCREENSHOT_GALLERY` comment in each root README with the relevant real images. Suggested English Markdown:

```markdown
## See it in action

![On-duty dispatch](docs/screenshots/dispatch.webp)
*The main patrol screen keeps dispatch controls close at hand.*

| Live GPS | Vehicle garage |
| --- | --- |
| ![GPS map](docs/screenshots/map.webp) | ![Vehicle garage](docs/screenshots/garage.webp) |
| **Traffic stop** | **Callouts** |
| ![Traffic stop](docs/screenshots/traffic-stop.webp) | ![Callouts](docs/screenshots/callouts.webp) |
```

For the French README, translate the heading, alt text and caption. Use only files that exist. Keep the primary dispatch screenshot high in the README and save the rest of the gallery below the feature table if the page becomes too long. Review all captures for sensitive paths, IPs, secrets, and asset permissions before publication.
