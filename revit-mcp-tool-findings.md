# Revit MCP Tool Findings — Off-Axis & Spacing Sweep

**Model:** 1130 Willoughby
**Session date:** 2026-11-20
**Plugin:** `revit-mcp` (COM backend)
**Purpose:** Feedback for MCP tool development. Records where the geometry-hygiene tools
worked, where they returned misleading results, and what to change.

---

## 1. TL;DR

| Tool | Verdict |
|---|---|
| `detect_off_axis_hybrid` | **Good.** Accurate, fast, correct fixable set. |
| `fix_off_axis_sketches` | **Good.** 28/28 curves corrected, no collateral damage. |
| `detect_off_axis_lines` | **Usable, narrow scope.** Misses sketch owners outside its category list; default 0.1° ceiling hides larger drift. |
| `detect_spacing_elements` | **False negative.** Reported `0 off-lattice` while 61 of 99 walls were >1/64" off the grid datum. |
| `fix_spacing_elements` | **Unsafe as implemented.** Per-wall lattice phase; split a coincident stacked pair; did not align to the grid datum. Reverted. |
| `send_code_to_revit` | **Works**, with several API-shape gotchas documented in §6. |

Net: the off-axis toolchain is production-ready. The spacing toolchain needs a datum model
before it can be trusted.

---

## 2. Model profile

| Metric | Value |
|---|---|
| Total elements | 85,687 |
| Types / Families | 2,166 / 269 |
| Views / Sheets | 697 / 158 |
| Walls | 104 |
| Grids | 21 |
| Floors | 5 |
| Ceilings / roof soffits | 1 |
| Reference planes | 165 |
| Model lines | 275 |
| Detail components + generic annotations | 3,890 |
| In-place extrusions / sweeps | 0 / 0 |
| Curtain grid lines | 0 |
| Warnings at start | 66 |

---

## 3. `detect_off_axis_hybrid` — working as intended

Result: `TotalWarnings 66`, `OffAxisWarnings 28`, `FixableCount 2`.

Two hosts, both at **exactly 0.0277°** — the same rotation, indicating a common CAD
source:

| Id | Reported category | Actual Revit category | Element | Sketch | Max predicted move |
|---|---|---|---|---|---|
| `19894157` | Floor | Floor | SMS FX Stone Paving 3" | 6 loops / 24 curves | 0.573" (`LargeFix: true`) |
| `19892869` | **Ceiling** | **Roof Soffits** | SMS CX Wood Board Soffit 2½" | 1 loop / 4 curves | 0.271" |

### Issues

**3.1 Category mislabel.** Element `19892869` is reported as `Category: "Ceiling"` but
`Element.Category.Name` returns `"Roof Soffits"`. It is a `Ceiling` class element with the
Roof Soffits category. The detector appears to report the .NET class rather than the
category. This matters when the user filters or reports by category.

**3.2 Predicted vs actual movement disagree ~2×.**

| Element | Detector prediction | Fixer `MovementIn` |
|---|---|---|
| `19894157` | 0.5727" | 0.2867" |
| `19892869` | 0.271" | 0.1642" |

Both fixes succeeded cleanly, so the fixer number is the trustworthy one. The detector's
`PredictedMovementIn` is apparently computed pre-closure and overstates. Reconcile, or
label it an upper bound.

**3.3 `LargeFix` flag is not stable.** `19894157` reported `LargeFix: true` in detection
and `LargeFix: false` in the fix log. If the flag gates user approval, it needs to be
consistent.

---

## 4. `fix_off_axis_sketches` — working as intended

```
TotalFixed: 2   TotalSkipped: 0   TotalFailed: 0
19894157  Floor   LinesFixed 24/24  MovementIn 0.2867
19892869  Ceiling LinesFixed  4/4   MovementIn 0.1642
```

Post-fix verification (independent):

- Off-axis warnings **28 → 0**
- Total warnings **66 → 38** (exactly the 28 removed; no new warnings)
- Floor: 6 loops / 24 curves preserved, area 712.42 SF, Z unchanged (−1.25 / −1.00)
- Soffit: 1 loop / 4 curves preserved, Z unchanged (10.00 / 10.21)
- No hosted elements, no groups, no design options on either host

No notes. This is the behaviour to preserve.

---

## 5. `detect_off_axis_lines` — narrow scope

Scanned at `minAngleDeg 0.001 / maxAngleDeg 0.1`:

```
Walls 0  Beams 0  Grids 0  Floors 1  Ceilings 1  Roofs 0
```

### Issues

**5.1 Scope excludes most sketch owners.** Widening the scan to 3° still only covers
walls, beams, grids, floors, ceilings, roofs. A separate sweep found **435 `FilledRegion`
elements** with off-axis sketch curves (detail filled/masking regions across 18 drafting
views). These are 2D graphics and mostly intentional, but the tool gives no visibility of
them at all. Recommend either extending coverage or emitting an explicit
"not audited" bucket with counts, so the absence of a finding is not read as cleanliness.

