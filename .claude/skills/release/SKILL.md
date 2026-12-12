---
name: release
description: Cut a CI Widget release x.y.z - bump the 4 version copies, close the CHANGELOG's Unreleased section, verify, then merge it; the merge publishes it. Use for "release", "new version" or "bump the version".
---

# Release CI Widget x.y.z

Merging the version bump to main publishes the release: `.github/workflows/release.yml` sees a numbered `CHANGELOG.md`
heading with no release yet, runs the Windows tests, then `tools/package.ps1 -Version X.Y.Z` (it fails unless the version matches `Program.Version` in `windows/src/App.cs` and the
newest numbered `CHANGELOG.md` heading) and creates the GitHub release with the zip, `SHA256SUMS.txt` and the CHANGELOG
section as its notes. Installed widgets pick it up through their hourly release check (within about 1 hour).

1. Pick the version: a new feature bumps the minor (1.4.0 -> 1.5.0), only fixes bump the patch (1.4.0 -> 1.4.1).
2. Set it in all 4 copies (TC-272 in `windows/tests/scripts-test.ps1` fails when one differs):
   - `windows/src/App.cs`: `public const string Version = "x.y.z";`
   - `linux/gnome-extension/ciwidget@solarity-ai/model.js`: `export const VERSION = 'x.y.z';`
   - `macos/Sources/Core.swift`: `let appVersion = "x.y.z"`
   - `windows/app.manifest`: `<assemblyIdentity version="x.y.z.0" .../>`
3. In `CHANGELOG.md`, rename `## Unreleased` to `## x.y.z (YYYY-MM-DD)` and add a new empty `## Unreleased` above it.
4. Run `sh tools/verify.sh windows` (several minutes: give it a 10 min timeout) and `sh tools/verify.sh privacy`.
   Optional: `powershell -NoProfile -ExecutionPolicy Bypass -File tools/package.ps1 -Version x.y.z -OutDir <scratch>`
   checks the zip without touching `dist/`.
5. Ship it as a normal change (issue, branch, `feat: release x.y.z (#<issue>)`, squash merge when CI is green).
6. Do not push a `vX.Y.Z` tag: the merge's Release run creates it (TC-294). Check that run and the release page.
7. A failed run publishes nothing: fix it and merge the fix (main still has no release for X.Y.Z, so it publishes then),
   or re-run the failed run.
