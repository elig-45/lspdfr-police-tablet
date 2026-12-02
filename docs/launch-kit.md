# Launch kit

## Positioning

**Product:** LSPDFR Police Tablet  
**Tagline:** Your second screen. Your patrol.  
**GitHub description:** A browser-based second-screen patrol tablet for GTA V Legacy / LSPDFR — dispatch, live GPS, callouts, traffic stops and garage.  
**Topics:** `lspdfr`, `gta-v`, `gta5`, `gta5-mod`, `rage-plugin-hook`, `police-tablet`, `dispatch`, `live-map`, `second-screen`, `modding`, `javascript`, `csharp`.

Use the original project banner at `docs/branding/banner.svg`. For GitHub's social preview, use a 1280 × 640 PNG based on the banner and a real dispatch capture; do not imply affiliation with LSPDFR or Rockstar.

## Before going public

- Review `.gitignore`, current files and Git history for secrets, local config, bridge credentials, machine-specific paths, game assets, third-party binaries and personal data. Rotate any credentials accidentally committed. Do not assume deleting from HEAD removes history.
- Decide the project's license explicitly and document third-party asset licenses separately. Do not claim open source before selecting and adding a license.
- Provide a reproducible installation on a second Windows machine with a clean supported GTA V Legacy setup. Verify the default game path discovery and bridge loading. Include DLLs only if redistribution is permitted; never bundle the game or third-party plugins without permission.
- Provide an English UI or clearly mark the current interface language as French. Keep EN/FR documentation synchronized.
- Capture the real screens in `docs/screenshots/README.md` and record a short on-device demo.
- Validate controls, connection loss, off-duty/on-duty transitions, pursuit, traffic stop, spawn and map alignment. Publish exact versions and known limitations.
- Publish the first tested pre-release (e.g. `v0.1.0-alpha.1`, if appropriate to your version scheme), with a ZIP, checksums, installation instructions and known issues. No fake download counts, version badges or compatibility claims.
- After review, make the repository public and configure description, topics, social preview and Issues. Keep the GitHub release as the canonical download if allowed by the distribution platform.

## LSPDFR.com listing draft (English)

**Title:** LSPDFR Police Tablet | Dispatch, Live GPS & Garage

**Short description:** Turn your tablet into a second-screen patrol terminal for GTA V Legacy and LSPDFR.

**Description:**

Keep the road on your main screen and your patrol tools on a second one. LSPDFR Police Tablet connects a browser on your local network to your GTA V session. Request backup, browse registered callouts, follow your live GPS, view available traffic-stop information and find your next patrol vehicle in one interface.

The project is designed around the LSPDFR gameplay you already know, not around an unrelated standalone CAD system. It can use supported LSPDFR and Ultimate Backup APIs, with Stop The Ped and CompuLite shortcuts where available. Your host PC runs the terminal and game bridge.

Features include contextual dispatch, registered callout search, browser-local patrol records, GPS waypoints, agency-based vehicle browsing and local vehicle imagery.

Development preview for GTA V Legacy. Check the release notes for exact requirements, language and limitations. Enhanced compatibility is not certified. Use a trusted local network only.

Project, installation and feedback: https://github.com/elig-45/lspdfr-police-tablet

Publish this listing only after the release and documentation are accessible. Follow LSPDFR.com's submission requirements and upload permitted files/screenshots. Do not represent the repository as a packaged download before one is available.

## Discord / Reddit / community announcement

> I’m developing a second-screen police tablet for LSPDFR. It runs in a browser on the same network as your GTA V PC and brings dispatch, live GPS, callouts, traffic-stop records and an agency-based vehicle garage together. The idea is to spend less time switching in-game menus and more time on patrol. It’s still in development for GTA V Legacy, and I’d love feedback from actual LSPDFR players. Which controls would you want on your tablet during a pursuit or a traffic stop?
>
> https://github.com/elig-45/lspdfr-police-tablet

Attach a real screenshot or brief gameplay recording. Post only where project promotion is allowed; do not mass-post identical advertisements. Answer substantive comments and incorporate useful feedback.

## Trailer / short demo (45–60 seconds)

| Time | Show | On-screen copy |
| --- | --- | --- |
| 0–5 s | Real tablet next to GTA V, connected on duty | Your second screen. Your patrol. |
| 5–15 s | Request backup on tablet, show in-game response | Dispatch from your tablet |
| 15–24 s | Active pursuit, context-specific controls | Controls that follow the situation |
| 24–33 s | Traffic stop and available record | Keep patrol information in reach |
| 33–42 s | GPS map and waypoint in GTA | Live position. GTA GPS. |
| 42–52 s | Browse garage and request a vehicle | Your agencies. Your fleet. |
| 52–60 s | Logo, development status, GitHub link | Try it when released · Share your feedback |

Only show confirmed working actions; replace any shot that cannot be reproduced. Use genuine capture and audio you have rights to use.

## Distribution order

1. GitHub public repository and tested pre-release: documentation, screenshots, issue reporting and versioned downloads.
2. LSPDFR.com plugin listing: real images, compatibility and install notes, changelog, community support.
3. Short YouTube demo and relevant LSPDFR creator outreach: offer a direct release link and concise explanation, without unsolicited mass messaging.
4. Reddit and Discord communities where self-promotion is permitted. Answer questions, prioritize genuine test feedback and keep release notes current.

## Reference patterns

- pdComp — adjacent police computer concept; verify exact feature overlap rather than claim uniqueness.
- [GitHub README guidance](https://docs.github.com/en/repositories/managing-your-repositorys-settings-and-features/customizing-your-repository/about-readmes) — explain what the project does, why it is useful and how to get started and get help.
- [LSPDFR downloads](https://www.lcpdfr.com/downloads/) — target ecosystem for discoverability, images, version notes, downloads and community feedback.