**5.2 Default 0.1° ceiling hides real drift.** The default window stops at 0.1°. Walls at
11.68° were only visible after manually widening to 3°. Consider reporting a
**histogram of all deviations** regardless of threshold, so the operator sees the shape of
the distribution rather than only pass/fail inside an arbitrary band.

---

## 6. `detect_spacing_elements` — false negative (primary finding)

### Result

```
GridDirectionBins        : 2
TotalMovableAudited      : 91
TotalOffLatticeFound     : 0
Targets                  : []
```

### Independent measurement against grid `4066357` ("1")

| Threshold | Walls off (of 99 axis-aligned) |
|---|---|
| > 1/64" | **61** |
| > 1/32" | 51 |
| > 1/16" | **29** |

Worst case 1.396". Residuals cluster into families — 0.000 (12 walls), **0.038 (12)**,
0.012 (11), 0.102 (5), −0.098 (3), 0.046 (3), 0.024 (3) — i.e. several groups placed from
different datums.

### Root cause

The detector builds its lattice from **wall-to-wall perpendicular offsets**, not from the
grids. A cluster that is internally consistent but uniformly offset from the grid reads as
"clean". Concrete case:

- `19991103` at 4.0377" from grid 1
- `19991381` at 6.0377", `19948760` at 8.0377", `19991821` at 15.0377"

Every wall in that cluster shares `+0.0377` with exact 2.000" increments. Internally
perfect, uniformly off the grid — and the tool reports nothing.

### Recommended change

Add an explicit **datum** to the tool: `datum: "grid1" | "gridA" | elementId | "origin"`,
defaulting to grids 1/A per SMS standard. Report **absolute** residual per element as well
as relative spacing. Keep the relative metric as a secondary output.

---

## 7. `fix_spacing_elements` — unsafe as implemented (primary finding)

### Observed behaviour, batch of 12

```
Checked 12   Fixed 11   AlreadyOk 0   Skipped 1   Failed 0
Skipped: 19989078 -> "dim-constrained"
```

### Defect A — no global lattice phase

After the tool reported `DeltaInAfter: 0` (i.e. "on lattice") for every wall, measured
against grid 1 the walls sat at:

```
-0.0014   +0.0003   +0.0009   +0.0298   +0.0811
```

Scattered. The tool snapped each wall to a lattice phase derived from its own neighbours,
not to a common datum. Every wall believes it is quantized; the model as a whole is not.

Also note the tool's `DeltaInBefore` disagrees with the grid-1 residual for the same
element (e.g. `19992156`: tool −0.0444", grid-1 −0.1245"), confirming a different datum.

### Defect B — splits coincident / stacked walls

`19988558` and `19988743` were **exactly coincident** at 1629.3453" — the same wall line
on BASEMENT and MAIN LEVEL. The tool moved them by different amounts:

| Id | Before | After | Delta |
|---|---|---|---|
| `19988558` | 1629.3453 | 1629.4596 | +0.1143 |
| `19988743` | 1629.3453 | 1629.2904 | +0.0549 |

Result: **0.169" apart**, breaking vertical alignment between floors. This is a
regression the operator would not notice until documentation.

### Defect C — over-conservative skip

`19989078` was refused as `dim-constrained`. A direct `ElementTransformUtils.MoveElement`
of the same element by −0.1201" succeeded without error. Either the constraint detection
is too broad, or the direct move silently altered a dimension — worth investigating,
because the tool gives no way to tell which.

### Recommended change

1. Derive **one** lattice phase from the chosen datum; apply it to every element.
2. **Group by position before moving.** All walls sharing a perpendicular coordinate
   should receive the same delta, so stacked/coincident walls stay coincident.
3. Expose `previewOnly` in the schema (the response already carries a `PreviewOnly` field,
   suggesting it exists internally).
4. Return the datum used, the phase, and per-element signed delta in inches.
5. Distinguish "skipped: pinned", "skipped: in group", "skipped: dimension-constrained"
   in the response — currently only the last is surfaced.

### Deterministic replacement that worked

For each wall: `move = −((pos − datum) mod 0.25")`, applied as a translation along the
perpendicular axis, with pinned and grouped elements skipped.

```
Before: 61 walls >1/64" off grid 1
After :  5 walls >1/64" off grid 1  (all pinned, all in group 6428406)
Moved : 55    Failed: 0    Max move: 0.1245"
Warnings: 38 -> 38 (unchanged)
Coincident pairs: 14 -> 14 preserved
```

Cited pair `19991103` / `19991535` ended at exactly **22.0000"** spacing, both walls
keeping their 40.9914" length. 34 walls settled 0.0001–0.0134" off as join-drag residue,
all inside 1/64".

### Revert procedure (useful for any tool that mutates geometry)

Every mutation in this run was captured as `(id, axis, beforeIn)` before the call, and
reverted by translating by `before − current`. Verified to **0.000000"** drift on all 11
elements. Recommend the tools emit a machine-readable undo record on every mutation.

---

