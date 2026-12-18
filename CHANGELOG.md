# Changelog

All notable changes to this fork are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Fixed

- **Orientation-dependent perpendicular normal corrupted the spacing audit.** `ComputeGeo`
  (detector) and `ComputeG2` (fixer) projected the line midpoint onto the normal `(-uy, ux)`
  without canonicalizing direction, so the same grid drawn the other way reported the opposite
  sign for `p`. The reported angle was already normalized; `p` was not. On Emerald Bay this
  shifted a family's lattice phase by half a quantum and produced false off-lattice findings of
  exactly 0.033 in on the Y families and 0.101 in on the X families for walls that sat exactly
  on the lattice (`MaxPhaseSpreadIn` 0.1011 against grids that agree to 0.0007). The fixer used
  the same value, so it could have moved a wall to a lattice the audit never measured.
  Canonicalization now lives in `LatticeMath.CanonicalAxis` / `NormalProjection` so both
  handlers share one implementation, and `CanonicalAxisTests` pins it (7 tests).
  After the fix on Emerald Bay: 90-degree spread 0.1011 → 0.0007 in, 180-degree 0.033 → 0 in,
  `OffLatticeMovable` 138 → 94, and a probe wall's offset −0.0347 → −0.0017 in.
- **`detect_spacing_elements` could never report anything.** Its lattice phase was computed from
  the element's *own* offset from the grid (`PhaseOf(p − gridP)`) and the element was then measured
  against that lattice, so the residual was identically zero by construction. Every call returned
  `TotalOffLatticeFound: 0` regardless of the model — on Emerald Bay, 253 walls were off a 1/4"
  lattice while the tool reported a clean result. The phase now comes from the grid coordinate
  (`PhaseOf(gridP)`), so grid lines are lattice points and the reported offset is real. Found by
  re-deriving the formula after a field report blamed the zero on the movable subset; regression
  test `GridAnchoredResidual_IsMeasuredFromTheDatum_NotFromTheElementItself` pins the distinction.
- **`PhaseDistance` and `SnapAlong` disagreed at half-quantum ties.** The former used the default
  banker's rounding, the latter `AwayFromZero`, so at even half-multiples the reported residual
  carried the same sign as the movement instead of the opposite one — a fixer could report "0.125
  above the lattice" and then move the element further up. Both now use `AwayFromZero`, so
  `DeltaInches == −ResidualInches` everywhere. Test: `HalfQuantumTie_ResidualAndDeltaAgreeInDirection`.
- **`create_walls_from_dwg_poche` carried a dead tunables block that contradicted the live
  values.** Twenty `private const` fields sat in the handler, but only `MaxWallThicknessFt` was
  ever read — the real knobs live in `PochePipelineOptions`. Worse, the dead `MergeGapFt = 0.5`
  disagreed with the live `3.0`, so anyone tuning from that block would have changed nothing. The
  block is gone; the exposed knobs now flow into `PochePipelineOptions`.
- **`fix_spacing_elements` kept `previewOnly` across calls.** The command instance is created once
  and reused, and `PreviewOnly` was only assigned when the parameter was present — so a
  `previewOnly: true` call left every later call in preview mode until Revit restarted. It is now
  reset on every request, like `maxMoveInches` already was.
- **The installer reported Cursor as detected on machines that never had it.** Both detection
  paths — the checkbox pre-check and the silent-install fallback `ConfigureDetectedClients` — used
  `DirExists(%USERPROFILE%\.cursor)`, but the installer *creates* that directory when it writes
  `.cursor\mcp.json`, so a single install made Cursor "detected" forever. Detection now checks for
  `Cursor.exe` under `%LOCALAPPDATA%\Programs\Cursor`, `%LOCALAPPDATA%\Programs\cursor` and
  `%ProgramFiles%\Cursor`, and the caption reads "not detected - check to force" when absent.
  Found on a machine with a suite-owned `.cursor\mcp.json` (and a `.bak` from 24 Sep) but no Cursor
  executable anywhere; Claude Desktop and AnythingLLM were genuinely installed and unaffected.
