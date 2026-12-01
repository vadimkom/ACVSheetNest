//! Constructive row/column tiling with 180-degree interlocked pairs ("herringbone")
//! and fast vertical-skyline packing for near-rectangular jobs.

use crate::strip::{
    compact_strip, is_valid_strip_pos, pair_valid_fast, place_part_strip, strip_width_of, HEIGHT_TOL,
    PlacedPart, ScoreMode, StripNfpCache, StripPartType,
};
use crate::work::Budget;

#[derive(Clone)]
struct PairUnit {
    vi_a: usize,
    vi_b: usize,
    a_off: (f64, f64),
    b_off: (f64, f64),
    w: f64,
    h: f64,
}

#[derive(Clone)]
enum Motif {
    Single {
        vi: usize,
        step_x: f64,
        step_y: f64,
        shift_y: f64,
        eff_w: f64,
    },
    Pair {
        pair: PairUnit,
        step_x: f64,
        step_y: f64,
        shift_y: f64,
        eff_w: f64,
    },
}

impl Motif {
    fn eff_w(&self) -> f64 {
        match *self {
            Motif::Single { eff_w, .. } | Motif::Pair { eff_w, .. } => eff_w,
        }
    }
}

fn find_pairs_for_type(
    pt: &StripPartType,
    strip_height: f64,
    cache: &StripNfpCache,
) -> Vec<PairUnit> {
    if pt.demand < 2 {
        return Vec::new();
    }
    let mut out = Vec::new();
    for (vi_a, va) in pt.variants.iter().enumerate() {
        let target_b = (va.rotation + 180.0).rem_euclid(360.0);
        let vi_b = pt
            .variants
            .iter()
            .enumerate()
            .min_by(|(_, b1), (_, b2)| {
                let d1 = (b1.rotation - target_b).rem_euclid(360.0);
                let d1 = d1.min(360.0 - d1);
                let d2 = (b2.rotation - target_b).rem_euclid(360.0);
                let d2 = d2.min(360.0 - d2);
                d1.total_cmp(&d2)
            })
            .filter(|(_, vb)| {
                let d = (vb.rotation - target_b).rem_euclid(360.0);
                d.min(360.0 - d) <= 2.0
            })
            .map(|(idx, _)| idx);
        let Some(vi_b) = vi_b else { continue };
        let vb = &pt.variants[vi_b];
        let nfps = cache.get(va.shape_id, vb.shape_id);

        let mut best_area: Option<(f64, PairUnit)> = None;
        let mut best_narrow: Option<(f64, PairUnit)> = None;
        for nfp in nfps.iter() {
            let n = nfp.points.len();
            for k in 0..n {
                let p = nfp.points[k];
                let q = nfp.points[(k + 1) % n];
                for (dx, dy) in [(p.x, p.y), (0.5 * (p.x + q.x), 0.5 * (p.y + q.y))] {
                    let min_x = 0.0f64.min(dx);
                    let min_y = 0.0f64.min(dy);
                    let max_x = va.w.max(dx + vb.w);
                    let max_y = va.h.max(dy + vb.h);
                    let pw = max_x - min_x;
                    let ph = max_y - min_y;
                    if ph > strip_height + HEIGHT_TOL {
                        continue;
                    }
                    if !pair_valid_fast(va, 0.0, 0.0, vb, dx, dy) {
                        continue;
                    }
                    let unit = PairUnit {
                        vi_a,
                        vi_b,
                        a_off: (-min_x, -min_y),
                        b_off: (dx - min_x, dy - min_y),
                        w: pw,
                        h: ph,
                    };
                    let area = pw * ph;
                    if best_area.as_ref().is_none_or(|b| area < b.0 - 1e-6) {
                        best_area = Some((area, unit.clone()));
                    }
                    if pw <= va.w * 1.12
                        && best_narrow
                            .as_ref()
                            .is_none_or(|b| area < b.0 - 1e-6)
                    {
                        best_narrow = Some((area, unit));
                    }
                }
            }
        }
        if let Some((_, u)) = best_area {
            out.push(u);
        }
        if let Some((_, u)) = best_narrow {
            if !out.iter().any(|e| {
                e.vi_a == u.vi_a
                    && (e.w - u.w).abs() < 1e-2
                    && (e.h - u.h).abs() < 1e-2
            }) {
                out.push(u);
            }
        }
    }
    out
}

