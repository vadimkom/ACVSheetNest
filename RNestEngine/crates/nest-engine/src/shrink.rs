//! Shrink-and-Separate strip compression with Guided Local Search (GLS).
//!
//! Reduces `strip_width` incrementally (`target_w = best_w * (1 - shrink_pct)`),
//! pushes overhanging parts inside `[0, target_w]`, and resolves overlaps by
//! moving the most-conflicting part across NFP contacts, local nudges, and
//! strip-wide random probes using sparse GLS pair weights.

use crate::geom::{placements_too_close, PLACEMENT_NOISE};
use crate::strip::{
    compact_strip, orig_layout_valid, strip_width_of, PlacedPart, Rng, StripNfpCache,
    StripPartType, StripVariant, HEIGHT_TOL,
};
use nest_geom::convex::convex_sat_penetration;
use std::collections::HashMap;
use crate::work::Budget;

pub(crate) fn part_penetration(
    va: &StripVariant,
    ax: f64,
    ay: f64,
    vb: &StripVariant,
    bx: f64,
    by: f64,
) -> f64 {
    crate::work::add(1);
    if ax + va.w <= bx + PLACEMENT_NOISE
        || bx + vb.w <= ax + PLACEMENT_NOISE
        || ay + va.h <= by + PLACEMENT_NOISE
        || by + vb.h <= ay + PLACEMENT_NOISE
    {
        return 0.0;
    }
    if !va.convex_pieces.is_empty() && !vb.convex_pieces.is_empty() {
        let mut total = 0.0f64;
        for (ab, ap) in &va.convex_pieces {
            for (bb, bp) in &vb.convex_pieces {
                if ax + ab.max_x <= bx + bb.min_x + PLACEMENT_NOISE
                    || bx + bb.max_x <= ax + ab.min_x + PLACEMENT_NOISE
                    || ay + ab.max_y <= by + bb.min_y + PLACEMENT_NOISE
                    || by + bb.max_y <= ay + ab.min_y + PLACEMENT_NOISE
                {
                    continue;
                }
                crate::work::add(ap.len() + bp.len());
                let p = convex_sat_penetration(ap, ax, ay, bp, bx, by);
                if p > PLACEMENT_NOISE {
                    total += p;
                }
            }
        }
        return total;
    }
    crate::work::add(va.work_local.len() + vb.work_local.len());
    if placements_too_close(
        &va.work_local,
        &[],
        (ax, ay),
        &vb.work_local,
        &[],
        (bx, by),
        0.0,
        PLACEMENT_NOISE,
        10.0,
    ) {
        1.0
    } else {
        0.0
    }
}

fn layout_conflicts(placed: &[PlacedPart], types: &[StripPartType]) -> Vec<(usize, usize, f64)> {
    let mut out = Vec::new();
    for i in 0..placed.len() {
        let pi = &placed[i];
        let vi = &types[pi.type_idx].variants[pi.var_idx];
        for j in (i + 1)..placed.len() {
            let pj = &placed[j];
            let vj = &types[pj.type_idx].variants[pj.var_idx];
            let pen = part_penetration(vi, pi.x, pi.y, vj, pj.x, pj.y);
            if pen > PLACEMENT_NOISE {
                out.push((i, j, pen));
            }
        }
    }
    out
}

#[inline]
fn pair_key(i: usize, j: usize) -> (usize, usize) {
    if i < j { (i, j) } else { (j, i) }
}

