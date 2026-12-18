# AGENTS.md

Guidance for agent work in this repository — a fork of `mcp-servers-for-revit` that extends the upstream Revit MCP plugin with an **off-axis line inaccuracy detection and remediation toolkit**.

---

## Repository Overview

This repo is a fork of [mcp-servers-for-revit](https://github.com/mcp-servers-for-revit/mcp-servers-for-revit). It retains the upstream MCP server + Revit plugin + command-set architecture and adds an off-axis remediation toolkit plus installer distribution.

| Directory | Purpose |
|---|---|
| `server/` | TypeScript MCP server (exposes tools to AI clients, bridges to the Revit plugin over WebSocket). |
| `plugin/` | C# Revit add-in (`revit_mcp_plugin`). Listens, dispatches commands, hosts the Settings UI. |
| `commandset/` | C# `RevitMCPCommandSet` — core command set (compiles to `RevitMCPCommandSet.dll`). |
| `offaxis-commandset/` | C# `OffAxisCommandSet` — the off-axis detection/fix command set (compiles to `OffAxisCommandSet.dll`), plus standalone ZIP distribution. |
| `dwg-commandset/` | C# `DwgCommandSet` — DWG import toolset (grid/model lines/walls/poche walls from placed DWG layers; compiles to `DwgCommandSet.dll`). Includes a pure-geometry core (`Geometry/`) used by unit tests. |
| `sketch-commandset/` | C# `SketchCommandSet` — sketch-based element alignment toolkit (compiles to `SketchCommandSet.dll`). Includes a Revit-free geometry core (`Geometry/SketchAlignCore.cs`) used by unit tests. |
| `installer/` | Inno Setup packaging (`build-installer.ps1` generates `.iss`, compiles `mcp-servers-for-revit-setup.exe`). |
| `scripts/` | Release script (`release.ps1`) + DWG wall scorecard scorer (`score-walls.ps1`). |
| `tests/` | `dwg-geometry/` TUnit suite (36 tests) covering `dwg-commandset/Geometry`, and `sketch-geometry/` (17 tests) covering `sketch-commandset/Geometry`; run via the test exe directly (`dotnet test` crashes with this TUnit/MTP combo). |

The off-axis detector/fixer logic is **promoted into compiled C# commands** (see §Off-Axis Toolkit). The original Roslyn `.csx` prototype scripts are **frozen** in a separate archive repo (see §Frozen Script Archive) — do not treat them as live source.

---

## Off-Axis Toolkit

The core feature of this fork. Detect and align slightly off-axis lines (near 0°, 45°, 90°, 135°, 180°) across Revit model elements.

### Compiled MCP Tools

The 12 commands live in `offaxis-commandset/` and are exposed as MCP tools:

| MCP Tool Name | Type | Purpose | Key Parameters |
|---|---|---|---|
| `detect_off_axis_hybrid` | Detector | Warning-driven fast detection (uses Revit `Document.GetWarnings()`) | (none) |
| `detect_off_axis_lines` | Detector | Geometric scan for lines with angular deviation | `minAngleDeg`, `maxAngleDeg` |
| `detect_spacing_elements` | Detector | Audits every wall/beam against the lattice; reports movable vs immovable, exclusions by reason, and the datum phase per direction family | `limit`, `quantumInches` |
| `fix_off_axis_walls_and_beams` | Fixer | Snaps walls & structural framing | `elementIds`, `minAngleDeg`, `maxAngleDeg` |
| `fix_off_axis_grids` | Fixer | Rotates 3D grids about midpoint | `elementIds`, `minAngleDeg`, `maxAngleDeg` |
| `fix_off_axis_reference_planes` | Fixer | Snaps vertical reference plane normals | `elementIds`, `minAngleDeg`, `maxAngleDeg` |
| `fix_off_axis_sketches` | Fixer | Ray-ray closed sketch profile solver (Floors/Ceilings/Roofs) | `hostIds`, `lineIds`, `minAngleDeg`, `maxAngleDeg` |
| `fix_off_axis_inplace` | Fixer | In-place Component Extrusion sketch fixer | `hostIds`, `lineIds`, `minAngleDeg`, `maxAngleDeg` |
| `fix_off_axis_model_lines` | Fixer | Top-level model line & curve chain solver | `elementIds`, `minAngleDeg`, `maxAngleDeg` |
| `fix_spacing_elements` | Fixer | Iterative lattice regularizer; quantum configurable (default 1/4"), ties reported `AMBIGUOUS` | `elementIds`, `quantumInches`, `rounding`, `maxMoveInches`, `previewOnly` |
| `detect_length_elements` | Detector | Along-axis (Pass C) length audit; reports `LengthIsCleanAfter` | `elementIds`, `datum`, `datumGridName`, `quantumInches` |
| `fix_length_elements` | Fixer | Quantizes wall length by moving the non-connected end | `elementIds`, `datum`, `rounding`, `endPolicy`, `quantumInches`, `previewOnly` |

### Architecture

- **`offaxis-commandset/Commands/OffAxis/*.cs`** — command declarations.
- **`offaxis-commandset/Services/OffAxis/*.cs`** — `ExternalEventCommandBase` + `IExternalEventHandler`/`IWaitableExternalEventHandler` handlers implementing the logic.
- **`offaxis-commandset/Utils/OffAxis/`** — `OffAxisGeometryUtils.cs`, `SilentFailuresPreprocessor.cs`, plus the Pass C core: `LatticeMath.cs` (Revit-free, unit-tested), `GridDatumResolver.cs`, `WallEndAnalyzer.cs`, `LengthQuantizer.cs`, `LengthCommandParams.cs`.
- **`offaxis-commandset/command.json`** — command set declaration (name `OffAxisCommandSet`, developer Scott Mitchell Studio).
- **MCP tool definitions** in `server/src/tools/*.ts` (auto-registered via glob in `server/src/tools/register.ts`).

Commands only live in **one** assembly. Off-axis commands are **not** duplicated in `RevitMCPCommandSet`; the root `command.json` holds only core commands.

---

## Distribution

Two packages are produced:

1. **Full Plugin Installer** (`installer/output/mcp-servers-for-revit-setup.exe`) — built by `installer/build-installer.ps1`. Installs the add-in, every discovered command set, and configures AI clients (Claude Desktop, Cursor, opencode 1/2, AnythingLLM). `AppVersion` is **derived from the plugin** (`plugin/Properties/AssemblyInfo.cs` `AssemblyFileVersion`), not hardcoded.
2. **Standalone CommandSet ZIP** (`offaxis-commandset/dist/OffAxisCommandSet.zip`) — built by `offaxis-commandset/build-package.ps1`. Contains `OffAxisCommandSet`, `install.ps1`, `uninstall.ps1`, `README.md`. Merges 12 commands into an existing plugin's `commandRegistry.json`, or can be dropped in via Revit MCP Settings -> "Open CommandSet Folder" -> Refresh -> Save.

The installer exposes a **Command Sets selection step** (pre-selects all) plus an AI-client config step.

### Deployment Gotcha — Installer overwrites AI-client configs (RESOLVED as of v1.1.1)

As of **v1.1.1** this gotcha is fixed in the installer: `installer/build-installer.ps1` bundles the compiled MCP server with the exe (`{app}\Server\build\index.js` + `node_modules`), and `ConfigureClaudeDesktop` / `ConfigureCursor` / `ConfigureOpencode` write client configs that run the bundled server via `node` — never `npx`. Install-time logic also **upgrades pre-existing `npx`-based entries** in those configs to the bundled-server form. The npm package `mcp-server-for-revit@1.0.0` remains broken upstream (unfixed `ajv` dep), and this fork deliberately never depends on it. Historical context for anyone reverting:

```jsonc
// ~/.config/opencode/opencode.json — pre-v1.1.1 symptom was a forced npx entry
// of the broken npm package; if you hit that state, point back at the local build:
"mcp-server-for-revit": {
  "type": "local",
  "command": ["node", "C:\\dev\\mcp-servers-for-revit\\server\\build\\index.js"],
  "enabled": true
}
```

Verify the local server boots with a manual MCP handshake (`node server/build/index.js` from `server/`; respond to `initialize`; 35 tools register). Note: `better-sqlite3` has **no prebuilt binary for Node 26** and this machine lacks node-gyp/Python/VS, so the 3 sqlite-backed tools (`query_stored_data`, `store_project_data`, `store_room_data`) fail to register - the other 35 tools and the connection work fine.

As of **v1.1.4** the installer additionally **bundles a portable Node runtime** (`{app}\node\node.exe`, staged from nodejs.org v22 win-x64 at build time, cached in `installer/.node-cache/`) and a stdio launcher **shim** (`{app}\Server\run-mcp-server.cmd`: prefer `{app}\node\node.exe`, fall back to PATH `node`, exec `{app}\Server\build\index.js`). **All** AI-client entries - including `ConfigureAnythingLLM` (`%APPDATA%\anythingllm-desktop\storage\plugins\anythingllm_mcp_servers.json`) - are written as `cmd /c {app}\Server\run-mcp-server.cmd`, so staff machines need **no system Node install** for the standalone installer either; the entry-refresh logic now upgrades stale `npx`- AND direct-`node`-form entries to the shim form. (Suite-side AnythingLLM wiring in SMS-toolkit already used its own portable node + shim; the two never collide - the suite deploys the plugin/server directly and does not run this installer.) Invoke the installer build with `-Command` (e.g. `powershell -Command "& { .\installer\build-installer.ps1 ... }"`), **not** `-File` - with `-File`, `@(2024,2025,2026)` is split at the commas and `2025`/`2026)` bind positionally to later params (this once set `OutputDir=2025` and built only Revit 2024).

### OpenCode 2 Config (implemented)

- The installer writes OpenCode configs through `installer/opencode-config.ps1` (staged to `{app}\Installer`), not Inno string surgery. The helper edits JSONC as raw text, so comments and trailing commas survive; writes are validated and atomic.
- **Native V2 shape**: `mcp.servers.<name>` with `type: "local"`, `command: ["cmd","/c",shim]`, and `codemode: false` (Code Mode off so Revit tools stay directly callable). No `enabled` key in native entries.
- **Legacy shape** (OpenCode 1): `mcp.<name>` with `enabled: true`. OpenCode 2 still reads this deprecated shape, but it cannot express `codemode`.
- **Detection**: `DetectOpenCode` runs `opencode-config.ps1 -Action Detect` via a `dontcopy` temp extract during `InitializeWizard`. It checks the CLI (`opencode --version`), the desktop install (`%LOCALAPPDATA%\Programs\ai.opencode.desktop\OpenCode.exe` / Program Files), and the desktop bundled CLI (`%APPDATA%\ai.opencode.desktop\cli\<version>-<arch>\opencode-cli.exe`). Registry detection is not used (the desktop installer has no usable uninstall entry).
- **Selection**: known version auto-selects the shape (1.x legacy, 2.x native) and hides the native checkbox. Version unknown but OpenCode detected shows the checkbox as a prompt. No OpenCode detected skips OpenCode config entirely (the checkbox can still be forced).
- **Migration**: installing the native shape removes a legacy Revit entry; installing the legacy shape removes a native Revit entry. Both directions also clean the other config file, preserving unrelated servers/comments.
- Config dir honors `OPENCODE_CONFIG_DIR`, then `XDG_CONFIG_HOME\opencode`, then `%USERPROFILE%\.config\opencode`. OpenCode 2 loads both `opencode.json` and `opencode.jsonc`; `.jsonc` wins for overlapping keys. Native installs target `.jsonc` when it exists (otherwise `.json`); legacy installs target `.json`. Verified against V2 2.2.0: `OPENCODE_CONFIG_DIR` loads `opencode.jsonc` from that directory and `XDG_CONFIG_HOME` sets the config path. `OPENCODE_CONFIG` (a custom config file path) is not edited by this installer.
- Uninstall removes the Revit entry from both `.json` and `.jsonc` (both shapes) while preserving other servers/comments, even if OpenCode is no longer detected. `opencode-config.ps1 -Action Remove -ShimPath <path>` only removes an entry whose command matches that exact shim; a suite-owned entry is left untouched.
- Tests: `installer/test-opencode-config.ps1` (blocking CI job in `.github/workflows/ci.yml`) covers native/legacy add/update/migrate/remove, detection, `.jsonc` precedence, comments/trailing commas, idempotency, invalid-config rollback, and exact-shim ownership (`Verify`/`Remove`). `installer/verify-opencode-v2.ps1` is the optional real-CLI smoke (manual `opencode-v2-smoke` workflow); desktop-only machines skip it with `/mcps` instructions because `opencode-cli mcp list` only sees the desktop app's shared server while the app is running.
- `server/test/smoke.mjs` (`npm run test:smoke`) verifies the legacy stdio MCP handshake and `tools/list`; OpenCode 2's default `legacy` protocol uses this path.

---

### Tool Advertisement (implemented)

The Node server's tool list is no longer blindly static. The plugin serves its registry snapshot through the built-in **`get_registered_commands`** command (registered in `plugin/Core/SocketService.cs` alongside `reload_command_set`; pure registry read, no ExternalEvent), and the server folds the advertised tools to match (`server/src/utils/ToolAvailability.ts`):

- **Mapping**: MCP tool name → command name is same-name by default; overrides live in `TOOL_COMMAND_OVERRIDES` (`color_elements`→`color_splash`, `tag_all_rooms`→`tag_rooms`, `tag_all_walls`→`tag_walls`); sqlite tools (`query_stored_data`, `store_project_data`, `store_room_data`) are local and never filtered. **When adding a tool whose command name differs from the tool name, update `TOOL_COMMAND_OVERRIDES`.**
- **Fold mechanism**: `registerTools` captures each `server.tool()` `RegisteredTool` handle (monkey-patched during registration — tool files unchanged); availability flips `handle.enabled` directly (NOT `enable()`/`disable()` — those each emit `tools/list_changed`, flooding the client) and sends one batched `sendToolListChanged()`.
- **Sync points**: startup fire-and-forget probe in `index.ts`; per-connection TTL refresh (60s) in `ConnectionManager.withRevitConnection`; forced re-fetch after `reload_command_set`. A call against a known-missing command fails with an actionable "not enabled in the current Revit session" error (guard in `SocketClient.sendCommand`), on top of the SDK's own `Tool ... disabled` rejection.
- **Offline/compat stability**: while the plugin is unreachable the full tool list stays advertised (stdio UX must not depend on Revit being online); plugins without `get_registered_commands` are probed once ("Method ... not found"), then left on the full list forever (`pluginTooOld`). Old servers + new plugin also fine (the command is simply never called).
- **First-run prompt fix** (same change set): the "no commands enabled" check in `SocketService.Initialize` now excludes plugin built-ins — it previously counted `reload_command_set` and never fired.

## Suite direct-deploy contract

The SMS-Toolkit suite is the primary owner. It deploys the plugin/server directly from this repo's pinned release; it must **not** invoke this standalone installer.

- Same software, same `mcp-server-for-revit` client-config key. Do not introduce a distinct name.
- Ownership is by exact shim path, never by key alone:
  - suite: `{suite-app}\run-mcp-server.cmd`
  - standalone: `{app}\Server\run-mcp-server.cmd`
- Install may reclaim the key (last installer wins). Uninstall removes only an entry whose command matches that installer's own shim. `RemoveFromClaudeDesktop`, `RemoveFromCursor`, `RemoveFromAnythingLLM`, and `opencode-config.ps1 -Action Remove -ShimPath` enforce this.
- Fresh installs seed `commandRegistry.json` disabled. The plugin's own default registry creation is disabled too; existing registries are preserved on reinstall.
- Supported Revit years: 2020-2026. 2020-2023 are core-only; 2024-2026 include Dwg/OffAxis.
- Release artifacts consumed by the suite: per-year plugin zips, bundled server zip, portable Node runtime, launcher shim, `opencode-config.ps1`, `core-manifest.json`, and `commandRegistry.seed.json`.
- Standalone installer remains the testing/piecemeal-update vehicle. Suite-side client config auto-detection covers Claude Desktop, Cursor, OpenCode 1/2, and AnythingLLM; standalone remains the manual override.

---

## Off-Axis Toolkit Knowledge (durable)

The following learnings were hard-won during development and remain authoritative for the compiled commands.

### Safety Mechanisms & Thresholds

- **`Application.FailuresProcessing` Delegate Pipeline**: All fixers hook `document.Application.FailuresProcessing` using a lambda delegate (`try ... finally { app.FailuresProcessing -= handler; }`). It deletes warnings (`fa.DeleteWarning(msg)`) to suppress GUI popups and triggers silent rollback (`args.SetProcessingResult(ProceedWithRollBack)`) on errors, eliminating modal UI blocks.
- **Large-Fix Flags**: `FLAG_MOVEMENT_IN = 0.5` in; `FLAG_DEVIATION_DEG = 0.1` deg; predicted swing `= 2·L·sin(Δθ/2)`. Any element exceeding either threshold → `LargeFix = true`.
- **Pre-check filters**: pinned elements; hosted inserts; dimension-locked elements; profiles containing non-Line curves; gaps in profiles > 0.01 ft.

### Key Pitfalls & Critical Learnings

- **`OfClass(typeof(ModelCurve))` returns EMPTY** for standalone/top-level model curves. Collect with `OfClass(typeof(CurveElement))` and filter `e is ModelCurve`. Sketch-hosted category names contain `"Sketch"` and must be denied.
- **`OfClass(typeof(Extrusion))` / `OfClass(typeof(GenericForm))` return EMPTY** for in-place form elements. Enumerate warning-driven from `Document.GetWarnings()`: failing set is `[FamilyInstance host, form, ModelLine(<Sketch>)]`.
- **Form type detection** by `e.GetType().Name`: `"Extrusion"` is fixable; `"Blend"/"Sweep"/"Revolve"/"GenericForm"/"SweptBlend"` are advisory-only; categories `Mass`/`Toposolid` excluded.
- **In-place strategies**: (1) length-preserving midpoint rotation vs an **18-direction** world-axis candidate set (3 axes ± and 6 diagonals ±) — all 18 must be present else a true 135° diagonal reports ~45° and never snaps; (2) fallback corner-vertex ray-ray closure.
- **Sketch plane frame** built from member `ModelLine.SketchPlane.GetPlane()`; Plane uses `XVec`/`YVec` (via reflection), not `BasisX`/`BasisY`.
- **Sketch access differences**: Floors/Ceilings → `((Floor)el).SketchId` → `Sketch.Profile` (`CurveArrArray`). FootPrint Roofs → no `.SketchId`; use `roof.GetProfiles()` (`ModelCurveArrArray`).
- **Stale warnings**: `Document.GetWarnings()` can retain stale entries; always verify fixes by measuring geometry, not warning-list presence.
- **`IsJoined`/`IsJoinedWith` do not exist** in this build — use `JoinGeometryUtils.GetJoinedElements(doc, el)`.

### Pass B — 1/4" Lattice Spacing Regularizer

- **Lattice math**: for a segment parallel (±0.1°) to a grid, phase `φ = LatticeMath.PhaseOf(gridP, G)` (`G = quantumInches`, default 0.25 in) — the phase comes from the **grid's own coordinate**, so grid lines are lattice points; nearest lattice line `s_n = φ + G·round((p−φ)/G)`; deviation `= (p − s_n)·12` in. `DeltaIn = 0` ⇔ on-lattice. Both tools take `G` from the request (`quantumInches`, default 1/4"), so a project can regularize onto 1/8", 1/2", 1", etc. without a rebuild — **pass the same quantum to both**, or the audit describes a different lattice than the fixer snaps to.
- **The self-referential phase bug (fixed)**: the detector used to compute `φ = PhaseOf(p − gridP)` and then measure `p − gridP` against that lattice. The element's own offset *is* the phase, so the residual was **identically zero** — `detect_spacing_elements` could never report anything, which is why it returned `TotalOffLatticeFound: 0` on a model with 253 off-lattice walls. Anchor on the datum (`PhaseOf(gridP)`), never on the offset being measured. Regression test: `GridAnchoredResidual_IsMeasuredFromTheDatum_NotFromTheElementItself`.
- **Half-quantum ties**: a residual of exactly `G/2` is equidistant from two lattice lines, and the choice changes the spacing to every neighbour. `fix_spacing_elements` reports it as `AMBIGUOUS` and does not move the element unless `rounding` is `lower`/`upper`. This is the 3/8" finish-offset case on a 1/4" lattice (3/8 = 1.5 × 1/4, but 3 × 1/8) — a coarse quantum would otherwise collapse deliberate build-ups. `PhaseDistance` and `SnapAlong` must share one midpoint rule (`AwayFromZero`); with banker's rounding they disagreed at even half-multiples, so `DeltaInBefore` described the opposite direction to the committed move.
- **Detector exclusions**: pinned; dimension-referenced (walk `Dimension.References`); API-joined (`JoinGeometryUtils.GetJoinedElements`); bbox fully embedded in another wall's XY bbox (±0.02 ft); hosted by a `FamilyInstance` whose host is in wall set; length < 0.5 ft; non-basic wall (curtain/stacked); no matching grid family. The detector audits **every** wall and beam and reports `OnLattice` / `OffLatticeMovable` / `OffLatticeImmovable` plus `ExcludedByReason`, so a zero is never mistaken for a clean model. `DatumReport.PerDirection` echoes each family's phase and `MaxPhaseSpreadIn`.
- **Fixer skip vocabulary** (mirrors Pass C): `missing`, `unsupported-category`, `pinned`, `not-basic-wall`, `in-group`, `dimension-constrained`, `non-linear`, `AMBIGUOUS`, `EXCEEDS_MAX_MOVE`, `FAIL_ROLLBACK`; summarised in `SkippedByReason`. Each log entry carries the anchoring `DatumGrid`. Order matters: the category gate runs first (a Phase or a dimension is not a curved wall), then `pinned`, then `not-basic-wall` — a curtain wall is blocked by its kind even when it also carries a dimension, and reporting `dimension-constrained` there named the wrong obstacle. `in-group` and `dimension-constrained` follow. `rounding: lower|upper` is measured along the canonical normal, so "upper" can mean −X for a wall drawn top-to-bottom; the guarantee is consistency between parallel walls, not a world axis.
- **Fixer = live recompute, never CSV deltas**: after batch moves, Revit joint cleanup silently steals part of the move. Recompute current `p → φ → s_n →` shift on the fly, snap-commit, re-read, self-correct up to 3 passes.
- **CRITICAL**: never call `SetProcessingResult(ProceedWithCommit)` when there are no errors — it triggers an infinite failure-processing loop / UI lock / MCP timeout.
- **Batching**: keep batches to **10–12 element IDs per MCP call** to stay under the 120s window in large models.

### Pass C — 1/4" Along-Axis Length Quantization (`detect_length_elements` / `fix_length_elements`)

Pass B regularizes a wall **across** its length; Pass C regularizes it **along** the length by moving only the end that is not attached to anything. Same quantum, same element domain, orthogonal axis.

- **One operation covers the feature**: `s_target = phase + G·round((s_free − phase)/G)`, then move the free end by `(s_target − s_free)` along the wall's canonical axis. `phase` is the entire design decision:
  - `datum: "grid"` (default) — phase from the grid family **perpendicular** to the wall (grid 1 anchors X-running walls, grid A anchors Y-running walls). Free end lands on the grid-anchored lattice. **The length is clean only if the retained end is already on that lattice** — hence `LengthIsCleanAfter` / `RetainedEndResidualIn` in every report.
  - `datum: "fixedEnd"` — phase from the retained end, so the resulting **length** is an exact multiple of the quantum regardless of where the retained end sits.
  - `datum: "origin"` — phase 0, multiples from the internal origin.
- **Canonical axis, not the wall's own direction**: `s` is projected on the nearest 45° representative (`LatticeMath.SnapAxisAngleDeg`), normalized into [0,180). A wall drawn 0→180 and one drawn 180→0 must share one lattice; using the raw curve direction mirrors the lattice between them. Walls more than `axisToleranceDeg` (0.1°) off that axis are skipped as `off-axis` — deliberate angled content is never rounded onto an axis.
- **Phase modulo trap (cost a debugging round)**: `floor(datum/G)` drops a whole quantum when the ratio lands a hair below an integer (`8.333…/0.02083… = 399.9999`), reporting a phase of ≈G instead of ≈0 — which turns every residual into ±G. `LatticeMath.PhaseOf` measures from the **nearest** lattice line and clamps dust to 0. Do not "simplify" it back to a floor.
- **Free-end detection** (`WallEndAnalyzer`): endpoint coincidence with another wall (≤ `connectionToleranceFt`, default 0.02 ft) → T-join (the end lies within the other wall's half width of its curve **and** the two are ≥15° apart, so a parallel neighbour is not mistaken for a join) → column plan bbox. `JoinGeometryUtils.GetJoinedElements` is deliberately unused: it reports joins anywhere along the wall, so it cannot say *which* end is free.
- **Hosted inserts are not an automatic skip** (unlike the off-axis fixers, which refuse any wall with a door): a wall is processed when every hosted door/window is at least `insertClearanceFt` (default 1'-0") from the moving end. Movements are ≤ G/2 = 1/8", so the clearance is generous and a blanket skip would exclude most residential partitions.
- **Coincident lines move together**: walls whose plan lines match (both endpoints within 0.001 ft, direction-agnostic) are expanded into the run automatically when they are candidates, and held back (`coincident-pair-conflict`) when they are not. This is the Pass B Defect B regression — a stacked pair split across levels — caught structurally instead of after the fact, and re-verified after the run.
- **Undo records**: every commit emits `{ElementId, End, DxFt, DyFt}`, the translation that reverses it (findings §7 asked for exactly this).
- **The audit covers lengths, not only candidates.** `LengthResidualIn` is the wall's own distance from a multiple of the quantum - datum-free and free-end-free - and `P0ResidualIn`/`P1ResidualIn` say which end carries the error. It is computed from `line.Length`, **not** `sP1 - sP0`: the projection is signed by the drawing direction, so the same geometry drawn right-to-left reported the opposite sign. Negative means short of a multiple. Walls rejected before the measurement (curtain/stacked, arcs, sloped, deliberately angled) carry `LengthMeasured = false` and must not be counted as dirty. **For a wall spanning between two others the dirty length is a measurement of the neighbour, not a fault in this wall** - the fix belongs to Pass B on the wall holding the end, and Pass C must not move anything (both ends sit at distance 0.000" on those centre lines). Hence the ordering rule: **Pass B first, Pass C second**; a length still dirty after Pass B is a Pass B gap.

- **Off-lattice lengths cluster at shared corners, and the pair is the fingerprint.** Re-audited 2 Dec 2026 (166 walls, after the model was edited): 143 on lattice, 15 off, 8 not measured. Each dirty pair sums to a clean number with equal-and-opposite residuals, which names one corner: `19991103` 144.7093" (-0.0407) + `20091780` 259.0407" (+0.0407) = 403.75"; `19991967` 8.7921" (+0.0421) + `20087019` 51.2079" (-0.0421) = 60.0"; `19945290` 309.2096" (-0.0404) + `20046397` 572.2904" (+0.0404) = 881.5". Moving the corner cleans both walls; Pass C cannot, because neither end is free. Read the pairs before reaching for the fixer.

- **A wall butting into the end of a parallel wall is classed free.** The T-join test rejects parallel neighbours on purpose (a parallel face does not stop an end sliding along it), but that also rejects a true butt: `19991381` (12") starts at Y = 1906.70931, the same plane where `19991103` (30") ends, and its body sits inside the 30" wall's thickness band. The analyzer sees that end as free and offers to move it +0.0407", which would open a 1 mm gap. Fix the corner as a unit until the analyzer learns the case (roadmap).
- **Gates**: `not-basic-wall` (curtain/stacked, unless `includeCurtainWalls`), `curtain-grid` (a curtain wall with internal grid lines - moving an end reflows its panels and mullions), `child-of-parent:<id>` (a wall used as a curtain panel or a stacked-wall member - only the top-most wall in the nesting tree is audited), `non-linear` (arcs), `non-planar` (sloped), `pinned`, `too-short`, `in-group` (model groups, opt-out), `dimension-constrained` (opt-out via `ignoreDimensionConstraints`), `both-ends-connected`, `inserts-near-moving-end`, `exceeds-max-move`, `below-min-length` (≥0.5 ft and ≥2× wall thickness). `includeCurtainWalls` defaults off; when on it accepts `WallKind.Curtain` only if the curtain grid has no internal lines and at most one panel, because a single-panel unit resizes predictably while a gridded one reflows.
- **Half-quantum ties grow.** A free-end residual of exactly quantum/2 is equidistant from two lattice lines, so `ResolveRounding` resolves `nearest` to `grow` in that case - deterministic, and erring toward the larger dimension instead of depending on the drawing direction. Verified on `20196287` (521.875" at a 1/4" quantum → 522.0"). `shrink`/`grow` remain explicit overrides.
- **Body joins are invisible to the free-end analyzer.** `WallEndAnalyzer` sees endpoint coincidence, T-joins and columns - not `JoinGeometryUtils` body joins to slabs/roofs. A wall joined to a floor can refuse the endpoint move with Revit's *"Can't keep elements joined"*; the transaction rolls back. Measured on 1130 Willoughby: 1 of 8 attempted (`19992053`, joined to floor `19894157`). The rollback is **classified** rather than reported raw: `ClassifyRollback` maps that text to `SKIP:join-constraint` with Revit's own wording as the reason, so a structural impossibility counts as skipped and `FAIL_ROLLBACK` stays reserved for the unexpected. Pre-identifying these before the attempt is still open (roadmap).
- **Three gaps found on 1130 Willoughby (2 Dec 2026), fixed 9 Dec 2026.** (1) `WallEndAnalyzer` compared plan positions only, so `20047517` (PAVILION) read `both-ends-connected` because BASEMENT walls sit 354" directly below it. Segments and columns now carry a Z interval (`GetZRange` from the bbox, falling back to the location line) and `IsConnected` requires `ZOverlaps` before the endpoint, T-join and column tests. Verified on a 1,682-wall model: 1,882 ends with a coincident partner still read connected (0 mismatches), and 5 ends whose only plan-neighbours sit in a non-overlapping Z band now read free. (2) `SelectFreeEnd` ran before the policy skips, so `dimension-constrained` was unreachable for a wall that also failed the connection test. The three structural checks (pinned, in-group, dimension-constrained) are now `StructurallyBlocked`, called on the free-end path after `ALREADY-ON-LATTICE` (preserving that priority) and on the no-free-end path before returning the geometric reason (never masking `not-a-line`). A wall that is both connected and dimensioned now reports `dimension-constrained` - confirmed on a 2-dimension wall connected at both ends. (3) A 0" linear dimension to a sketch model line is collected like any other dimension, so (2) now surfaces it as `dimension-constrained`; a distinct `dimension-locked-end` reason proved unnecessary.
- **Tests**: `tests/offaxis-lattice/` (22 TUnit tests) links `LatticeMath.cs` directly, the same trick as `tests/dwg-geometry` and `tests/sketch-geometry`. Run the test exe, not `dotnet test`.

### DWG Geometry Walk Safety (durable, learned from a hard crash)

- **Incident (v1.1.7.0, Revit 2024.3.6, SMS-SEA-L08)**: `extract_dwg_curves` on a linked DWG killed Revit with a **native stack overflow** — `0xc00000fd` faulting in Revit's own `Utility.dll` (Application Error 1000), right after a ~591 MB single-tick VM jump from full geometry materialization. Journal cut mid-write, no shutdown record.
- **Not a Roslyn crash**: the six `API_ERROR` "Assembly version conflict" journal lines fired earlier, at MCP-toggle time, from Revit's *static* add-in dependency checker (scans DLLs in the addin folder vs. preloaded assemblies). They are coincident noise — bind failures are `FileLoadException`/`MissingMethodException`/`TypeLoadException`, never stack overflows. The missing `%TEMP%\mcp_resolver_debug.log` confirmed the AssemblyResolve hook never fired.
- **Guardrail**: all recursive geometry walks in `dwg-commandset` must go through `DwgCurveSource.WalkGeometry` (depth cap `MaxGeometryWalkDepth = 50`, optional `GeometryWalkStats`, optional `cancelled` early-exit). `StackOverflowException` is **uncatchable** in .NET — managed try/catch (present in every handler) cannot save the process, so recursion is bounded structurally instead.
- **Residual risk**: a managed cap cannot prevent recursion *inside a single native call* (`GetInstanceGeometry()` on a pathological nested-block DWG, or `Tessellate()` on a hostile spline). If a user reports a Revit-native crash during DWG extraction again, suspect the DWG itself, not the plugin binding.
- **Tool params** (v1.1.9+): `extract_dwg_curves` gained `includeTessellation` (default `true`), `maxPointsPerCurve` (default 0 = unlimited, excess points omitted + `tessellatedTruncated` count), `countAll` (default `true`; `false` stops the walk at `maxCurves` so layer totals become partial). Handlers surface `depthCapped` in results when the 50-level cap was hit.
- **Wall-extraction knobs are request parameters, not consts.** `create_walls_from_dwg_poche` exposes `maxOpeningGapFt` (default 8.0; **0 disables opening bridging**), `pairAngleTolDeg` (2.0), `minOverlapFrac` (0.7) and `mergeGapFt` (3.0); `create_walls_from_dwg_layer` exposes `pairAngleTolDeg` (1.0), `minOverlapFrac` (0.7), `jambStubMaxFt` (2.0) and `mergeGapFt` (0.5). Note the two merge gaps differ on purpose — the poche pipeline chains across a 3 ft drafting gap before it needs bridge evidence. The remaining tunables (rail offsets, jamb ratios, dedup bands, pocket-strip rule) stay internal in `PochePipelineOptions` because they are tuned as a set. The poche handler's old `private const` tunables block was **dead code** (only `MaxWallThicknessFt` was ever read) and its `MergeGapFt = 0.5` contradicted the live 3.0 — deleted, so do not reintroduce consts there; wire through `PochePipelineOptions`.

### Roslyn Conflict Hygiene (durable)

- `send_code_to_revit` compiles **in-process** via `Microsoft.CodeAnalysis.CSharp 4.8.0`; its dep chain (`System.Collections.Immutable` 7.0.0.0, `System.Reflection.Metadata` 7.0.0.0, `System.Memory` 4.0.1.2, `System.Threading.Tasks.Extensions` 4.2.0.1, `System.Text.Encoding.CodePages` 7.0.0.0, `Unsafe` 6.0.0.0, + Roslyn DLLs) ships beside `RevitMCPCommandSet.dll`, which is why that DLL is LoadFrom-resident (sibling probing for the JIT-lazy Roslyn load) and can't hot-reload.
- Other add-ins (Ideate BIMLink et al.) may preload **newer** copies of the same chain before the MCP toggle → Revit's static checker logs `API_ERROR` conflicts at toggle. These are noisy but benign; `ExecuteCodeEventHandler` now runs an advisory preflight (`GetConflictWarning`, higher-version preloads only — a *lower* preloaded copy like Revit 2024's own `System.Memory` 4.0.1.1 is the proven-benign case) and classifies bind-type exceptions into an explicit `"Compile subsystem unavailable — ... Do NOT retry"` envelope (also logged to `%TEMP%\mcp_compile_conflicts.log`). The server tool surfaces that as a stop signal.
- **Resolver policy**: `CommandSetLoader`'s AssemblyResolve hook returns a name-matched (version-mismatched) candidate **only when the request carries no version**. Returning wrong-version assemblies for versioned requests is not reliably discarded by the CLR and would poison other add-ins' late resolutions.
- **`legacy\` subfolder**: resolver honors exact-identity dep copies in `dir\legacy\` (e.g. Unsafe 4.0.4.1 alongside 6.0.0.0), but the build/installer deliberately never stages it — hand-place only when a concrete binding needs it.
- **Planned**: out-of-process compile host (Roslyn moves out of Revit's process entirely; addin folder goes clean). Deferred — the crash was native, not binding-related, but the host still removes journal noise, ~591 MB compile-residency, and the whole conflict class.

### Interaction Guidelines

- Report exact counts: **Fixed**, **Skipped (reason)**, and **LargeFix**; flag constraint-locked (dimensioned/curtain-wall-hosted) elements that rolled back safely.
- When dispatching to the compiled tools, pass `elementIds`/`hostIds`/`lineIds` as JSON arrays or CSV strings. For spacing passes use 10–12 IDs per call; all warnings/errors are handled headlessly by the `FailuresProcessing` delegate.
- Always set `transactionMode: "none"` when a script/command manages its own transactions.
- `send_code_to_revit` contract: the snippet runs inside `Execute(Document document, object[] parameters)` — use lowercase `document`, return with `return ...`, length-like values are in internal **feet**. Compile-error line numbers are 1-based snippet-relative (since v1.1.6). Failure results are labeled `"Code failed to execute."` instead of a success envelope; a `"Compile subsystem unavailable"` error means the Roslyn chain hit an assembly conflict — **stop retrying and tell the user to restart Revit**. A companion global opencode skill `revit-code-execution` (in the user's `~/.config/opencode/skills/`) carries the durable API lessons for agents.
- `reload_command_set` (v1.1.7+): plugin built-in byte-loads matching command-set DLLs by hash; `RevitMCPCommandSet.dll` itself is LoadFrom-resident (Roslyn dependency probing) so it can't hot-reload — restart Revit to refresh it. The tool returns the full registered-command list, useful to verify tool advertisement vs registration.
- Release workflow (as of v1.1.7): merge feature branches into `main`, bump version in `plugin/Properties/AssemblyInfo.cs` + `server/package.json` (+ `npm install --package-lock-only` in `server/`), build installer via `powershell -Command "& { .\installer\build-installer.ps1 }"` (R20–R23 dwg/offaxis build failures inside the installer are **expected** — those extras ship only for R24–R26), build `offaxis-commandset/build-package.ps1` if the off-axis set changed, commit the regenerated `.iss`, push, tag, `gh release create -R chris4d/mcp-servers-for-revit` (plain `gh` targets the upstream repo and 403s).`

---

## Sketch Command Set

Second feature set of this fork, in a **separate assembly** (`SketchCommandSet.dll`, folder `sketch-commandset/`) so it hot-reloads via `reload_command_set` and keeps the off-axis set's identity clean. The installer auto-discovers `*-commandset` folders for both the build loop and the command-set checkbox, so adding this set required **no installer edits**.

### The command

`align_sketch_to_walls` — finds straight sketch edges sitting within tolerance of a parallel wall face and translates them onto that face. Walls are never modified. `previewOnly: true` is the "identify only" half (there is deliberately **no separate detector tool**: unlike off-axis detection, this needs no warning-engine pass, and `previewOnly` already returns the full match report).

| Param | Default | Notes |
|---|---|---|
| `hostIds` | all | Floors to process |
| `wallIds` | all | Restrict candidate walls |
| `categories` | all supported | Currently `Floor` only; unsupported names are echoed back in `UnsupportedCategories` |
| `toleranceInches` | 1.0 | Max perpendicular distance to a face |
| `maxAngleDeg` | 1.0 | Parallel gate (**filter only — edges are never rotated**) |
| `minOverlapInches` | 6.0 | Lateral overlap with the wall's extent |
| `maxMoveInches` | 1.0 | Vertex-movement cap; over-cap ⇒ element skipped |
| `previewOnly` | false | No transaction |
| `includeNearMisses` | true | Reports edges between tolerance and 3× tolerance |
| `includeWallEnds` | false | Treats free wall end caps as targets |
| `endToleranceInches` | 0.5 | Max distance to an end cap (tighter than `toleranceInches`) |
| `alreadyAlignedInches` | 0.01 | Below this the edge is reported `AlreadyAligned`, never moved |
| `ambiguityInches` | 0.01 | Opposing faces this close ⇒ `Ambiguous`, skipped rather than guessed |
| `minSegmentInches` | 0.0625 | Post-closure segment floor; below it the host is skipped |
| `maxElements` | 50 | Batch cap |

### Architecture — the generalization contract

Three layers, so "other sketch-based elements" and "other reference targets" are each **one new class**:

1. **`Geometry/SketchAlignCore.cs`** — Revit-free, all math in **sketch-plane local 2D** (`Pt2`, never `XYZ`, never world Z). This is the decision that makes sloped roof planes reuse the horizontal-floor solver with no new geometry code. Tested by `tests/sketch-geometry/` (source-linked, same trick as `tests/dwg-geometry`).
2. **`Services/Alignment/`** — `ISketchHostAdapter` (`FloorSketchAdapter` today) returns a `SketchContext` (plane + loops of `ModelCurve`/`Line`); `WallFaceCache` is the target source and yields `TargetLine`s projected onto the sketch plane. Adding a sketch host (Ceiling, FootPrintRoof, in-place extrusion) = one adapter + one registry entry. Adding a reference type (grids, reference planes, model lines) = one target source.
3. **`SketchAlignmentEventHandler`** — orchestration, guards, transactions, reporting. Adding either of the above never touches it.

### Behaviour that matters

- **Translation only.** Measured on a live project, all 22 in-tolerance matches were within **0.1°** of parallel — zero cases between 0.1° and 30°. The angle gate therefore exists to *reject* non-parallel neighbours (a jog running into a face), not to trigger a rotation.
- **Ray-ray re-closure.** A translated edge drags its neighbours' shared vertices, so **every changed segment is written, not just the matched one**. Each vertex is the intersection of the two adjacent supporting lines, so closure is exact by construction and verified afterwards.
- **Collinear neighbours** (a face split by an opening) project the shared vertex onto the common plane rather than falling back to a midpoint.
- **Faces, not centreline ± width/2.** `Wall.Width` plus the location curve is unreliable because the API does not expose the wall's location line. Faces come from wall solid geometry, filtered to vertical planar faces running along the wall axis (which excludes end caps), deduped by plane.
- **Rejected, not guessed:** equidistant opposing faces ⇒ `Ambiguous`; a parallel face in range but with insufficient lateral overlap ⇒ `OverlapRejected`. A relaxed (3×) second match pass produces `NearMisses` so tolerance can be tuned from data.
- **Hosts with inserts are *not* skipped** (a deliberate departure from the off-axis fixers, which skip any host with hosted elements or openings). A floor opening is an independent element and a floor-hosted family is face-hosted, so neither is disturbed by moving a boundary line — while skipping would exclude most real floors. The count is reported as a note; the dimension-constraint check plus transactional rollback cover the actual risk.
- **Per-loop guards, all-or-nothing per element:** post-solve minimum segment length, no direction reversal, no self-intersection (O(n²)), vertex movement ≤ `maxMoveInches`. Any failure skips the element with a reason rather than half-applying.
- **Automatic sketch dimensions are not constraints.** Revit generates *weak* dimensions for every sketch — category `OST_WeakDims` (id `-2000261`, subcategory "Automatic Sketch Dimensions"), unlocked, `ViewSpecific=false`, no owner view, value ≈ 0. On 1130 Willoughby they outnumber real dimensions 14,736 to 1,513. The original gate counted all of them, so any floor whose only dimensions were automatic was skipped even though nothing constrained it. `CollectDimensionConstrained` now ignores `OST_WeakDims` unless `IsLocked` is true (a user can lock an automatic dimension, and a locked one is a real constraint). Effect on that model: 1 floor / 4 lines → **4 floors / 19 lines**, including three paving floors the user had never constrained.
- **End caps are opt-in targets (`includeWallEnds`, default off).** A free wall end exposes a cap face *across* the wall; a sketch edge running across the wall near that end can be aligned to it, which the side-face matcher can never see (it filters faces to those parallel to the wall axis). End caps carry their own tighter `endToleranceInches` (default 0.5") because a large gap at a wall end is more likely a deliberate setback than slop. Their extent is the wall thickness centred on the location curve, **not** the axis length. Joined ends are never targets: `WallEndExposure` mirrors Pass C's `WallEndAnalyzer` (endpoint coincidence → T-join → column, same order and tolerances) rather than source-linking it, because both command sets load side by side in Revit and must not define the same types — keep the two in step. Verified on 1130 Willoughby: 333 side faces + **47 end caps, 0 at a joined endpoint**, and the only model-wide match is the 0.25" edge at wall `19991103`'s free end.
- **Never iterate a live `FilteredElementCollector` across a commit.** `Execute` commits one transaction per host, and `CollectCandidates` originally returned a lazy `Concat` of three collectors — so the *second* host threw *"The iterator cannot proceed due to changes made to the Element table"*. It only surfaced on multi-floor runs; a single target exhausts the iterator before the first commit. Candidates are now materialized with `ToList()`. Any future lazy enumeration that spans the commit boundary fails the same way, and a timeout does **not** cancel Revit-side work — the run keeps committing, so never retry against a still-running handler.
- **Batch sizing:** one call per 3–4 hosts keeps each call well inside the client timeout on a 1,676-wall model. A first call immediately after the Revit MCP switch is toggled spends its budget on assembly load/JIT and is the most likely to time out.
- **Unsupported in v1, reported not silently dropped:** loops containing arcs/ellipses (ray-ray closure assumes lines) and curved walls (no single wall axis for the end-cap filter). Neither is common in the observed target model — the reference floor had 34 straight segments and 0 curves.

### Live validation (first run, 272-floor production model)

First run against a real project surfaced three genuine bugs, all fixed and re-verified:

1. **Dimension references — element vs sketch curve (correctness).** The check inherited from the off-axis fixers tests whether the *host element id* appears in `Dimension.References`. On a 272-floor model that is wrong in both directions: 30 floors have only face dimensions (slab thickness, spot elevations — harmless, wrongly skipped) while 51 have a **sketch curve** dimensioned (a real constraint, wrongly allowed). Fixed by testing the ids of the sketch's own `ModelCurve` carriers. Counts on that model: element-only 30, curve-only 51, both 80, neither 111.
2. **Sketch-plane Z is not the slab Z.** A floor's sketch plane can sit far from the slab it generates — measured at Z=0 for slabs at Z=63 ft, and Z=18 for slabs at Z=24–30. The wall-reach filter used the sketch plane Z, so every wall was rejected for those floors. Fixed by testing interval overlap against the **host's bounding box** Z range. Effect: floors finding wall faces went 44 → 70, floors with matches 12 → 18, lines that would move 47 → 66.
3. **Already-aligned must beat ambiguous.** An edge 0.001 in from two opposing faces of a thin wall was reported `Ambiguous`; there is nothing to move, so `AlreadyAligned` is now checked first.

Write path verified on ENTRY LEVEL floor 10814675 (3 matched edges, 4 lines, 0.71 in max move): `ALIGNED`, closure gap 0, and an **independent** face re-measurement (no command-set code involved) put all four lines at 0.00000 in from their wall faces, all curves still on the sketch plane. Revert is a single Ctrl+Z (one transaction per host).

**Deployment gotcha found the hard way:** driving the handler from a `send_code_to_revit` snippet with `Assembly.LoadFrom(deployedPath)` **locks the deployed DLL in Revit's process** and every later `dotnet build` fails at the deploy copy step (`MSB3021`, "locked by Autodesk Revit") until Revit exits. Always use `Assembly.Load(File.ReadAllBytes(path))` — same reason `CommandSetLoader` byte-loads. To force a fresh assembly when iterating, load from the build output path rather than the deployed one.

### Deployment note

`PublishAddinFiles` is **false** for every command set - this project and all three siblings (`commandset`, `dwg-commandset`, `offaxis-commandset`): a command set is side-loaded by `revit_mcp_plugin` via `commandRegistry.json`, not a standalone add-in, so the Nice3point add-in publish - which writes into the user's Revit Addins folder on every build - is disabled. (It was inherited as `true` from the upstream core set in `e4696a1` and copied into the two fork-specific sets; before it was switched off it had left 19 orphan DLL folders across `Addins\2020-2026`, ~370 MB, none of them loadable because no `.addin` manifest is written for a command set.) `DeployCommandSet` handles the real deployment: always to `plugin/bin/AddIn <year> <config>/.../Commands/SketchCommandSet/<year>/`, and to `%APPDATA%\...\Addins\<year>\revit_mcp_plugin\Commands\SketchCommandSet\` in Debug only.

Two files are **source-linked** from `offaxis-commandset/Utils/OffAxis/` rather than copied: `SilentFailuresPreprocessor.cs` and `ElementIdCompatExtensions.cs`. Headless failure handling is safety-critical and must not diverge between sets; a rename there breaks this build loudly. (`ToElementId` was added to the compat file alongside the existing `GetIntValue`.)

The project declares **R22–R26 only** — see §Build & Conventions for why and how the installer handles it. The sketch plane basis is derived from `Plane.Normal` rather than reading `Plane.XVec`/`YVec` (which the off-axis set reaches by reflection with a fallback, a signal that their availability varies by version).

---

## Frozen Script Archive

The original Roslyn `.csx` prototype scripts (detectors, fixers, spacing regularizer) and the full spec are **frozen and preserved** in the separate archive repo `revit-fix-line-innacuracy` (last state: branch `feature/failures-processing-pipeline`). They are **superseded** by the compiled `OffAxisCommandSet` commands in this repo and should be treated as historical reference only — the compiled commands are the live source of truth.

---

## Build & Conventions

- **Revit installed locally is 2024**; command sets build with `-c "Release R24"`.
- Repo targets Revit 2020–2026 (R20–R26). The core set/plugin and `dwg-commandset` compile for **R20–R26**; `offaxis-commandset` and `sketch-commandset` need the Revit 2022 APIs (`Sketch.GetAllElements`, `Ceiling.SketchId`, `Floor.SketchId`) and declare **R22–R26** only. Both the installer and the release workflow skip any configuration a csproj does not declare, so an unsupported year logs one skip line instead of a build error. Shipping matrix: 2020–2021 core + DWG; 2022–2026 all four sets.
- Plugin side-loads command sets from `%APPDATA%\Autodesk\Revit\Addins\{year}\revit_mcp_plugin\Commands\{SetName}\{year}\*.dll`, discovered via `commandRegistry.json` + `Assembly.LoadFrom`.
- **Every command-set csproj sets `PublishAddinFiles=false`** (NuGet default is also `false`). That property is a Nice3point *add-in* publish into `Addins\{year}\{AssemblyName}\`, and a command set is not an add-in — the publish only produced orphan DLL folders that Revit never scanned (no `.addin` manifest is generated for a command set). Use `DeployCommandSet` for command-set deployment; only `plugin/` should publish as an add-in.
- **Commit only intentionally.** Don't push to upstream unless explicitly requested.

---

## Roadmap

See [`ROADMAP.md`](ROADMAP.md) for the ordered backlog: released status, the two landed-but-unreleased feature sets (Pass C and the Sketch Command Set) with their remaining work, and the deferred out-of-process compile host design.