fn pair_clear(pt: &StripPartType, pair: &PairUnit, ax: f64, ay: f64, bx: f64, by: f64) -> bool {
    let va = &pt.variants[pair.vi_a];
    let vb = &pt.variants[pair.vi_b];
    let (a0x, a0y) = (ax + pair.a_off.0, ay + pair.a_off.1);
    let (b0x, b0y) = (ax + pair.b_off.0, ay + pair.b_off.1);
    let (a1x, a1y) = (bx + pair.a_off.0, by + pair.a_off.1);
    let (b1x, b1y) = (bx + pair.b_off.0, by + pair.b_off.1);
    pair_valid_fast(va, a0x, a0y, va, a1x, a1y)
        && pair_valid_fast(va, a0x, a0y, vb, b1x, b1y)
        && pair_valid_fast(vb, b0x, b0y, va, a1x, a1y)
        && pair_valid_fast(vb, b0x, b0y, vb, b1x, b1y)
}

fn bisect_min(lo_start: f64, hi_start: f64, ok: impl Fn(f64) -> bool) -> f64 {
    let mut lo = lo_start;
    let mut hi = hi_start;
    for _ in 0..16 {
        let mid = 0.5 * (lo + hi);
        if ok(mid) {
            hi = mid;
        } else {
            lo = mid;
        }
    }
    if hi_start - hi < 1e-3 {
        hi_start
    } else {
        hi
    }
}

fn motifs_for_type(
    pt: &StripPartType,
    strip_height: f64,
    cache: &StripNfpCache,
) -> Vec<Motif> {
    let mut motifs = Vec::new();

    // 1. Single-part column motifs
    for (vi, va) in pt.variants.iter().enumerate() {
        if va.h > strip_height + HEIGHT_TOL {
            continue;
        }
        let step_y = (bisect_min(0.0, va.h, |t| {
            t > 1e-4 && pair_valid_fast(va, 0.0, 0.0, va, 0.0, t)
        }) + 2e-3)
            .min(va.h + 1e-3);
        let per_col = 1 + ((strip_height - va.h) / step_y.max(1e-6)).floor().max(0.0) as usize;
        for shift in [0.0, 0.5 * step_y] {
            let step_x = (bisect_min(0.0, va.w, |tx| {
                tx > 1e-4
                    && (-2..=2).all(|j| {
                        pair_valid_fast(va, 0.0, 0.0, va, tx, shift + j as f64 * step_y)
                    })
            }) + 2e-3)
                .min(va.w + 1e-3);
            let eff_w = step_x / per_col as f64;
            motifs.push(Motif::Single {
                vi,
                step_x,
                step_y,
                shift_y: shift,
                eff_w,
            });
        }
    }

    // 2. 180-degree interlocked pair motifs
    let pairs = find_pairs_for_type(pt, strip_height, cache);
    for pair in pairs {
        let step_y = (bisect_min(0.0, pair.h, |ty| {
            ty > 1e-4
                && pair_clear(pt, &pair, 0.0, 0.0, 0.0, ty)
                && pair_clear(pt, &pair, 0.0, 0.0, 0.0, 2.0 * ty)
        }) + 2e-3)
            .min(pair.h + 1e-3);
        let pairs_per_col =
            1 + ((strip_height - pair.h) / step_y.max(1e-6)).floor().max(0.0) as usize;
        for shift in [0.0, 0.5 * step_y] {
            let step_x = (bisect_min(0.0, pair.w, |tx| {
                tx > 1e-4
                    && (-2..=2).all(|j| {
                        pair_clear(pt, &pair, 0.0, 0.0, tx, shift + j as f64 * step_y)
                    })
            }) + 2e-3)
                .min(pair.w + 1e-3);
            let eff_w = step_x / (2 * pairs_per_col) as f64;
            motifs.push(Motif::Pair {
                pair: pair.clone(),
                step_x,
                step_y,
                shift_y: shift,
                eff_w,
            });
        }
    }

    motifs.sort_by(|a, b| a.eff_w().total_cmp(&b.eff_w()));
    motifs.truncate(6);
    motifs
}