#[allow(clippy::too_many_arguments)]
pub(crate) fn shrink_and_separate(
    best_placed: &mut Vec<PlacedPart>,
    strip_height: f64,
    total_area: f64,
    cache: &StripNfpCache,
    types: &[StripPartType],
    seed: u64,
    max_iterations: u64,
    budget: &Budget,
    on_progress: &mut impl FnMut(f64, f64),
) {
    let n = best_placed.len();
    if n < 2 || n > 120 {
        return;
    }

    let mut best_w = strip_width_of(best_placed);
    let mut shrink_pct = 0.025f64;
    let mut rng = Rng::new(seed.wrapping_add(0x517C_C1B7));
    let mut weights: HashMap<(usize, usize), f64> = HashMap::new();

    let base_iters = if max_iterations > 400 { 220 } else { 140 };
    let sep_iters = if n <= 24 {
        base_iters
    } else if n <= 60 {
        base_iters * 3 / 4
    } else {
        base_iters / 2
    };

    while shrink_pct >= 0.0025 {
        if budget.out() {
            break;
        }
        let target_w = best_w * (1.0 - shrink_pct);
        if best_placed.iter().any(|p| p.w > target_w + 1e-6) {
            shrink_pct *= 0.5;
            continue;
        }

        let mut cur = best_placed.clone();
        for p in &mut cur {
            if p.x + p.w > target_w {
                p.x = (target_w - p.w).max(0.0);
            }
        }

        let mut resolved = false;
        let mut best_unw = f64::INFINITY;
        let mut no_improve = 0usize;
        let mut last_moved: Option<usize> = None;

        for iter in 0..sep_iters {
            if iter % 8 == 0 && budget.out() {
                break;
            }
            let conflicts = layout_conflicts(&cur, types);
            if conflicts.is_empty() {
                compact_strip(&mut cur, strip_height, types, 3);
                if layout_conflicts(&cur, types).is_empty() && orig_layout_valid(&cur, types) {
                    let w = strip_width_of(&cur);
                    if w < best_w - 1e-4 {
                        best_w = w;
                        *best_placed = cur;
                        let dens = (total_area / (w.max(1e-9) * strip_height)).clamp(0.0, 1.0);
                        on_progress(w, dens);
                        // Only a real gain keeps the step: an equal width would
                        // retry the same target for ever.
                        resolved = true;
                    }
                    break;
                }
            }

            let mut part_scores = vec![0.0f64; n];
            let mut unw_sum = 0.0f64;
            for &(i, j, pen) in &conflicts {
                unw_sum += pen;
                let w = weights.get(&pair_key(i, j)).copied().unwrap_or(1.0);
                part_scores[i] += w * pen;
                part_scores[j] += w * pen;
            }

            if unw_sum < best_unw - 1e-5 {
                best_unw = unw_sum;
                no_improve = 0;
            } else {
                no_improve += 1;
                if no_improve >= 4 {
                    for &(i, j, _) in &conflicts {
                        let e = weights.entry(pair_key(i, j)).or_insert(1.0);
                        *e += 1.0;
                    }
                    no_improve = 0;
                }
            }

            // Pick among the top conflicting parts (avoiding immediately repeating the same part).
            let mut ranked: Vec<(usize, f64)> = part_scores
                .iter()
                .enumerate()
                .filter(|&(_, &s)| s > 0.0)
                .map(|(i, &s)| (i, s))
                .collect();
            if ranked.is_empty() {
                break;
            }
            ranked.sort_by(|a, b| b.1.total_cmp(&a.1).then(a.0.cmp(&b.0)));
            let idx = if ranked.len() > 1 && Some(ranked[0].0) == last_moved {
                ranked[1].0
            } else if seed >= 2 && ranked.len() >= 2 && rng.below(4) == 0 {
                ranked[rng.below(ranked.len().min(3))].0
            } else {
                ranked[0].0
            };

            let ti = cur[idx].type_idx;
            let pt = &types[ti];
            let cur_vi = cur[idx].var_idx;
            let (cur_x, cur_y) = (cur[idx].x, cur[idx].y);
            let cur_pen = part_scores[idx].max(0.5);

            // Conflict partners of `idx` + a couple of random neighbors.
            let mut partners: Vec<usize> = conflicts
                .iter()
                .filter_map(|&(a, b, _)| {
                    if a == idx {
                        Some(b)
                    } else if b == idx {
                        Some(a)
                    } else {
                        None
                    }
                })
                .collect();
            for _ in 0..2 {
                let r = rng.below(n);
                if r != idx && !partners.contains(&r) {
                    partners.push(r);
                }
            }

            let var_list: Vec<usize> = if pt.variants.len() <= 6 {
                (0..pt.variants.len()).collect()
            } else {
                let mut v = vec![cur_vi];
                for _ in 0..5 {
                    let cand_v = rng.below(pt.variants.len());
                    if !v.contains(&cand_v) {
                        v.push(cand_v);
                    }
                }
                v
            };

            let mut best_cand: Option<(f64, f64, f64, usize, f64, f64)> = None;
            let mut try_cand = |vi: usize, var: &StripVariant, cx: f64, cy: f64| {
                let max_x = (target_w - var.w).max(0.0);
                let max_y = (strip_height - var.h).max(0.0);
                let cx = cx.clamp(0.0, max_x);
                let cy = cy.clamp(0.0, max_y);
                let mut w_pen = 0.0f64;
                let mut u_pen = 0.0f64;
                let limit_w = best_cand.map_or(f64::INFINITY, |b| b.0 + 1e-9);
                for (k, pk) in cur.iter().enumerate() {
                    if k == idx {
                        continue;
                    }
                    let vk = &types[pk.type_idx].variants[pk.var_idx];
                    let p = part_penetration(var, cx, cy, vk, pk.x, pk.y);
                    if p > PLACEMENT_NOISE {
                        let wt = weights.get(&pair_key(idx, k)).copied().unwrap_or(1.0);
                        w_pen += wt * p;
                        u_pen += p;
                        if w_pen > limit_w {
                            return;
                        }
                    }
                }
                let right = cx + var.w;
                let better = match best_cand {
                    None => true,
                    Some((bw, bu, br, _, _, _)) => {
                        w_pen < bw - 1e-9
                            || ((w_pen - bw).abs() <= 1e-9
                                && (u_pen < bu - 1e-9
                                    || ((u_pen - bu).abs() <= 1e-9 && right < br - 1e-6)))
                    }
                };
                if better {
                    best_cand = Some((w_pen, u_pen, right, vi, cx, cy));
                }
            };

            for vi in var_list {
                let var = &pt.variants[vi];
                if var.w > target_w + 1e-6 || var.h > strip_height + HEIGHT_TOL {
                    continue;
                }
                let max_x = (target_w - var.w).max(0.0);
                let max_y = (strip_height - var.h).max(0.0);

                // NFP vertices & edge midpoints around conflicting / nearby parts.
                for &j in &partners {
                    let pj = &cur[j];
                    let nfps = cache.get(pj.shape_id, var.shape_id);
                    for nfp in nfps.iter() {
                        let m = nfp.points.len();
                        if m > 24 {
                            for k in (0..m).step_by(2) {
                                let p = nfp.points[k];
                                let gx = pj.x + p.x;
                                let gy = pj.y + p.y;
                                if gx >= -1e-4 && gx <= max_x + 1e-4 && gy >= -1e-4 && gy <= max_y + 1e-4 {
                                    try_cand(vi, var, gx, gy);
                                }
                            }
                        } else {
                            for k in 0..m {
                                let p = nfp.points[k];
                                let q = nfp.points[(k + 1) % m];
                                for (lx, ly) in [(p.x, p.y), (0.5 * (p.x + q.x), 0.5 * (p.y + q.y))] {
                                    let gx = pj.x + lx;
                                    let gy = pj.y + ly;
                                    if gx >= -1e-4 && gx <= max_x + 1e-4 && gy >= -1e-4 && gy <= max_y + 1e-4 {
                                        try_cand(vi, var, gx, gy);
                                    }
                                }
                            }
                        }
                    }
                }

                // Local nudges from current position.
                if vi == cur_vi {
                    for scale in [0.6, 1.1, 1.8] {
                        let d = (cur_pen * scale).clamp(0.1, max_x.max(max_y).max(0.5));
                        for (dx, dy) in [
                            (-d, 0.0),
                            (d, 0.0),
                            (0.0, -d),
                            (0.0, d),
                            (-d, -d),
                            (-d, d),
                            (d, -d),
                            (d, d),
                        ] {
                            try_cand(vi, var, cur_x + dx, cur_y + dy);
                        }
                    }
                }

                // Strip-wide random probes to escape local traps.
                for _ in 0..5 {
                    let rx = rng.next_f64() * max_x;
                    let ry = rng.next_f64() * max_y;
                    try_cand(vi, var, rx, ry);
                }
            }

            if let Some((_, _, _, new_vi, nx, ny)) = best_cand {
                let nvar = &pt.variants[new_vi];
                cur[idx].var_idx = new_vi;
                cur[idx].shape_id = nvar.shape_id;
                cur[idx].x = nx;
                cur[idx].y = ny;
                cur[idx].w = nvar.w;
                cur[idx].h = nvar.h;
                last_moved = Some(idx);
            } else {
                break;
            }
        }

        if resolved {
            weights.clear();
        } else {
            shrink_pct *= 0.5;
        }
    }
}

#[cfg(test)]
mod tests {
    use crate::strip::{nest_strip, StripItem};
    use crate::Config;
    use nest_geom::SvgPoint;

    #[test]
    fn twelve_l_shapes_pack_tightly_and_validly() {
        let l = vec![
            SvgPoint::new(0.0, 0.0),
            SvgPoint::new(200.0, 0.0),
            SvgPoint::new(200.0, 50.0),
            SvgPoint::new(50.0, 50.0),
            SvgPoint::new(50.0, 150.0),
            SvgPoint::new(0.0, 150.0),
        ];
        let items = vec![StripItem {
            id: 0,
            demand: 12,
            outer: l,
            allowed_orientations: Some(vec![0.0, 90.0, 180.0, 270.0]),
        }];
        let cfg = Config {
            max_iterations: 300,
            seed: 1,
            ..Config::default()
        };
        let res = nest_strip(490.0, &items, &cfg, |_, _| {}).expect("nest_strip");
        assert_eq!(res.placements.len(), 12);
        // Naive bounding box of 12 L's without interlocking is ~600+; paired L's should beat 550.
        assert!(res.strip_width <= 550.0, "expected <= 550, got {}", res.strip_width);
    }
}
