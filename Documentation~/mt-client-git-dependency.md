# MT client Git dependency

The MT client consumes the package directly from:

```json
"com.uidatarender": "https://github.com/mice/HUDRenderTest.git?path=/com.uidatarender#mt-client-hud-0.1.2"
```

`mt-client-hud-0.1.2` is an integration tag for the existing 0.1.2 development package. It does not promote the unreleased version to a stable release or claim RC/performance acceptance.

The consumer previously filtered standard TMP essentials out of a local tarball. A direct Git installation exposed 20 duplicate TMP metadata identities and a package notice identity copied from TMP's font license. This integration moves 36 TMP resource/metadata files to `HUDRenderTestSample/Assets/TextMesh Pro` with their Git contents and GUIDs preserved, updates the two explicit Sample fixture paths, and gives the package notice a unique identity. Runtime C# and custom shaders are unchanged from `7e658978453deaee1939c14071b27c61ffbdee66`; all 137 runtime files in the previously validated consumer archive match the committed source.

Validation on 2026-11-22:

- `Tools/Test-PackageLayout.ps1` passed, including metadata completeness/uniqueness, Sample resource ownership, runtime assembly isolation and test-governance checks.
- The original MT project resolved the library checkout directly and compiled through Unity MCP with no errors. Its 35 HUD trial tests passed with no failures or skips, including single-draw geometry, TMP extraction, event-driven updates and lifecycle. The raw consumer XML is `Logs/WorldHudRenderTrial/event-driven/git-library-local-tests.xml` (finished 09:01:09Z UTC). The Bridge control response was blocked during the fixture's Play Mode transition; the nonempty raw Test Runner XML is authoritative.
- No GUID warnings/errors were returned by the consumer Console query after import.

The Sample Unity project and device/RC/coverage gates were not rerun for this packaging correction. Existing release blockers remain open. The user's pre-existing staged Sample manifest change is excluded from the integration commit/tag.