fn try_push_part(
    type_idx: usize,
    vi: usize,
    x: f64,
    y: f64,
    strip_height: f64,
    types: &[StripPartType],
    placed: &mut Vec<PlacedPart>,
) -> bool {
    let pt = &types[type_idx];
    let var = &pt.variants[vi];
    if x < -1e-7 || y < -1e-7 || y + var.h > strip_height + HEIGHT_TOL {
        return false;
    }
    let x = x.max(0.0);
    let y = y.clamp(0.0, (strip_height - var.h).max(0.0));
    if is_valid_strip_pos(var, x, y, strip_height, placed, None, types) {
        placed.push(PlacedPart {
            type_idx,
            var_idx: vi,
            shape_id: var.shape_id,
            x,
            y,
            w: var.w,
            h: var.h,
        });
        return true;
    }
    false
}

fn stamp_motif_block(
    type_idx: usize,
    motif: &Motif,
    start_x: f64,
    strip_height: f64,
    types: &[StripPartType],
    placed: &mut Vec<PlacedPart>,
) -> u32 {
    let pt = &types[type_idx];
    let mut left = pt.demand;

    match motif {
        Motif::Single {
            vi,
            step_x,
            step_y,
            shift_y,
            ..
        } => {
            let va = &pt.variants[*vi];
            let mut col = 0usize;
            while left > 0 {
                let x = start_x + col as f64 * step_x;
                let base_y = if col % 2 == 1 { *shift_y } else { 0.0 };
                let mut any_in_col = false;
                let mut row = 0usize;
                loop {
                    let y = base_y + row as f64 * step_y;
                    if left == 0 || y + va.h > strip_height + HEIGHT_TOL {
                        break;
                    }
                    if try_push_part(type_idx, *vi, x, y, strip_height, types, placed) {
                        left -= 1;
                        any_in_col = true;
                    }
                    row += 1;
                }
                if !any_in_col {
                    break;
                }
                col += 1;
            }
        }
        Motif::Pair {
            pair,
            step_x,
            step_y,
            shift_y,
            ..
        } => {
            let mut col = 0usize;
            while left >= 2 {
                let x = start_x + col as f64 * step_x;
                let base_y = if col % 2 == 1 { *shift_y } else { 0.0 };
                let mut any_in_col = false;
                let mut row = 0usize;
                loop {
                    let y = base_y + row as f64 * step_y;
                    if left < 2 || y + pair.h > strip_height + HEIGHT_TOL {
                        break;
                    }
                    let prev_len = placed.len();
                    let ok_a = try_push_part(type_idx, pair.vi_a, x + pair.a_off.0, y + pair.a_off.1, strip_height, types, placed);
                    let ok_b = ok_a && try_push_part(type_idx, pair.vi_b, x + pair.b_off.0, y + pair.b_off.1, strip_height, types, placed);
                    if ok_b {
                        left -= 2;
                        any_in_col = true;
                    } else {
                        placed.truncate(prev_len);
                    }
                    row += 1;
                }
                if !any_in_col {
                    break;
                }
                col += 1;
            }
        }
    }
    left
}

