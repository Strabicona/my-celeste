# The PC version

The web version's twin for Windows: same cloud save, same mod packs, one map pack per start.

- `Launcher/` the start window (.NET Framework 4.8, nothing to install). `Core.cs` = cloud, saves, packs, Everest; `Program.cs` = window.
- `Mod/` the in-game part, an Everest mod: idle pause + save, clocks held while away, F9 Rafa controls, cloud warnings, "play here" (F10), and `Tuning.cs` (fewer full clean-ups, priority).
- `settings.json` mods the web had to alter and the PC uses as made (`originals`; keep the version equal to the pack's), the Everest version (keep it equal to the web's, `EVEREST_RUNNING` in `tools/upload_packs.py`) and the list of map packs. Another pack = another line here + a pack in `upload_packs.py` and `functions/_middleware.ts`.
- `Test/` checks `Core.cs` against a local `wrangler pages dev`; never run it against the real site.

`.github/workflows/pc.yml` builds and publishes to the `pc` release on every change here; the launcher updates itself from it. The game files are never in this repo.
`Celeste Launcher.exe --test` plays on a throwaway save (`pctest~`).
