# RNest engine: handover

State on 2026-12-01, branch `rnest-rework`. What the engine is and how it is
called is in [README.md](README.md); the November review and rework plan with
its measurements is in [NEON.md](NEON.md). This file is what is done, what was
not checked, and what is left.

## State

- `rnest-sparrow.exe` packs a strip natively (`nest_engine::strip::nest_strip`),
  one call per try: no outer bisection over sheet lengths.
- `-s` diversifies, `--workers` bounds the thread pool, free rotation uses
  canonical angles (four sides, OBB, longest hull edges). Progress lines
  (`dens:`) are printed on each improvement.
- SheetNest races seeds for RNest as for Sparrow (`NestTries`; the old
  `if (UseRNestEngine) return 1;` is gone). Seeds start at 1.
- `cargo test --release --workspace`: 111 tests.

### Bounded by work, not by the clock (2026-12-01)

The 45 s wall-clock limit (`RNEST_TIME_LIMIT_MS`) is gone: on a busy PC the
same seed gave another layout. The strip search now counts work
(`nest-engine/src/work.rs`): pair tests, candidate points, and no-fit polygon
vertex pairs (×75, `NFP_WORK`). Parallel attempts report their own work and
the main flow charges the sum, and chunks have a fixed size (8), so the point
where the cap is reached is the same for any `--workers` and any load
(`strip::tests::a_spent_work_budget_gives_the_same_layout_on_any_number_of_threads`).
Default cap 4e9 (`RNEST_WORK`, `0` lifts it); the kit's largest job uses
0.93e9 (mixed113, 12 s at 8 threads). Medium jobs (120–170 parts, the kit
jobs repeated, where neither the ≥ 200 rows path nor the small-job limits
apply) use 0.45–2.4e9: arcs12-free ×10 2.36e9 in 30 s, mixed113 ×1.5 1.99e9 in
20 s, at 8 threads on the Ryzen 5600; none reaches the cap. Seed 1 gave the same layouts as
1bcb904 on all 16 kit jobs, at 1 and at 8 workers (unverified: compared with a
`cmpkit.sh` that dropped one-line JSON and so always said "same"; fixed 2026-12-01).

### Seeds that differ (2026-12-01)

Seeds 0 and 1 run as before. Seed s ≥ 2 starts reinsertion, mutations and
shrink-and-separate from the ((s − 1) mod 4)-th narrowest distinct layout of
the constructive phase, and returns its own layout only when it is narrower than
the best constructive one; at the same width it returns that one. Otherwise,
when the strip is longer than the sheet, an equally wide layout only changed
which parts fell off the end: on the door job (`PortaFixture`, seed offset 200)
a 1915 strip went off instead of a panel and did not fit on the second sheet,
15 of 16 placed. Kit seeds 1–8 were reported unchanged by this rule (128 of 128; unverified, same broken `cmpkit.sh`). On the kit, seeds 1–8 now give 2–6 different layouts on 9 of
16 jobs (before: 4 of 16), and the race finds narrower ones: arcs18 580.7
(seed 1: 591.0), mixed113 1242.7 (1245.7), mixed48 674.7 (675.7), free6 66.6
(69.3). Rectangle-like jobs (porta, test1, tiny*, cl30, arcs12) still converge
to one layout.

### Safety fixes after Qoder's review (2026-12-01)

- A part never goes on at an angle it does not allow. The fallback that added
  a 0° variant when no allowed angle fitted is gone; such a part is left off
  (`a_part_that_fits_only_at_a_forbidden_angle_is_left_off`).
- A Clipper error in `placements_too_close` counts as too close (it counted as
  clear).
- The final check drops the parts that overlap one laid before them deeper
  than the placement noise (1e-4, as the search and SheetNest allow), and says
  so on stderr; before, it only compacted, which removes no overlap. The strict
  `orig_layout_valid` it starts from also flags parts that merely touch: on
  arcs12-free ×10 it failed with 0 to 5e-3 mm² overlaps, all within the noise,
  and a first version that dropped on it left 8 of 120 parts off. The
  threshold is twice the noise: at once the noise, long slivers exactly 1e-4
  deep that the search lays on stoika measured over it in the last bits, and
  every seed left 1 to 5 of 68 parts off (1.1.102; found by `check.mjs`, since
  the kit comparison looked at widths only). Now all 128 kit answers (seeds
  1–8) pass `check.mjs` with every part on, widths unchanged.
- `final_<name>.json` is written to a side file and renamed into place.
- Shrink-and-separate no longer retries the same target for ever when a
  resolved step is no narrower.

App suite with this exe (2026-12-01): 562/571, the 7 Kolena / common-cut
failures of old RNest and two time limits under load (`CirclesFixture`,
`ShapedSheetFixture` round offcut; both pass alone). The same run with Sparrow:
570/571, `CirclesFixture` 10.2 s against 10 s, passes alone.

The host's `SparrowNestService.PickBest` now ranks tries with the same part
count and common-line length by the part area kept, before the extent, so a try
that leaves a large part off for a shorter extent no longer wins
(`PickBestPrefersMostPlacedThenCommonLineLengthThenPartAreaThenExtentThenDensityThenLowestSeed`).
It did not cause the door failure above, but is the same hazard for any engine.

Checked and not changed: the bounding-box NFP of last resort is wider than the
real one, so it is safe; C# sends unique ids and seeds from 1; the released
exe's hash differs from a fresh build because MSVC builds are not byte
reproducible (the layouts are identical).

### Edge failures fixed (2026-12-01, after the engine review)

- One height tolerance, `strip::HEIGHT_TOL` = 1e-6, for every strip-height
  check (`build_types`, `is_valid_strip_pos`, `try_place_variant`, rows,
  shrink). A part 5e-7 taller than the strip was kept by `build_types` (1e-6)
  but rejected by placement (1e-7): every attempt failed, exit 1, the host lost
  the sheet.
- `place_part_strip` passes: usual candidates; if they were thin (160+ parts
  placed) and found nothing, every no-fit edge with pocket crossings; then the
  point right of every placed box at y = 0. A later pass runs only when the one
  before placed no variant, so placements that worked are unchanged. 5 kinds ×
  35 twenty-gons nearly as tall as the strip: exit 1 → 175/175 in 0.4 s.
- No part fits: an empty answer. No complete attempt: the first sort order's
  parts, the rest left off (should not happen now).
- Kit seeds 1–2: 32/32 the same as before (fixed `cmpkit.sh`, which flags a
  real difference). Tests `a_part_within_the_height_tolerance_is_placed_and_a_taller_one_left_off`,
  `many_discs_as_tall_as_the_strip_all_go_on`.

## Not checked

- The J4125 (4 threads): work-bounded runs take about 3× the Ryzen's time.
- The C# side still reads `final_job.json` without looking at the exit code
  (all engines).

## Left

- `clip_factor` 10 in the non-convex fallback of `pair_valid_fast` and
  `part_penetration` is coarser than `Config.clipper_scale`; the final check
  now catches what it lets through.
- ≥ 200 parts: rows mode 1 without compaction was never measured against the
  full search.
- `cargo clippy -D warnings` and `cargo fmt --check` fail across the
  workspace.
- A native job format (holes, real stock, several sheets) so SheetNest could
  hand RNest the whole job: a large C# change, only worth it once RNest wins on
  quality.