pub(crate) fn try_rows_strip(
    strip_height: f64,
    types: &[StripPartType],
    cache: &StripNfpCache,
    large_mode: bool,
    budget: &Budget,
) -> Vec<(f64, Vec<PlacedPart>)> {
    if types.is_empty() || types.len() > 4 {
        return Vec::new();
    }
    let total_parts: usize = types.iter().map(|t| t.demand as usize).sum();
    if total_parts < 2 {
        return Vec::new();
    }

    let type_motifs: Vec<Vec<Motif>> = types
        .iter()
        .map(|pt| motifs_for_type(pt, strip_height, cache))
        .collect();
    if type_motifs.iter().any(|m| m.is_empty()) {
        return Vec::new();
    }

    // Build type orders (all permutations for <= 3 types, 4 orders for 4 types).
    let mut orders: Vec<Vec<usize>> = Vec::new();
    if types.len() == 1 {
        orders.push(vec![0]);
    } else if types.len() == 2 {
        orders.push(vec![0, 1]);
        orders.push(vec![1, 0]);
    } else if types.len() == 3 {
        for a in 0..3 {
            for b in 0..3 {
                if b == a {
                    continue;
                }
                let c = 3 - a - b;
                orders.push(vec![a, b, c]);
            }
        }
    } else {
        let mut by_area: Vec<usize> = (0..types.len()).collect();
        by_area.sort_by(|&a, &b| types[b].area.total_cmp(&types[a].area));
        orders.push(by_area.clone());
        by_area.reverse();
        orders.push(by_area);
        let mut by_total: Vec<usize> = (0..types.len()).collect();
        by_total.sort_by(|&a, &b| {
            (types[b].area * types[b].demand as f64)
                .total_cmp(&(types[a].area * types[a].demand as f64))
        });
        if !orders.contains(&by_total) {
            orders.push(by_total);
        }
    }

    let mut candidates: Vec<(f64, Vec<PlacedPart>)> = Vec::new();
    for order in &orders {
        if budget.out() {
            break;
        }
        let m0_count = type_motifs[order[0]].len().min(4);
        for m0 in 0..m0_count {
            // Mode 1: stamp type 0 with m0, fill remaining types via place_part_strip into free room + end.
            // Mode 2 (for 2+ types): stamp each type in its own best motif block, then leftovers via place_part_strip.
            let mode_range = if types.len() >= 2 && total_parts >= 200 {
                1..2
            } else if types.len() >= 2 {
                0..2
            } else {
                0..1
            };
            for mode in mode_range {
                let mut placed = Vec::with_capacity(total_parts);
                let mut leftovers: Vec<usize> = Vec::new();
                for (pos, &ti) in order.iter().enumerate() {
                    if pos == 0 {
                        let rem = stamp_motif_block(
                            ti,
                            &type_motifs[ti][m0],
                            0.0,
                            strip_height,
                            types,
                            &mut placed,
                        );
                        for _ in 0..rem {
                            leftovers.push(ti);
                        }
                    } else if mode == 1 {
                        let sx = strip_width_of(&placed);
                        let rem = stamp_motif_block(
                            ti,
                            &type_motifs[ti][0],
                            sx,
                            strip_height,
                            types,
                            &mut placed,
                        );
                        for _ in 0..rem {
                            leftovers.push(ti);
                        }
                    } else {
                        for _ in 0..types[ti].demand {
                            leftovers.push(ti);
                        }
                    }
                }
                let mut cur_max_x = strip_width_of(&placed);
                for ti in leftovers {
                    if let Some(p) = place_part_strip(
                        ti,
                        None,
                        None,
                        strip_height,
                        &placed,
                        cur_max_x,
                        ScoreMode::MinMaxX,
                        cache,
                        types,
                        large_mode,
                    ) {
                        cur_max_x = cur_max_x.max(p.x + p.w);
                        placed.push(p);
                    }
                }
                if placed.len() == total_parts {
                    if total_parts < 200 {
                        compact_strip(&mut placed, strip_height, types, 3);
                    }
                    let w = strip_width_of(&placed);
                    candidates.push((w, placed));
                }
            }
        }
    }

    candidates.sort_by(|a, b| a.0.total_cmp(&b.0));
    candidates.truncate(3);
    candidates
}

