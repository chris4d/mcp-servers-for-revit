# Roadmap

Ordered backlog for this fork. `AGENTS.md` keeps the durable architecture and the
hard-won implementation lessons; this file keeps *what is next*, so a doc change
to one does not drag the other along.

Conventions used here: **landed** means the code is in `main` and verified by
tests/build; **unreleased** means landed but not in a tagged release; a live-model
validation is always called out separately because it needs an explicit go-ahead
from the user (an open Revit session is in use).

---

## Status at a glance

| Item | State |
|---|---|
| v1.6.2 | Released (latest) |
| `PublishAddinFiles` cleanup | Landed (`26a62bd`) |
| Pass C — along-axis length quantization | Released (v1.3.0) |
| Sketch Command Set v1 | Released (v1.3.0) |
| `fix_spacing_elements` preview reporting | Deferred (below) |
| Out-of-process compile host | Deferred (design below) |

---

## Released

### v1.2.2

Re-release of v1.2.1 for the SMS-Toolkit suite alignment (same plugin/server
behavior; refreshed version metadata and release assets). Preceding cycle
delivered: DWG walk caps, Roslyn conflict guards, dynamic tool advertisement,
first-run prompt fix, OpenCode 2 installer/config support, suite alignment.

---

## Landed and released — validation detail

### Pass C — along-axis wall-length quantization

`detect_length_elements` + `fix_length_elements` in `OffAxisCommandSet`, sharing
one planner (`LengthQuantizer`) so the audit and the mutation cannot disagree.

**Live-validated on 1130 Willoughby** (158 walls, 21 grids):

- Detector: 13 candidates, 6 already on lattice, 117 both-ends-connected,
  2 off-axis (the deliberate 11.68° splayed pair, correctly refused).
- Fixer, 6-wall batch with `datum=grid`: all six landed with a **0.00000**
  residual against grid 1 / grid A measured independently, retained end moved
  **0.00000**, lengths became exact 0.25" multiples (158.5, 258.75, 274.0,
  1230.0, 133.25, 25.5). One pass each.