## 8. `send_code_to_revit` — API gotchas encountered

Not defects, but each cost a compile round-trip. Worth adding to the tool's contract docs
or a snippets library.

| # | Symptom | Correct form |
|---|---|---|
| 1 | `WorksetId != ElementId` comparison error | `e.WorksetId != WorksetId.InvalidWorksetId`, then `document.GetWorksetTable().GetWorkset(e.WorksetId)` |
| 2 | `FailureMessage.Description` does not exist | `w.GetDescriptionText()` |
| 3 | `Ceiling.GetSketchId()` does not exist | find `Sketch` where `Sketch.OwnerId == ceiling.Id` |
| 4 | `CurveArrArray` has no LINQ | `sk.Profile.Size` + `sk.Profile.get_Item(i).Size` |
| 5 | `Options.GetGeometryOptions()` does not exist | `new Options()` |
| 6 | `View.GetViewRange()` does not exist | cast to `ViewPlan` first |
| 7 | `Level.Curve` does not exist | `(Level.Location as LocationCurve)?.Curve` |
| 8 | Mixed anonymous types in a `Select` fail inference | build `Dictionary<string,object>` or a single shaped type |
| 9 | `Math.Round` on `double` in feet vs inches silently mixes units | convert to inches explicitly before quantizing |

**Elevation trap worth calling out separately:** `Level.Elevation` returns the **shared**
elevation, while `Level.ProjectElevation` returns the internal one. In this model levels
read 7900–7958 ft while geometry sits at −30 to 0 ft — a 7,936 ft gap that looks like a
catastrophic defect until you realise `ProjectElevation` is −1.0. Any tool doing
elevation sanity checks must use `ProjectElevation`.

---

## 9. Analyst-side notes (not tool defects)

Recorded so the numbers above can be trusted.

1. An early probe classified walls at 180° as "non-axis-aligned" and produced a false
   alarm of "22 rotated walls". Corrected: 54 @ 90°, 28 @ 0°, 20 @ 180°, and only 2 walls
   at ±11.68° (a deliberate mirrored 2'-0" splayed pair, `19984657` / `19984817`).
2. "Residual from the **nearest** grid" is the wrong metric. Because grid 1 sits at
   1524.3601" and the grids are internally perfect, measuring to the nearest grid produces
   meaningless residuals. Grid **1** (and **A**) must be used as the single datum.
3. A whole-model "uniform distribution modulo the quantum" statistic masked the
   per-cluster structure. Per-wall residuals against a fixed datum are the only reliable
   view.

---

## 10. Positive observations to preserve

- `detect_off_axis_hybrid` correctly separated "fixable" from "unsupported" and returned
  geometry with per-segment predicted movement.
- `fix_off_axis_sketches` preserved loop count, area, and elevation on both hosts, and
  introduced zero new warnings.
- Both tools returned structured JSON with per-element logs — good for automation.
- `detect_spacing_elements` correctly identified 2 grid direction bins on a model whose
  grids are perfectly orthogonal.

---

## 11. Priority list

| # | Priority | Change |
|---|---|---|
| 1 | High | `fix_spacing_elements`: single global lattice phase from a chosen datum |
| 2 | High | `fix_spacing_elements`: group coincident/stacked walls, apply identical delta |
| 3 | High | `detect_spacing_elements`: add `datum` parameter; report absolute residuals |
| 4 | Medium | Both spacing tools: emit undo records / accept `previewOnly` |
| 5 | Medium | `detect_off_axis_hybrid`: report `Element.Category`, not the .NET class |
| 6 | Medium | `detect_off_axis_hybrid`: reconcile predicted vs actual movement; stabilise `LargeFix` |
| 7 | Low | `detect_off_axis_lines`: emit an explicit "not audited" bucket with counts |
| 8 | Low | `fix_spacing_elements`: surface skip reasons (pinned / grouped / dim-constrained) |

---

## 12. Reference data

### Grid spacing (exact, inches)

```
1->2  284.00    5->6  222.00    9->10  294.00
2->3  106.00    6->7  100.00   10->11  278.00
3->4  480.00    7->8  224.00
4->5  180.00    8->9  270.00
```

Grids are internally perfect. Grid 1 at X = **1524.3601"**, grid A at Y = **2448.7093"**.
The datum itself is offset 0.3601" from a whole inch — worth understanding before any
future quantization run, since it is the origin of the "model is off-lattice" impression.

### Wall residual families vs grid 1 (pre-fix)

```
0.000  12 walls
0.038  12
0.012  11
0.102   5
-0.098  3
0.046   3
0.024   3
0.103   3
```

Multiple families indicate content placed from different datums or separate CAD imports.

### Deliberately non-orthogonal content (do not "fix")

- `19984657` / `19984817` — 2'-0" basement walls at ±11.68°, mirrored splay
- 67 detail components rotated 0.5968° / 1.1791° — 1/8" and 1/4" per foot slope following
- 435 filled regions with off-axis sketch curves, including 20.18° = the project's
  true-north rotation
