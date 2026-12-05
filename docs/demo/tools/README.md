# Demo build scripts

Copies of the scripts used on 2026-12-04, kept so the material can be rebuilt. They were written to run from a temporary folder: they expect `playwright-core` (Microsoft Edge channel) and `ffmpeg-static@5.2.0` from npm, and some `require` paths point to sibling folders (`../browser`, `../video`). Adjust those paths before running.

| Script | Builds |
| --- | --- |
| `record-happy-path.js` | The two happy path MP4s from the live prototype and `narration.json` (writes next to itself; copy the results to `docs/demo/`) |
| `security-stage.html` + `build-security-preview.js` | `docs/demo/security-preview.html` (keep both files together; the script reads `stage.html` from its own folder, so rename the copy) |
| `stage-prototype-artifact.js` | Publishable copy of the prototype (main page without document tags) |
| `stage-security-artifact.js` | Publishable copy of the security page and its audio |