- Idempotent: re-running reports all six `ALREADY-ON-LATTICE`, delta 0.
- `datum=fixedEnd` behaved as designed on the two dirty-length walls:
  `20035544` → `AlreadyOk` (its length was already 963.000"), `19992053` →
  `SKIP:join-constraint` (body-joined to floor `19894157`).
- Whole-model audit at validation: 53 of 158 lengths off-lattice, 35 of those on
  both-ends-joined walls, max residual 0.1075".

**Re-audited 2 Dec 2026** (the model had been edited since; 166 walls): 143
lengths on lattice, **15 off**, 8 not measured (curtain/stacked, arcs, off-axis).
The dirty lengths cluster at shared corners and come in equal-and-opposite pairs
that sum to a clean number — the fingerprint of one off-lattice corner:

| Corner (X, Y in) | Walls | Lengths (in) | Residuals (in) | Sum |
|---|---|---|---|---|
| 1539.000, 1906.70931 | `19991103` + `20091780` | 144.7093 + 259.0407 | −0.0407 / +0.0407 | 403.75 |
| 2412.000, 2057.7079 | `19991967` + `20087019` | 8.7921 + 51.2079 | +0.0421 / −0.0421 | 60.00 |
| 3399.000, 1869.2096 | `19945290` + `20046397` | 309.2096 + 572.2904 | −0.0404 / +0.0404 | 881.50 |

Moving the corner to the lattice cleans both walls; Pass C cannot, because
neither end is free. The 1539 / 1906.70931 corner is shared by a third wall —
the 12" `19991381`, which butts into the 30" `19991103`'s end face — and that
butt is classed *free* (parallel neighbours are rejected as T-joins), so the
fixer offers to move `19991381` by +0.0407" and would open a 1 mm gap. Fix
corners as a unit.

**After the 2 Dec remediation** (corners moved to the faces they meet, one duplicate
deleted, one wall merged with its opening): 154 of 164 lengths on lattice. The two
remaining are the deliberate 11.68° splay (`19984389`, `19984623`) and were left
alone on purpose.

Remaining before release:

- **Parallel-butt ends.** `WallEndAnalyzer` rejects parallel neighbours as
  T-joins, which is right for a wall sliding along a parallel face, but it also
  rejects a true butt: a wall whose end plane coincides with the end of a
  parallel wall and whose body sits inside that wall's thickness band. On 1130
  Willoughby that is `19991381` (12") against `19991103` (30"), both ending at
  Y = 1906.70931. Add the case (parallel neighbour, segment end within
  tolerance, point inside its thickness band) so the fixer stops offering a move
  that opens the joint.

- **Beams.** `OST_StructuralFraming` shares the `LocationCurve`+`Line` shape; the
  blocker is that beam ends usually land on columns or other beams, so
  `WallEndAnalyzer` would need a framing/analytical-model connection test before
  enabling.
- **`fix_spacing_elements` datum retrofit.** Point Pass B at `GridDatumResolver`
  (parallel family instead of the perpendicular one Pass C needs) and apply one
  phase per family, plus grouped coincident deltas. Findings priorities 1–2; the
  resolver is already written for it.
- **Join pre-identification.** `ClassifyRollback` already maps Revit's *"Can't
  keep elements joined"* to `SKIP:join-constraint`, but only after opening a
  transaction. Pre-identifying these (`JoinGeometryUtils.GetJoinedElements` + a
  non-line joined element whose plan bbox contains the moving end) would skip
  them up front. Pre-skipping trades coverage for clarity — decide which way.
- **`datum=origin`** is implemented but untested (it would shift every wall by
  the grid offset, a much larger change than the validation batch warranted).

### Sketch Command Set v1

`align_sketch_to_walls` for floors, with the adapter/target-source split in
place. Verified by 20 geometry tests and a clean `Release R24` build.

**Live-validated on the 272-floor production model.** Preview across 105 eligible
floors: 18 with matches (66 lines that would move), 52 already aligned, 35 with
no wall reaching them (site paving). Write verified on ENTRY LEVEL floor
`10814675`: 3 edges at 0.5" / 0.5" / 0.4977" moved onto their faces in one
transaction — `ALIGNED`, closure gap 0, and an independent face re-measurement
(no command-set code) put all four lines at 0.00000". Interior floors were all
dimension-constrained and correctly skipped.

Three bugs the live run caught and fixed:

- **Dimension references.** The inherited check tested the *host element id*, so
  30 safe floors were skipped and 51 floors with dimensioned **sketch curves**
  were wrongly allowed. Now tests the ids of the sketch's own `ModelCurve`
  carriers.
- **Wall reach.** The filter used sketch-plane Z, but a floor's sketch plane can
  sit far from its slab (Z=0 for a Z=63 ft slab). Now tests interval overlap
  against the host's bounding box. Floors with matches 12 → 18, lines that would
  move 47 → 66.
- **Already-aligned before ambiguous.** A 0.001" edge between two thin-wall faces
  reported `Ambiguous`. Ordering fixed.

**Model-wide application validated (4 Dec 2026).** Applied to all 17 floors the
full sweep flagged (62 lines, 1 LargeFix) on the 272-floor model, in batches of
three. Independent re-measurement of all 17 floors afterwards: every targeted
line at **0.000000"** from its wall face, closure gap 0, curves exactly on the
sketch plane. A final full sweep reports 0 previews and 0 lines across 272
floors, so the operation is idempotent.

Two defects surfaced only because this was a *multi-floor* run:

- **Lazy collector across a commit.** `CollectCandidates` returned a lazy
  `Concat` of three `FilteredElementCollector`s, so the second host threw
  *"The iterator cannot proceed due to changes made to the Element table"*.
  Fixed by materializing with `ToList()`.
- **Timeout is not a cancel.** An 11-floor call exceeded the client timeout and
  kept committing inside Revit; retrying against the still-running handler
  produced the same iterator error. Batch 3–4 hosts per call, and never retry
  until the document is idle.

Remaining after v1.3.0:

- **One transaction per host, so a model-wide run is one undo step per floor**
  (17 presses here). Worth offering a single-transaction batch mode.
- **Ceiling / FootPrintRoof adapters.** Same code path; the plane-local core
  already handles sloped roof planes (proven by the rotated-frame test). Write
  them, keep `categories` gated to `Floor`, enable after floors pass live.
- **Arc-bearing loops.** Ray-ray closure assumes lines; a curved sketch edge
  currently skips its whole loop. Arc handling = translate the arc along its
  chord normal and re-close against line neighbours.
- **More target sources.** Grids, reference planes and model lines each reduce to
  `TargetLine`, so each is one class behind `WallFaceCache`'s interface.

---

## Deferred

### Out-of-process compile host

Deferred in the v1.2 cycle. Design captured so it can be picked up cold.

- **Motivation**: removes the ~591 MB Roslyn compile residency from Revit's
  process; kills the toggle-time `API_ERROR` journal noise (the Roslyn chain
  leaves the addin folder → nothing for Revit's static checker to flag) and the
  whole binding-conflict class; compile-path crashes/hangs (Roslyn OOM, parser
  blowups) take down the host instead of Revit; compile can move off Revit's UI
  thread (run on the WebSocket dispatch thread *before* raising the ExternalEvent
  — the 60s wait then wraps only execution).
- **Shape**: new `compile-host/` project, `RevitMCPCompileHost.exe`, **net48**
  framework-dependent (proven Roslyn-on-net48 combo, no runtime bloat, works for
  Revit 2020–2026 since it's outside Revit). JSON-stdio protocol:
  `{protocolVersion, source, referencePaths[]}` → `{ok, assemblyB64,
  diagnostics[{line,severity,message}]}`. **Host owns the wrapper template + the
  13-line diagnostic remap** (the 1-based snippet-line contract survives
  verbatim). Plugin sends `AppDomain.CurrentDomain.GetAssemblies()` file paths as
  the reference set (this preserves the hidden capability: snippets compile
  against *everything loaded in Revit*, other add-ins included — current code is
  file-based metadata anyway, so fidelity is identical).
- **Plugin side**: `CompileHostClient` (connect-or-spawn, timeout + kill-tree,
  stderr → `%TEMP%` log); `ExecuteCodeCommand` compiles before
  `RaiseAndWaitForCompletion`; handler keeps `Assembly.Load(bytes)` + invoke +
  transaction + `ExecutionResultInfo` shape. Remove the Roslyn PackageReference +
  conflict preflight from the commandset; repurpose `ClassifyCompileFailure` for
  snippet-*runtime* bind failures (today those are misattributed to the compile
  chain). **No in-process fallback** (it would resurrect the noise/conflict
  class); missing-host error = "re-run installer", not "restart Revit".
- **Packaging**: installer stages one `{app}\CompileHost\` folder for all Revit
  years; commandset folder goes clean. Watch for manual-DLL-drop skew (plugin
  updated via "Open CommandSet Folder", host stale) → `protocolVersion` in the
  handshake.
- **Open decisions when picked up**: daemon-with-idle-exit vs spawn-per-request
  (daemon = no latency regression vs warm in-process; spawn = simplest); fold
  `RevitMCPCommandSet.dll` byte-load unlock (hot-reload via `reload_command_set`)
  into scope or not; whether host emits PDBs (today `Emit` has none, so snippet
  runtime stacks lack source lines — free upgrade opportunity).
- **Steelman for keeping the status quo** (why this was deferred): the
  investigated crash was native geometry (already fixed by the walk caps), not
  compile; the v1.1.9 guards make the residual binding race loud and safe; the
  "compile against everything loaded" feature needs IPC marshaling; and a small
  fork's maintenance surface (protocol, lifecycle, orphans, AV heuristics on a
  self-spawning compiler exe, two logs to correlate) is permanent.
  `send_code_to_revit` is a convenience tool behind ~35 purpose-built ones.

### `fix_spacing_elements` preview reporting

Found during the v1.6.2 live re-test on Emerald Bay; deferred by the user, not a
model-risk bug. `previewOnly` returns at
`FixSpacingElementsEventHandler.cs:198-211`, *before* the tie/rounding block at
217-230, so two things are wrong in preview mode only:

- **`Ambiguous` is always 0.** `ambiguousCnt` is incremented only at line 219,
  which preview never reaches, so a preview run reports `"Ambiguous": 0` while
  its own log entries carry `Ambiguous: true`.
- **`rounding=lower|upper` previews identically to `nearest`.** No
  `DeltaInIfApplied` is emitted, so preview cannot predict the move the commit
  path will make. Measured: wall `2566498` (a 0.1243" tie on grid 7) previews
  the same under every policy, then `rounding=upper` actually moved it
  **−0.1257"** (−X — the documented canonical-normal direction, not +X) and
  landed it on the lattice in 2 passes with `DeltaInAfter` 0. Restored
  afterwards; all six test walls byte-identical and the detector counts back to
  baseline.

Default `nearest` preview is correct and complete — it rightly reports that a
tie will not move, which is the common case. Fix: resolve `SnapAlong` with the
requested policy inside the preview branch, emit `DeltaInIfApplied`, and
increment `ambiguousCnt` when the tie survives. Reporting only.

---

## Recently completed (context for the next cycle)

- **`PublishAddinFiles` cleanup** (`26a62bd`). The three command-set csprojs had
  it `true`, inherited from the upstream core set, which published orphan DLL
  folders into `%APPDATA%\Autodesk\Revit\Addins\<year>\` on every build — 19
  folders, ~370 MB, none loadable because no `.addin` manifest is written for a
  command set. All four sets are now `false`; `DeployCommandSet` remains the real
  deployment path.
- **Reference-model drift.** On 1130 Willoughby, grid 1 now sits at
  **X = 127.03"** and grid A at **Y = 204.0591"**, not the X = 1524.3601" recorded
  in `revit-mcp-tool-findings.md` (20 Nov). Re-measure before comparing against
  those older residuals.
- **Pass C free-end and dimension gaps** (9 Dec 2026). `WallEndAnalyzer` now
  carries a Z interval per wall and column and requires overlap before an endpoint,
  T-join or column counts as connected, so a wall is no longer "connected" to one
  on another level. The three structural checks (pinned, in-group,
  dimension-constrained) moved into `StructurallyBlocked`, evaluated on the
  no-free-end path as well as after `ALREADY-ON-LATTICE`, so a wall that is both
  connected and dimensioned reports `dimension-constrained` rather than
  `both-ends-connected`; a 0" dimension to a sketch model line is caught by the
  same path. Verified on a 1,682-wall model: 1,882 coincident ends still read
  connected (0 mismatches), 5 plan-only ends now read free, and a 2-dimension wall
  connected at both ends reports `dimension-constrained`.
- **Curtain walls (opt-in), nested-wall gate, ties grow** (10 Dec 2026).
  `includeCurtainWalls` audits single-panel curtain walls (no internal grid lines);
  a gridded curtain wall reports `curtain-grid`, because moving an end reflows its
  panels and mullions. `child-of-parent:<id>` skips a wall used as a curtain panel
  or a stacked member, so only the top-most wall in a nesting tree is measured.
  Half-quantum ties now resolve to `grow` rather than depending on drawing
  direction. On 1130 Willoughby this exposes `20196287` (521.875" → 522.0") and
  leaves `20116138` (24 panels) alone; `20115774` stays connected because the 18"
  `20046397` runs from BASEMENT to PAVILION CEILING through its full height. That
  model has no nested walls, so `child-of-parent` is unexercised there.
