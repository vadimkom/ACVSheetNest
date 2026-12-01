# RNest engine

Our own nesting engine, written in Rust, shipped next to Sparrow as a second
engine the operator can pick in **Advanced Settings → Nesting engine**.

It lives here as a separate Cargo workspace. The C# solution does not compile
it; it only ships the built `rnest-sparrow.exe`, which speaks the command line
and the files of `sparrow.exe`.

For the original design notes see [HANDOVER.md](HANDOVER.md); for the November 2026 rework plan and benchmark results see [NEON.md](NEON.md).

## What it is for

Sparrow packs tighter on arbitrary irregular jobs, while RNest is fast, strictly deterministic per seed, and competitive on both shaped and rectangular runs. SheetNest keeps both engines and lets the operator choose.

Measured on `engine-kit` (`--max-iterations 300`, 0 overlaps on all runs; best across seeds 1–3 for `jobs/`, seed 1 for `stress/`):

| Job | Parts | Sparrow width | RNest width | Δ vs Sparrow | RNest vs old RNest | RNest, s |
|---|---|---|---|---|---|---|
| `porta` | 15 | 3995.0 | **3995.0** | **0.0 %** | −6.4 % | 0.05–0.06 |
| `stoika` | 68 | 2538.6 | **2503.9** | **−1.4 %** | −9.9 % | 8.38–9.56 |
| `stoika-free` | 34 | 1285.2 | **1355.8** | +5.5 % | −5.2 % | 6.82–9.06 |
| `test1` | 4 | 4027.5 | **4027.1** | **0.0 %** | 0.0 % | 0.49–0.51 |
| `arcs12-free` | 12 | 142.5 | **135.0** | **−5.2 %** | −7.7 % | 15.37 |
| `arcs12` | 12 | 146.3 | **146.4** | +0.1 % | +0.1 % | 1.45 |
| `arcs18` | 18 | 541.1 | **591.0** | +9.2 % | −2.5 % | 9.58 |
| `cl30` | 30 | 65.3 | **65.2** | **−0.2 %** | −0.8 % | 2.47 |
| `free6` | 6 | 74.7 | **69.3** | **−7.2 %** | −2.9 % | 0.28 |
| `l12` | 12 | 510.2 | **520.0** | +1.9 % | −11.1 % | 0.10 |
| `mixed113` | 113 | 1235.2 | **1245.7** | +0.9 % | −0.8 % | 13.56 |
| `mixed48` | 48 | 660.0 | **675.7** | +2.4 % | −0.9 % | 4.81 |
| `tiny15 / 25 / 50` | 15–50 | 11.4 / 17.6 / 35.5 | **10.3 / 16.8 / 33.5** | **−4.8…−9.3 %** | −6.0…−12.7 % | 1.11–1.57 |
| `two80` | 80 | 776.5 | **749.7** | **−3.4 %** | −5.9 % | 3.46 |
| `discs700` (Ø23 + Ø43, `H=1240`) | 700 | — | **503.5** (79.3 %) | — | >20 min → **0.08 s** | 0.08 |

The number is the length of strip used; shorter is better.

## Build

Needs Rust (rustup, stable toolchain, MSVC).

```
pwsh RNestEngine\build.ps1
```

This builds the release exe and copies it to `SparrowEngine\rnest-sparrow.exe`.
`DeepNestSharp.csproj` copies that file to the output folder when it exists, so
build the engine before the app. Without the file the app still works and uses
Sparrow whatever the setting says.

Tests: `cargo test --release --workspace` in `RNestEngine` (109 tests).

## How SheetNest calls it

Nothing in the call differs from Sparrow. `SparrowNestService.PackOneSheet`
writes `job.json`, starts the engine once per try in its own folder, and reads
`output/final_job.json`.

| | |
|---|---|
| Switch | `SparrowNestService.UseRNestEngine`, saved as `SessionState.NestEngine` (0 Sparrow, 1 RNest), per machine |
| Exe choice | `MainWindow.ResolveSparrowExe`: `SHEETNEST_SPARROW` wins, then `rnest-sparrow.exe` if chosen and present, then `sparrow.exe` |
| Tries | races seeds (`NestTries`, 3 by default) just like Sparrow; `-s` produces bitwise-deterministic results per seed and diversifies across seeds |
| Tests | the `SPARROW_EXE` variable of the CI fixtures can point at `rnest-sparrow.exe` |

### Command line

Both `--flag value` and `--flag=value` forms are supported:

```
rnest-sparrow -i <job.json> [--max-iterations N] [-s SEED] [--workers N] [...]
```

| Flag | What RNest does with it |
|---|---|
| `-i`, `--input` | the job file (`job.json`, UTF-8 with or without BOM) |
| `-s`, `--seed` | deterministic RNG seed; the same `-s` produces bitwise identical output, distinct seeds vary order/rotations/GLS |
| `--workers N` | bounds a local `rayon::ThreadPoolBuilder` to `N` threads (`1` runs strictly single-threaded) |
| `--max-iterations N` | search budget: `<= 150` Draft (fast single pass), `151..=400` Nest, `> 400` extended search and GLS passes |
| `-x`, `--shrink-step`, `--max-fails`, `--compress-share`, `--compress-step`, `--no-improve-limit`, `--strike-limit`, `-t`, `-e`, `-c` | accepted for Sparrow CLI compatibility and ignored |