- **`fix_spacing_elements` did not compile for Revit 2022.** The new category gate used
  `ElementId.Value`, which does not exist on R22 — `ElementIdCompatExtensions.GetIntValue` exists
  precisely to hide that split. The local R24 build passed and CI's R22 leg caught it, so v1.6.0
  produced no release. It now uses `GetIntValue()`; R22/R24/R26 all build.
- **Spacing-fixer skip reasons named the wrong obstacle.** A dimensioned curtain wall reported
  `dimension-constrained`, implying the dimension was the blocker, when its wall kind alone makes
  it immovable; a non-geometric element (a Phase, a dimension) fell through to `non-linear`,
  reading as a curved wall. The category gate now runs first (`unsupported-category`), then
  `pinned`, then `not-basic-wall` — the order the detector already used — then `in-group` and
  `dimension-constrained`. Found while testing on Emerald Bay: a curtain wall at `3460886`
  reported `dimension-constrained`, and Phase id `1` reported `non-linear`.

### Added

- **`DatumConflict` / `ConflictGrids`** on each direction family in the spacing datum report.
  A family whose grids genuinely disagree about the phase now says so instead of averaging the
  disagreement into a plausible-looking `MaxPhaseSpreadIn`.
- **`Denominators`** block on `detect_spacing_elements`, reconciling `WallsScanned` +
  `BeamsScanned` = `Scanned` and explaining why `detect_length_elements` reports a lower count.


- **`rounding` and half-quantum tie handling on `fix_spacing_elements`.** A residual of exactly
  half a quantum is equidistant from two lattice lines, and which way it resolves changes the
  spacing to every neighbour. `rounding: "nearest"` (default) now reports the element as
  `AMBIGUOUS` and leaves it alone; `"lower"` / `"upper"` resolve it deterministically and keep the
  whole run moving one way. This is the 3/8" finish-offset case on a 1/4" lattice — 3/8" is
  1.5 × 1/4" (a tie) but 3 × 1/8" (clean) — so a coarse quantum can no longer silently collapse
  deliberate build-ups.
- **`detect_spacing_elements` now audits every wall and beam, not just the movable subset.** It
  reports `OnLattice` / `OffLatticeMovable` / `OffLatticeImmovable` with `ExcludedByReason`
  (pinned, dimension-constrained, hosted, joined, in-group, non-basic wall, too short, no matching
  grid family, exceeds-max-move) and `OverMaxMove`, so a zero count can no longer be mistaken for
  a clean model. Immovable offenders are listed in `ImmovableFindings` with their offset and
  reason.
- **Datum reporting on the Pass B tools.** `detect_spacing_elements` returns
  `DatumReport.PerDirection`: each grid direction family's `PhaseIn`, `MaxPhaseSpreadIn` and member
  grids — the same shape Pass C already emits — so a grid-anchored lattice can be told apart from
  an absolute one. `fix_spacing_elements` adds the anchoring `DatumGrid` to every log entry.
- **`fix_spacing_elements` skip vocabulary.** `missing`, `unsupported-category`, `pinned`,
  `not-basic-wall`, `in-group`, `dimension-constrained`, `non-linear`, plus the existing move
  outcomes, summarised in `SkippedByReason` so counts reconcile.
- **Host-detection radii are request parameters on `create_point_based_element`.** Auto host
  detection was hard-wired to 5 mm beyond half a wall's width (`GetNearestWallByLocationLine`), a
  5 ft element fallback, and a 1 m face radius — so a door placed from DWG-derived coordinates a
  few inches off the centreline simply failed with *"No valid host found"*. Each element now
  accepts `hostCenterlineToleranceMm` (5), `hostSearchRadiusMm` (1524) and
  `hostFaceSearchRadiusMm` (1000). `hostWallId` remains the exact escape hatch; these widen the
  automatic one. Defaults reproduce the old behaviour exactly.
- **`create_dimensions` exposes its two layout constants.** The dimension line's fallback offset
  was a hard-coded `+1.0 ft` along Y and auto reference detection searched within 5 ft; both are
  now per-dimension parameters, `lineOffsetMm` (304.8) and `referenceSearchRadiusMm` (1524). 1 ft
  reads very differently at 1/4" scale than at 1"=1'-0", and the 5 ft reference window silently
  produced dimensions with no references when the picked points sat further out.