/// Fast vertical-skyline constructor for near-rectangular jobs (e.g. `porta`, `mixed*`).
pub(crate) fn try_skyline_strip(
    strip_height: f64,
    types: &[StripPartType],
    cache: &StripNfpCache,
    large_mode: bool,
) -> Option<(f64, Vec<PlacedPart>)> {
    if types.is_empty() {
        return None;
    }
    let near_rect = types.iter().all(|t| {
        let v = &t.variants[0];
        let box_area = (v.w * v.h).max(1e-9);
        t.area / box_area >= 0.80
    });
    if !near_rect {
        return None;
    }
    let total_parts: usize = types.iter().map(|t| t.demand as usize).sum();
    let mut base: Vec<usize> = Vec::with_capacity(total_parts);
    for (ti, t) in types.iter().enumerate() {
        for _ in 0..t.demand {
            base.push(ti);
        }
    }

    let mut orders = Vec::new();
    let mut by_area = base.clone();
    by_area.sort_by(|&a, &b| types[b].area.total_cmp(&types[a].area).then(a.cmp(&b)));
    orders.push(by_area);
    let mut by_h = base.clone();
    by_h.sort_by(|&a, &b| {
        let ha = types[a].variants.iter().map(|v| v.h).fold(0.0, f64::max);
        let hb = types[b].variants.iter().map(|v| v.h).fold(0.0, f64::max);
        hb.total_cmp(&ha).then(a.cmp(&b))
    });
    if !orders.contains(&by_h) {
        orders.push(by_h);
    }

    let mut best: Option<(f64, Vec<PlacedPart>)> = None;
    for order in &orders {
        for lock_mode in [0u8, 1, 2] {
            // Skyline represented by intervals `(y0, y1, x_frontier)`.
            let mut sky: Vec<(f64, f64, f64)> = vec![(0.0, strip_height, 0.0)];
            let mut placed: Vec<PlacedPart> = Vec::with_capacity(total_parts);
            let mut cur_max_x = 0.0f64;

            for &ti in order {
                let pt = &types[ti];
                let var_indices: Vec<usize> = match lock_mode {
                    1 => {
                        let vi = (0..pt.variants.len())
                            .max_by(|&i, &j| pt.variants[i].h.total_cmp(&pt.variants[j].h))
                            .unwrap_or(0);
                        vec![vi]
                    }
                    2 => {
                        let vi = (0..pt.variants.len())
                            .max_by(|&i, &j| pt.variants[i].w.total_cmp(&pt.variants[j].w))
                            .unwrap_or(0);
                        vec![vi]
                    }
                    _ => (0..pt.variants.len()).collect(),
                };

                let mut chosen: Option<((i64, i64), usize, f64, f64)> = None;
                for vi in var_indices {
                    let var = &pt.variants[vi];
                    if var.h > strip_height + HEIGHT_TOL {
                        continue;
                    }
                    for s_idx in 0..sky.len() {
                        let y0 = sky[s_idx].0;
                        if y0 + var.h > strip_height + HEIGHT_TOL {
                            break;
                        }
                        let mut req_x = 0.0f64;
                        let mut covered_end = y0;
                        for &(sy0, sy1, sx) in &sky[s_idx..] {
                            if sy0 >= y0 + var.h - 1e-9 {
                                break;
                            }
                            req_x = req_x.max(sx);
                            covered_end = sy1;
                        }
                        if covered_end + 1e-6 < y0 + var.h {
                            continue;
                        }
                        if is_valid_strip_pos(var, req_x, y0, strip_height, &placed, None, types) {
                            let new_max = cur_max_x.max(req_x + var.w);
                            let sc = ((new_max * 1e4).round() as i64, (req_x * 1e4).round() as i64);
                            if chosen.is_none_or(|c| sc < c.0) {
                                chosen = Some((sc, vi, req_x, y0));
                            }
                        }
                    }
                }

                let placed_one = if let Some((_, vi, px, py)) = chosen {
                    let var = &pt.variants[vi];
                    // Update skyline intervals over [py, py + var.h].
                    let py1 = (py + var.h).min(strip_height);
                    let px1 = px + var.w;
                    let mut next_sky = Vec::with_capacity(sky.len() + 2);
                    let mut inserted = false;
                    for &(sy0, sy1, sx) in &sky {
                        if sy1 <= py + 1e-9 {
                            next_sky.push((sy0, sy1, sx));
                        } else if sy0 >= py1 - 1e-9 {
                            if !inserted {
                                next_sky.push((py, py1, px1));
                                inserted = true;
                            }
                            next_sky.push((sy0, sy1, sx));
                        } else {
                            if sy0 < py - 1e-9 {
                                next_sky.push((sy0, py, sx));
                            }
                            if !inserted {
                                next_sky.push((py, py1, px1));
                                inserted = true;
                            }
                            if sy1 > py1 + 1e-9 {
                                next_sky.push((py1, sy1, sx));
                            }
                        }
                    }
                    if !inserted {
                        next_sky.push((py, py1, px1));
                    }
                    sky = next_sky;
                    Some(PlacedPart {
                        type_idx: ti,
                        var_idx: vi,
                        shape_id: var.shape_id,
                        x: px,
                        y: py,
                        w: var.w,
                        h: var.h,
                    })
                } else {
                    place_part_strip(
                        ti,
                        None,
                        None,
                        strip_height,
                        &placed,
                        cur_max_x,
                        ScoreMode::MinMaxX,
                        cache,
                        types,
                        large_mode,
                    )
                };

                if let Some(p) = placed_one {
                    cur_max_x = cur_max_x.max(p.x + p.w);
                    placed.push(p);
                }
            }

            if placed.len() == total_parts {
                compact_strip(&mut placed, strip_height, types, 3);
                let w = strip_width_of(&placed);
                if best.as_ref().is_none_or(|b| w < b.0 - 1e-6) {
                    best = Some((w, placed));
                }
            }
        }
    }
    best
}