Environment variables:
- `RNEST_WORK`: cap on search work (pair tests, candidate points and no-fit polygon vertex pairs, counted the same on any PC and any `--workers`); once spent, the search stops between steps and returns the best layout so far. Default 4e9 (no kit job reaches 1.1e9); `0` lifts it. There is no clock limit: the same job and seed give the same layout on an idle or a busy PC.
- `RNEST_WORK_LOG=1`: print the work a strip search used to stderr.
- `RNEST_SVG=1`: write `output/final_<name>.svg` beside `final_<name>.json` (off by default to save I/O in production).
- `RNEST_POPULATIONS`, `RNEST_GENERATIONS`, `RNEST_REFINE`: GA settings for multi-sheet `nest` calls.

### Job in (`job.json`, the jagua-rs strip-packing instance)

```json
{ "name": "job", "strip_height": 1240.0,
  "items": [ { "id": 0, "demand": 4,
               "allowed_orientations": [0.0, 90.0, 180.0, 270.0],
               "shape": { "type": "simple_polygon", "data": [[x, y], ...] } } ] }
```

- `shape.data` is the outline only, already grown by half the part spacing.
  Holes are not in the job.
- `allowed_orientations` absent means any angle in Sparrow. RNest derives canonical free angles (0°/90°/180°/270°, minimum-area OBB alignment, longest convex-hull edges, and a capped grid for low-vertex parts).

### Solution out (`output/final_<name>.json`)

```json
{ "name": "job", "strip_height": 1240.0,
  "solution": { "strip_width": 6302.2, "density": 0.90, "run_time_sec": 0.9,
    "layout": { "container_id": 0, "density": 0.90,
      "placed_items": [ { "item_id": 0,
        "transformation": { "rotation": 90.0, "translation": [x, y] } } ] } } }
```

A placed item is the job's outline rotated about the origin by `rotation`
degrees counter-clockwise, then moved by `translation`. SheetNest reads
`placed_items` and `layout.density` only. Streaming progress lines with
`dens: NN.N%` are flushed to `stdout` on each improvement; `output/final_<name>.svg`
is written when `RNEST_SVG=1`.

## How it works

### The adapter (`crates/nest-sparrow`)

`rnest-sparrow` parses `job.json`, creates a bounded Rayon thread pool when
`--workers` is passed, and invokes the native strip-packing API
`nest_engine::strip::nest_strip` **once** (no outer 2–14× sheet-length bisection).
Every contour is normalized to CCW, rotations at 0°/90°/180°/270° are exact, and
`verify_and_build_result` computes the exact translation from `rot_min` directly.

`rnest-make-job` builds a `job.json` from drawings, to run one job through both
engines:

```
rnest-make-job <out.json> <strip_height> <copies> <rot: 0|2|4|free> <drawing>...
```

### The engine (`crates/nest-engine`)

A port of the DeepNest/SVGnest line (`DeepNestLib.Core`), reworked for native
strip packing, convex geometry, and deterministic parallelism.

- **Exact geometry & conservative outer simplification.** Contours above 44
  vertices (`arcs*`) get a guaranteed outer approximation (`simplify_outer`,
  where `original ⊆ simplified`), preserving zero-overlap validity on original
  contours while cutting NFP vertex counts 10–25×.
- **NFPs & fast SAT collisions.** Orbiting NFP (`nest-nfp`) with convex-decomposition
  Minkowski NFP fallback (`nest-geom::convex` + `nest-clip`, `O(n+m)` per convex
  pair). Collision checks in the strip loop use pure-Rust AABB + convex SAT
  penetration instead of Clipper FFI calls.
- **Canonical NFP cache.** Variants get dense `ShapeId` keys; `StripNfpCache`
  computes canonical `(a <= b)` pairs once in deterministic order and caches
  oriented NFPs without re-cloning or re-hashing vertices.
- **Strip constructors & Shrink-and-Separate.** Runs a portfolio of deterministic
  and seeded orders/score modes, restricted axial/OBB attempts for free angles,
  180° interlocked pair/row tiling (`rows.rs`, with an early clean-grid path for
  `N >= 200`), vertical skyline for near-rectangles, local perturbations + reinsertion,
  and Shrink-and-Separate strip compression with sparse GLS (`shrink.rs`).
- **Deterministic.** Parallel chunks are merged in fixed index order; given
  `job.json` and `-s SEED`, output is bitwise identical across runs.

Not reachable through the Sparrow interface, but present in the engine: several
sheets and stock priority, offcuts of any shape with holes, parts already lying
on a sheet, mirrored copies, part priority, filling a sheet with one part in
rows (`fill_sheet`), bend lines carried through placement.

### The other crates

| Crate | What it holds |
|---|---|
| `nest-geom` | points, bounds, area, point-in-polygon, simplification |
| `nest-nfp` | orbiting no-fit polygon, rectangle special case |
| `nest-clip` | clipper2 wrapper: boolean operations, offset, Minkowski NFP |
| `nest-io` | DXF and CHF reading, DXF export, parametric shapes, bend lines (grey or red lines, layer 9, phantom linetypes) |
| `nest-engine` | the nest itself |
| `nest-sparrow` | `rnest-sparrow.exe` and `rnest-make-job.exe` |

## Where it came from

Copied on 2026-11-12 from `C:\src\rustnesting` (the Rust rewrite of SheetNest
with its own egui window). The window (`nest-app`) and the plain runner
(`nest-cli`) stayed there. This copy is the one to develop from now on: the C#
app is the main version.