- **Wall-extraction tolerances are now request parameters.** The DWG wall tools hard-coded the
  heuristics that decide what becomes a wall. `create_walls_from_dwg_poche` now takes
  `maxOpeningGapFt` (default 8.0 — the longest collinear gap bridged as a door opening; **0
  disables bridging**), `pairAngleTolDeg` (2.0), `minOverlapFrac` (0.7) and `mergeGapFt` (3.0);
  `create_walls_from_dwg_layer` takes `pairAngleTolDeg` (1.0), `minOverlapFrac` (0.7),
  `jambStubMaxFt` (2.0) and `mergeGapFt` (0.5). Both results echo the effective options. Defaults
  are unchanged, so existing calls behave exactly as before.
- **`align_sketch_to_walls` exposes its decision thresholds.** `alreadyAlignedInches` (0.01),
  `ambiguityInches` (0.01) and `minSegmentInches` (0.0625) were consts; they are now parameters.
  `AlreadyAligned` vs `Matched` is user-visible status, so the 0.01" line it turns on should be
  tunable without a rebuild.
- **`fix_spacing_elements` gained `previewOnly` on the MCP surface.** The command parsed it but the
  tool schema never forwarded it, so preview mode was unreachable from an MCP client.

### Changed

- **`create_line_based_element` no longer advertises `thickness`.** The tool required it and the
  handler never read it — the wall's thickness came from `typeId`, so `thickness: 200` with a 6"
  type produced a 6" wall with no warning. The field is gone from the schema and from
  `LineElement`, and the tool description now says thickness comes from the type. Zod strips
  unknown keys, so existing callers that still send `thickness` keep working; they just stop being
  told it matters. `create_surface_based_element` is unaffected — it genuinely uses `thickness` for
  the top-level computation.
- **Removed three orphaned helpers and their fields.** `CreateOrGetWallType` /
  `CreateOrGetDuctType` (`CreateLineElementEventHandler`) and `CreateOrGetFloorType`
  (`CreateSurfaceElementEventHandler`) plus `_wallName` / `_ductName` / `_floorName` came in with
  the initial import, were never called, and implemented a thickness-driven type-synthesis policy
  the live code deliberately replaced with "use the requested type, else the first available one".
  They carried Chinese-market sample-code fingerprints (`Name.Contains("常规")`, metric type
  naming) and could only have been revived by undoing the current design.
- **`quantumInches` on the Pass B spacing tools.** `fix_spacing_elements` and its companion
  `detect_spacing_elements` hard-coded a 1/4" lattice (`0.25 / 12.0` in both handlers). The step
  is now a request parameter, defaulting to `0.25`, so a project drawn on 1/8", 1/2" or 1" can be
  regularized without a rebuild. Both tools echo the `QuantumInches` they used in their result, and
  both must be given the same value — the detector's reported offsets describe whatever lattice it
  was told to measure against. The handlers now call `LatticeMath` (`PhaseOf`, `SnapAlong`,
  `ResidualInches`, `SnapToleranceInches`) instead of their own `floor(p / G)` copies, which also
  removes the modulo trap documented for Pass C: a coordinate landing a hair below an integer
  multiple used to report a phase of ≈G instead of ≈0, turning every residual into ±G.

### Removed

- **`plugin/Configuration/commandRegistry.json`.** An orphaned, hand-maintained snapshot of a
  generated artifact, and fork-only — upstream has no JSON registry at all, building one at runtime
  by scanning each set's `command.json`. Added in `d6674f4` ("Snapshot: commandRegistry.json seed
  template") twelve days *after* `c5cb58f` gave the installer a manifest-driven generator, it never
  had a consumer: no build step copies it, no script reads it, and no commit on any branch ever
  referenced it as a path. It had already drifted — missing `align_sketch_to_walls` entirely,
  missing the sketch set, all 40 entries `enabled: true` against the shipped opt-in design, and a
  hand-paraphrased poche description with `pochAc` where `poche` was meant. The three registries that
  actually ship are all generated from the manifests (installer `registry-entries.json` fragments,
  release `commandRegistry.seed.json`, and `PathManager.CreateDefaultCommandRegistryFile` at
  runtime), so nothing needs replacing.

## [1.4.0] - 2026-12-04

### Added

- **`align_sketch_to_walls`: optional wall-end targets.** `includeWallEnds` (default `false`) adds
  the end caps of free wall ends as alignment targets, with their own tighter `endToleranceInches`
  (default `0.5"`). The side-face matcher filters faces to those parallel to the wall axis, so an
  edge running *across* a wall near its end was previously invisible — on 1130 Willoughby that was
  a 0.25" edge at wall `19991103`. Ends that meet another wall's endpoint, butt into another wall,
  or sit inside a column are never targets (mirrors Pass C's `WallEndAnalyzer`). Verified on that
  model: 47 exposed end caps, **0** at a joined corner, one 0.25" match model-wide, and that edge
  landed at 0.0000" with closure gap 0.

## [1.3.2] - 2026-12-04

### Fixed

- **Sketch alignment treated Revit's automatic sketch dimensions as user constraints.** Revit
  generates *weak* dimensions for every sketch (`OST_WeakDims`, category id -2000261, subcategory
  "Automatic Sketch Dimensions"), unlocked and with no owner view. The constraint gate counted all
  of them, so a floor whose only dimensions were automatic was skipped even though nothing
  constrained it — on 1130 Willoughby they outnumber real dimensions 14,736 to 1,513. The gate now
  ignores weak dimensions unless `IsLocked` is true, since a locked automatic dimension is a real
  constraint. Effect on that model: 1 floor / 4 lines → **4 floors / 19 lines** at default
  thresholds, all verified at 0.000000" against their target wall faces afterwards.

## [1.3.1] - 2026-12-04

### Fixed

- **Sketch alignment failed on any run with more than one floor.** `Execute` commits one
  transaction per host, but candidate collection returned a lazy `Concat` over three
  `FilteredElementCollector`s. The first commit invalidated the iterator, so the second floor
  threw *"The iterator cannot proceed due to changes made to the Element table"*; a single
  target never hit it because the iterator was already exhausted. Candidates are now
  materialized before the loop. Found by the first model-wide run (272 floors → 17 floors,
  62 lines, every targeted line verified at 0.000000" afterwards, and a repeat sweep reports
  nothing left to do).

### Changed

- Batch guidance for large models: 3–4 hosts per call. A client timeout does **not** cancel
  Revit-side work, so a timed-out run keeps committing — wait for the document to be idle
  before retrying, or the next call collides with the running handler.

## [1.3.0] - 2026-12-02

### Added

- **Sketch Command Set** — new hot-reloadable command set (`SketchCommandSet.dll`) exposing
  `align_sketch_to_walls`. Straight floor sketch edges within tolerance of a parallel wall face
  are translated onto the face and the sketch loop is re-closed by exact ray-ray intersection, so
  no gaps or self-intersections are introduced; walls are never modified. `previewOnly` reports
  what would move without changing the model.
  - Architecture is built to generalize: a Revit-free geometry core in sketch-plane local 2D
    (20 TUnit tests in `tests/sketch-geometry`), an `ISketchHostAdapter` + target-source layer so
    ceilings/roofs and grids/reference planes/model lines are each one new class, and an
    orchestration handler that neither of those changes touches.
  - Live-validated on a 272-floor production model: 105 eligible floors, 18 with matches (66
    lines that would move), and a verified write on floor `10814675` — 3 edges at 0.5"/0.5"/0.4977"
    landed at 0.00000" by independent re-measurement, closure gap 0, one transaction.
  - Skips and reports rather than guessing: pinned floors, sketch curves referenced by a
    dimension, arcs/ellipses, curved walls, ambiguous equidistant faces, insufficient lateral
    overlap, and any loop whose vertices would move past `maxMoveInches`.
- **Pass C: along-axis wall-length quantization** — `detect_length_elements` (read-only audit)
  and `fix_length_elements` (fixer) in `OffAxisCommandSet`. Pass B regularizes a wall *across*
  its length; Pass C regularizes it *along* the length by moving only the end that is not
  connected to another wall, beam or column, so a joined end keeps its join.
  - `datum: "grid"` (default) anchors the lattice to the perpendicular grid family (grid 1 for
    X-running walls, grid A for Y-running walls); `"fixedEnd"` anchors it at the retained end and
    therefore guarantees the resulting length is an exact multiple of the quantum; `"origin"`
    anchors it at the internal origin.
  - The detector reports `LengthIsCleanAfter` and `RetainedEndResidualIn` separately, because
    snapping an endpoint onto a grid-anchored lattice only yields a clean *length* when the
    retained end is already on that lattice.
  - Coincident walls (the same line on two levels) move together or are held back, and every
    committed move emits an undo record.
  - The audit reports the length itself, not only the movable candidates: `LengthResidualIn`
    plus `P0ResidualIn`/`P1ResidualIn` say which end carries the error, so a both-ends-joined
    wall whose length is derived from its neighbours reads as a spacing diagnostic instead of a
    silent skip. That makes the intended order Pass B (spacing) first, then Pass C (lengths).
  - Revit refusals are classified: a rollback caused by *"Can't keep elements joined"* is
    reported as `SKIP:join-constraint` with Revit's own wording, leaving `FAIL_ROLLBACK` for
    the unexpected.
  - New `tests/offaxis-lattice` TUnit suite (18 tests) covering the Revit-free lattice math.

### Changed

- Command-set projects no longer publish into the Revit Addins folder. `PublishAddinFiles` is now
  `false` for all four sets; it was inherited as `true` from the upstream core set and had left 19
  orphan DLL folders (~370 MB) across `Addins\2020-2026`, none of them loadable because no
  `.addin` manifest is written for a command set. `DeployCommandSet` remains the real deployment
  path.
- Installer: the command-set build loop now skips a set that does not declare the configuration
  being built, so an unsupported Revit year logs one skip line instead of a build error (this is
  what lets `SketchCommandSet` declare R22–R26 while the extras declare R24–R26).

### Fixed

- Sketch alignment: the dimension-constraint check tested the **host element id**, so floors with
  only face dimensions were wrongly skipped while floors with a dimensioned **sketch curve** were
  wrongly allowed. It now tests the ids of the sketch's own `ModelCurve` carriers.
- Sketch alignment: the wall-reach filter used the sketch-plane Z, but a floor's sketch plane can
  sit far from the slab it generates (observed at Z=0 for a Z=63 ft slab). It now tests interval
  overlap against the host's bounding box.
- Sketch alignment: an edge 0.001" from two opposing faces of a thin wall was reported
  `Ambiguous`; `AlreadyAligned` is now decided first.

## [1.2.2] - 2026-11-03

### Changed

- Re-released for the SMS-Toolkit suite alignment. Plugin/server behavior is
  unchanged from 1.2.1; version metadata and release assets are refreshed so
  the suite can pin a fresh tag.

## [1.2.1] - 2026-11-03

### Fixed

- Installer: the AI-client config JSON sanity guard rejected **every** config
  containing a comma (`Pos(',', S)` instead of `Pos(',,', S)`), so Claude
  Desktop, Cursor, and AnythingLLM config writes all failed with "Unable to
  update the … AI-client config safely" and the file was left untouched. Most
  visible with AnythingLLM, whose checkbox is auto-selected whenever the app is
  installed. The rejection dialog now directs the user to contact the developer
  with the installer log.
- Installer: OpenCode detection emitted all fields on one space-joined line
  (PowerShell parsed the unparenthesized `+` expressions in the `@(...)` array
  as a single string), so the installer saw `installed=1 version=...` and
  treated OpenCode as absent. Detection now writes one field per line; a
  regression assertion covers the line count.
- Installer: custom completion and config-error dialogs now use
  `SuppressibleMsgBox`, so `/VERYSILENT /SUPPRESSMSGBOXES` no longer hangs on
  the final "Installation complete" message box.
- Installer: removed the empty vertical gap left by the hidden OpenCode V1/V2
  sub-checkbox when the OpenCode version is known.
- Plugin: the default `commandRegistry.json` now writes every discovered command
  as disabled, so fresh deployments (standalone, suite, or manual ZIP) require
  an explicit user opt-in instead of enabling everything.
- Installer: client-config uninstall now removes only entries that point at this
  installer's exact shim path; a suite-owned entry is left untouched. OpenCode
  `Remove`/`Verify` accept `-ShimPath` and enforce the same ownership rule.

### Added

- Standalone installer now builds for Revit 2020-2026 (2020-2023 core-only;
  2024-2026 include Dwg/OffAxis). Release assets also include
  `opencode-config.ps1`, `core-manifest.json`, and
  `commandRegistry.seed.json` for suite consumption.
- Suite direct-deploy contract documented: the SMS-Toolkit suite owns direct
  deployment and client auto-config; this standalone installer remains the
  testing/piecemeal-update override.
- OpenCode 2 support: the installer detects the CLI or the desktop app (including
  its bundled `opencode-cli.exe`), writes the native `mcp.servers` shape with
  `codemode: false` (direct tool listing instead of Code Mode), honors
  `OPENCODE_CONFIG_DIR` / `XDG_CONFIG_HOME`, and preserves `.jsonc` comments
  and trailing commas. Known versions auto-select the shape; unknown versions
  prompt; no OpenCode installation skips the config entirely. Existing legacy
  configs are migrated to native when OpenCode 2 is detected, and native configs
  are converted back to legacy when OpenCode 1 is detected.
- `installer/opencode-config.ps1` replaces the Inno string surgery for OpenCode
  with a validated, atomic JSONC-aware editor. Uninstall removes the Revit
  entry from both `opencode.json` and `opencode.jsonc` without disturbing other
  servers.
- Tests: `installer/test-opencode-config.ps1` (CI job) and
  `server/test/smoke.mjs` (`npm run test:smoke`). Optional
  `installer/verify-opencode-v2.ps1` + manual `opencode-v2-smoke` workflow
  validate the real OpenCode 2 CLI.

## [1.1.9] - 2026-09-30

### Added

- Dynamic tool advertisement: the plugin serves its registered-command list
  through a new `get_registered_commands` built-in, and the MCP server folds
  the advertised `tools/list` to match — Revit-backed tools whose command is
  not registered are disabled/hidden and calls fail with a clear "not enabled"
  error. Offline behavior stays stable (while the plugin is unreachable the
  full list is advertised); plugins predating `get_registered_commands` are
  probed once and then left on the full list. Also batch-notifies
  `tools/list_changed` (one notification per availability change, not one per
  tool).
- DWG geometry walk safety: shared depth-capped walk (`DwgCurveSource.WalkGeometry`,
  `MaxGeometryWalkDepth = 50`) used by all four recursive geometry walks
  (extract curves, model lines, poche walls, layer collection). Hardens against
  the SMS-SEA-L08 crash (Revit 2024.3.6, `0xc00000fd` native stack overflow in
  Revit's `Utility.dll` after `extract_dwg_curves` on a pathological DWG).
- `extract_dwg_curves` params: `includeTessellation` (default `true`),
  `maxPointsPerCurve` (default 0 = unlimited; excess points omitted with
  `tessellatedTruncated` count), `countAll` (default `true`; `false` stops the
  walk at `maxCurves`, making layer totals partial). Results now carry
  `depthCapped` when the walk hit the depth limit.
- `send_code_to_revit` Roslyn conflict guard: advisory preflight surfaces
  assembly-conflict warnings in the result envelope (`warnings`; also logged to
  `%TEMP%\mcp_compile_conflicts.log`), and bind-type failures (FileLoad/
  MissingMethod/TypeLoad/BadImageFormat) are classified into an explicit
  `"Compile subsystem unavailable — Do NOT retry"` error. The server tool turns
  that into a stop signal for agents.

### Fixed

- Resolver hook (`CommandSetLoader`) no longer returns name-matched,
  version-mismatched assemblies for versioned requests (CLR does not reliably
  discard them — they would poison other add-ins' late resolutions). Name-match
  fallback now applies only to simple-name (version-less) requests.
- First-run prompt logic counted plugin built-ins as loaded commands, so the
  "enable commands in Settings" prompt never showed; built-ins are now excluded
  from the check.
- Removed three empty placeholder tool files (`modify_element.ts`,
  `search_modules.ts`, `use_module.ts`) that produced register-time warnings.

## [1.1.8] - 2026-09-24

### Fixed

- Installer: `ReplaceNpxServerEntry` could corrupt AI-client configs with an
  orphaned key prefix; added a pre-save JSON sanity guard + logging and a
  15-assertion harness (`installer/test-client-config-logic.ps1`) (`6aad2e5`).

## [1.1.7] - 2026-09-24

### Added

- `reload_command_set` built-in plugin command + MCP tool: live-reload of
  command set DLLs after a build, without restarting Revit. Command set
  assemblies are byte-loaded (SHA-256 hash cached) so files on disk are never
  locked by Revit; `RevitMCPCommandSet.dll` stays LoadFrom-resident (Roslyn
  sibling probing) and needs a Revit restart to refresh (`f3d6ea2`, `88da0ab`).
- DWG poche wall extraction quality series (scorecard F1 0.78 → 0.85):
  pocket-door slot/strip culling, `MergeGapFt` sweeps (→ 3.0) with
  join-failure retry (`DisallowWallJoinAtEnd`), post-merge fragment/band/stub
  dedup, end-extension + junction-evidence bridging, even-odd hatch-hole
  containment + face-level run pairing (kills phantom walls across cavities)
  (`fdba0e5`, `13c328f`, `389545c`, `9138de6`, `5c1ea64`, `a0ede80`,
  `5174e67`, `0d1c07a`, `1dc35e0`).
- Pure geometry core (`dwg-commandset/Geometry`) with behavior-locked TUnit
  test suite; wall scorecard scorer (`scripts/score-walls.ps1`) + golden-target
  fixtures (`05b738b`, `0e3bb63`, `347cf96`, `57facee`).
- AssemblyResolve hook: probe command-set directories for byte-loaded
  assemblies, exact-version preference, `legacy\` subfolder for exact-identity
  older deps, resolver debug trace (`db2162a`, `6d3a0da`, `41fb29c`).
- `commandRegistry.json` seed template (38 commands, all enabled) (`d6674f4`).

### Changed

- Per-wall `SubTransaction` in the poche build loop — one un-buildable wall no
  longer rolls back the whole batch (`0203a67`); per-wall transactions with
  forced-modal handling off + app-level `FailuresProcessing` delegate that
  suppresses error modals (`37cc705`, `4c77137`); per-stage stopwatch timings,
  per-pair build-failure capture, and `revitFailureLog` in the response
  (`3365cbf`, `13c328f`).

### Fixed

- Doubled backslashes shown in AI-client captions (Inno Pascal does not treat
  backslash as an escape) (`dab7229`).

## [1.1.6] - 2026-09-23

### Changed

- Scrubbed and translated all Chinese comments and user-facing strings to
  English across commandset, plugin, and server; locale-dependent
  parameter/type-name adaptors left untouched (`5f4a799`, `81218be`, `efb4d5e`).

## [1.1.5] - 2026-09-22

### Added

- `send_code_to_revit` execution-contract tool guidance, snippet-relative
  1-based compile-error line numbers, and an explicit failure envelope
  (`Code failed to execute.`) instead of a success envelope (`bb2bfbb`).

## [1.1.4] - 2026-09-16

### Added

- Installer bundles a portable Node runtime + stdio shim; all AI-client entries
  (including AnythingLLM) run via `cmd /c` shim — no system Node required on
  target machines (`1736244`).
- Registry self-heal at startup, name-drift diagnostics, and lossless Settings
  Save (`9efad63` via `d77f5cf`).
- Live state indicator on the Revit MCP Switch button with modeless toast
  (`1698994` via `bc86728`).

## [1.1.3] - 2026-09-16

### Added

- Release pipeline: standalone command-set zips + bundled server zip asset
  attached to releases; extra command sets (dwg/offaxis) build for Revit
  2024–2026 only (2024+ APIs) (`7c14691`, `d385e6d`).

### Fixed

- Installer `SkipPluginBuild` path no longer skips staging the Server
  directory (`e3ee942` via `172d8f5`).

## [1.1.2] - 2026-09-04

### Added

- AnythingLLM client configuration in the installer (`3689ce3`), alongside
  Claude Desktop, Cursor, and opencode.
- Geometry tuning for `create_walls_from_dwg_poche`: `MergeGapFt` 0.5 → 0.8
  (`dbf18eb`), `minWallLengthFt` default 3.5 → 2.0 (`383fd70`),
  `maxWallThicknessFt` relaxed to 5ft default, JambRatio gate disabled (`d2c0039`).
- Pure 2D geometry core (`dwg-commandset/Geometry/PocheGeometryCore.cs`) extracted
  from Revit API code, with behavior-locked unit tests (`tests/dwg-geometry`,
  `05b738b`) and a `WallComparator` target-layout scorer (`0e3bb63`).

### Fixed

- `build-installer.ps1 -SkipPluginBuild`: staged `Server` directory size cast to
  int failed on large trees; now `TryParse`-gated (`e3ee942`).
- Poche face pairing gated by hatch-fill containment, eliminating ghost walls in
  open areas (`619b2f1`).

## [1.1.1] - 2026-08

### Added

- Inno Setup installer bundles the compiled MCP server and configures AI clients
  to point at it instead of `npx` (`5d59063`).
- CI release build uses Node 22 (`8bff8f9`, `79fd6a1`).

## [1.1.0] - 2026-08

### Added

- **Off-Axis toolkit** (`offaxis-commandset/`): 10 compiled MCP commands for
  detecting and snapping near-axis model geometry
  (`detect_off_axis_hybrid`, `detect_off_axis_lines`, `detect_spacing_elements`,
  `fix_off_axis_walls_and_beams`, `fix_off_axis_grids`,
  `fix_off_axis_reference_planes`, `fix_off_axis_sketches`,
  `fix_off_axis_inplace`, `fix_off_axis_model_lines`, `fix_spacing_elements`).
- **DWG command set** (`dwg-commandset/`): `create_walls_from_dwg_layer`,
  `create_grids_from_dwg_layer`, `create_model_lines_from_dwg_layer`,
  `create_walls_from_dwg_poche` — generate Revit elements from imported/linked
  DWG linework and hatch fills.
- Inno Setup-based Windows installer (`installer/`) that installs the add-in,
  command sets, bundled MCP server, and configures AI clients.

### Fixed

- Revit 2025/2026 compatibility: `ElementId.IntegerValue` (removed in 2025)
  swapped for `GetIntValue` across off-axis handlers (`14286eb`).
- Release workflow builds the installer for Revit 2024-2026 and no longer
  publishes the fork-broken npm package (`2d4effd`).

[Unreleased]: https://github.com/chris4d/mcp-servers-for-revit/compare/v1.4.0...HEAD
[1.4.0]: https://github.com/chris4d/mcp-servers-for-revit/compare/v1.3.2...v1.4.0
[1.3.2]: https://github.com/chris4d/mcp-servers-for-revit/compare/v1.3.1...v1.3.2
[1.3.1]: https://github.com/chris4d/mcp-servers-for-revit/compare/v1.3.0...v1.3.1
[1.3.0]: https://github.com/chris4d/mcp-servers-for-revit/compare/v1.2.2...v1.3.0
[1.2.2]: https://github.com/chris4d/mcp-servers-for-revit/compare/v1.2.1...v1.2.2
[1.2.1]: https://github.com/chris4d/mcp-servers-for-revit/compare/v1.1.9...v1.2.1
[1.1.9]: https://github.com/chris4d/mcp-servers-for-revit/compare/v1.1.8...v1.1.9
[1.1.2]: https://github.com/mcp-servers-for-revit/mcp-servers-for-revit/compare/v1.1.1...v1.1.2
[1.1.1]: https://github.com/mcp-servers-for-revit/mcp-servers-for-revit/compare/v1.1.0...v1.1.1
[1.1.0]: https://github.com/mcp-servers-for-revit/mcp-servers-for-revit/compare/v1.0.0...v1.1.0
