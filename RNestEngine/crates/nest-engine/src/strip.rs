//! Native strip-packing engine (`0 <= y <= strip_height`, `x >= 0`, minimize `max_x`).
//!
//! Eliminates the 2-14x external bisection loop in `nest-sparrow`: computes NFPs
//! once in a single deterministic cache, simplifies high-vertex curves conservatively
//! (`original ⊆ simplified`), evaluates candidates with SAT penetration checks,
//! and supports `--workers`, `-s SEED`, `--max-iterations`, and progress callbacks.

use crate::geom::{
    bounds_of, ensure_ccw, placements_too_close, polygons_overlap, rotate_points, translate_points,
    Bounds, PLACEMENT_NOISE,
};
use crate::simplify_outer::simplify_outer_conservative;
use crate::{Config, NestError};
use nest_geom::convex::{
    convex_decompose, convex_hull_ccw, convex_minkowski_sum, convex_sat_overlap_depth,
    min_area_obb_angle_deg, signed_area_ccw,
};
use nest_geom::SvgPoint;
use nest_nfp::{no_fit_polygon, Nfp};
use rayon::prelude::*;
use std::collections::HashMap;
use std::sync::{Arc, OnceLock};
use crate::work::{measured, Budget};

/// How far a part may stand over the strip's top and still fit. One value for
/// every check: a part `build_types` keeps must be placeable, or every attempt
/// fails and the run ends without an answer (a part 5e-7 too tall did).
pub(crate) const HEIGHT_TOL: f64 = 1e-6;

/// From this many parts on the strip, candidates take every other edge of a
/// large no-fit polygon and skip the pocket crossings (`collect_candidates`).
const THIN_CANDIDATES_FROM: usize = 160;

#[derive(Debug, Clone)]
pub struct StripItem {
    pub id: usize,
    pub demand: u32,
    pub outer: Vec<SvgPoint>,
    /// Allowed rotations in degrees. `None` = free rotation.
    pub allowed_orientations: Option<Vec<f64>>,
}

#[derive(Debug, Clone)]
pub struct StripPlacement {
    pub item_id: usize,
    pub rotation: f64,
    /// Translation `[dx, dy]` applied after rotating `item.outer` CCW around `(0, 0)`.
    pub translation: [f64; 2],
    pub world_outer: Vec<SvgPoint>,
}

#[derive(Debug, Clone)]
pub struct StripResult {
    pub strip_width: f64,
    pub density: f64,
    pub placements: Vec<StripPlacement>,
}

#[derive(Clone)]
pub(crate) struct NfpPoly {
    pub(crate) points: Vec<SvgPoint>,
    pub(crate) bounds: Bounds,
}

#[derive(Clone)]
pub(crate) struct StripVariant {
    pub(crate) shape_id: usize,
    pub(crate) rotation: f64,
    /// Offset of `work_rotated`'s bbox min corner relative to `(0, 0)` after rotating `orig_ccw`.
    /// Placement at `(x, y)` gives `translation = [x - rot_min.0, y - rot_min.1]`.
    pub(crate) rot_min: (f64, f64),
    pub(crate) orig_local: Vec<SvgPoint>,
    pub(crate) work_local: Vec<SvgPoint>,
    pub(crate) convex_pieces: Vec<(Bounds, Vec<SvgPoint>)>,
    pub(crate) w: f64,
    pub(crate) h: f64,
    pub(crate) orig_area: f64,
    pub(crate) is_convex: bool,
}

pub(crate) struct StripPartType {
    pub(crate) item_id: usize,
    pub(crate) demand: u32,
    pub(crate) area: f64,
    pub(crate) has_free_angles: bool,
    pub(crate) obb_angle: f64,
    pub(crate) variants: Vec<StripVariant>,
}

#[derive(Clone)]
pub(crate) struct PlacedPart {
    pub(crate) type_idx: usize,
    pub(crate) var_idx: usize,
    pub(crate) shape_id: usize,
    pub(crate) x: f64,
    pub(crate) y: f64,
    pub(crate) w: f64,
    pub(crate) h: f64,
}

#[derive(Clone, Copy, PartialEq, Eq)]
pub(crate) enum ScoreMode {
    MinMaxX,
    LeftMost,
    RightEdge,
    TopLeft,
}

/// Deterministic PRNG (`xorshift64*`).
pub(crate) struct Rng(u64);
impl Rng {
    pub(crate) fn new(seed: u64) -> Self {
        Self(seed.wrapping_add(0x9E37_79B9_7F4A_7C15) | 1)
    }
    pub(crate) fn next_u64(&mut self) -> u64 {
        let mut x = self.0;
        x ^= x >> 12;
        x ^= x << 25;
        x ^= x >> 27;
        self.0 = x;
        x.wrapping_mul(0x2545_F491_4F6C_DD1D)
    }
    pub(crate) fn next_f64(&mut self) -> f64 {
        (self.next_u64() >> 11) as f64 / (1u64 << 53) as f64
    }
    pub(crate) fn below(&mut self, n: usize) -> usize {
        if n == 0 {
            0
        } else {
            (self.next_u64() % n as u64) as usize
        }
    }
    pub(crate) fn shuffle<T>(&mut self, slice: &mut [T]) {
        for i in (1..slice.len()).rev() {
            let j = self.below(i + 1);
            slice.swap(i, j);
        }
    }
}

/// Canonical NFP cache: only `a <= b` is computed; `(b, a)` is derived by negating `NFP(a, b)`
/// (already exact in our `[0, w] × [0, h]` normalization).
pub(crate) struct StripNfpCache {
    variants: Vec<StripVariant>,
    n: usize,
    /// Indexed by `tri_index(lo, hi)` for `lo <= hi`.
    canonical: Vec<OnceLock<Arc<Vec<NfpPoly>>>>,
    /// Negated mirror of `canonical` for `a > b`.
    mirrored: Vec<OnceLock<Arc<Vec<NfpPoly>>>>,
}

impl StripNfpCache {
    fn new(variants: Vec<StripVariant>) -> Self {
        let n = variants.len();
        let tri = n * (n + 1) / 2;
        Self {
            variants,
            n,
            canonical: (0..tri).map(|_| OnceLock::new()).collect(),
            mirrored: (0..tri).map(|_| OnceLock::new()).collect(),
        }
    }

    #[inline]
    fn tri_index(&self, lo: usize, hi: usize) -> usize {
        debug_assert!(lo <= hi && hi < self.n);
        lo * self.n - lo * lo.saturating_sub(1) / 2 + (hi - lo)
    }

    /// Builds every pair up front for small jobs; returns the work it did.
    fn warm(&self) -> u64 {
        if self.n > 80 {
            return 0;
        }
        let pairs: Vec<(usize, usize)> = (0..self.n)
            .flat_map(|a| (a..self.n).map(move |b| (a, b)))
            .collect();
        let computed: Vec<(usize, usize, Arc<Vec<NfpPoly>>, u64)> = pairs
            .into_par_iter()
            .map(|(a, b)| {
                let (nfps, work) = measured(|| Arc::new(compute_outer_nfp(&self.variants[a], &self.variants[b])));
                (a, b, nfps, work)
            })
            .collect();
        let mut work = 0u64;
        for (a, b, nfps, w) in computed {
            let idx = self.tri_index(a, b);
            let _ = self.canonical[idx].set(nfps);
            work = work.wrapping_add(w);
        }
        work
    }

    pub(crate) fn get(&self, a: usize, b: usize) -> Arc<Vec<NfpPoly>> {
        if a <= b {
            let idx = self.tri_index(a, b);
            self.canonical[idx]
                .get_or_init(|| Arc::new(compute_outer_nfp(&self.variants[a], &self.variants[b])))
                .clone()
        } else {
            let idx = self.tri_index(b, a);
            self.mirrored[idx]
                .get_or_init(|| {
                    let base = self.canonical[idx]
                        .get_or_init(|| Arc::new(compute_outer_nfp(&self.variants[b], &self.variants[a])));
                    let mir: Vec<NfpPoly> = base
                        .iter()
                        .filter_map(|p| {
                            let pts: Vec<SvgPoint> = p
                                .points
                                .iter()
                                .map(|q| SvgPoint::new(-q.x, -q.y))
                                .collect();
                            let pts = ensure_ccw(&pts);
                            bounds_of(&pts).map(|bounds| NfpPoly { points: pts, bounds })
                        })
                        .collect();
                    Arc::new(mir)
                })
                .clone()
        }
    }
}

fn compute_outer_nfp(a: &StripVariant, b: &StripVariant) -> Vec<NfpPoly> {
    // Each pair is built once (lazily, by whichever task needs it first), so the
    // work a parallel batch adds up to does not depend on the scheduling.
    crate::work::add(NFP_WORK * a.work_local.len() * b.work_local.len());
    if a.is_convex && b.is_convex && !a.convex_pieces.is_empty() && !b.convex_pieces.is_empty() {
        let neg_b: Vec<SvgPoint> = b
            .convex_pieces[0]
            .1
            .iter()
            .map(|p| SvgPoint::new(-p.x, -p.y))
            .collect();
        let neg_b = ensure_ccw(&neg_b);
        let sum = convex_minkowski_sum(&a.convex_pieces[0].1, &neg_b);
        if let Some(bounds) = bounds_of(&sum) {
            return vec![NfpPoly { points: sum, bounds }];
        }
    }

    let na = Nfp::new(a.work_local.clone());
    let nb = Nfp::new(b.work_local.clone());
    let orbited = no_fit_polygon(&na, &nb, false, false).and_then(|nfps| {
        let (mut min_x, mut min_y, mut max_x, mut max_y) =
            (f64::INFINITY, f64::INFINITY, f64::NEG_INFINITY, f64::NEG_INFINITY);
        for p in nfps.iter().flat_map(|n| n.points.iter()) {
            min_x = min_x.min(p.x);
            min_y = min_y.min(p.y);
            max_x = max_x.max(p.x);
            max_y = max_y.max(p.y);
        }
        let tol = 1e-5 * (a.w + a.h + b.w + b.h).max(1.0);
        let sized = ((max_x - min_x) - (a.w + b.w)).abs() <= tol
            && ((max_y - min_y) - (a.h + b.h)).abs() <= tol;
        let area = nfps
            .iter()
            .map(|n| signed_area_ccw(&n.points).abs())
            .fold(0.0, f64::max);
        let least = (signed_area_ccw(&a.work_local).abs().sqrt()
            + signed_area_ccw(&b.work_local).abs().sqrt())
        .powi(2);
        if !sized || area < least * (1.0 - 1e-6) {
            return None;
        }
        let (dx, dy) = (-b.w - min_x, -b.h - min_y);
        let polys: Vec<NfpPoly> = nfps
            .into_iter()
            .filter_map(|n| {
                let pts = translate_points(&n.points, dx, dy);
                let pts = ensure_ccw(&pts);
                bounds_of(&pts).map(|bounds| NfpPoly { points: pts, bounds })
            })
            .collect();
        (!polys.is_empty()).then_some(polys)
    });
    if let Some(polys) = orbited {
        return polys;
    }

    let mink = nest_clip::minkowski_nfp(&a.work_local, &b.work_local, 1e4);
    let polys: Vec<NfpPoly> = mink
        .into_iter()
        .filter_map(|pts| {
            let pts = ensure_ccw(&pts);
            bounds_of(&pts).map(|bounds| NfpPoly { points: pts, bounds })
        })
        .collect();
    if !polys.is_empty() {
        return polys;
    }

    // Last-resort conservative bounding-box NFP so we never return empty and allow overlap.
    let box_pts = vec![
        SvgPoint::new(-b.w, -b.h),
        SvgPoint::new(a.w, -b.h),
        SvgPoint::new(a.w, a.h),
        SvgPoint::new(-b.w, a.h),
    ];
    let bounds = bounds_of(&box_pts).unwrap();
    vec![NfpPoly { points: box_pts, bounds }]
}

fn canonical_free_angles(poly: &[SvgPoint], max_iter: u64, num_types: usize) -> (Vec<f64>, f64) {
    let mut angles = vec![0.0, 90.0, 180.0, 270.0];
    let obb_ang = min_area_obb_angle_deg(poly);
    let near = |a: f64, b: f64, tol: f64| -> bool {
        let d = (a - b).rem_euclid(360.0);
        d.min(360.0 - d) <= tol
    };
    let push_rot_group = |angles: &mut Vec<f64>, base: f64, tol: f64, cap: usize| {
        for shift in [0.0, 90.0, 180.0, 270.0] {
            if angles.len() >= cap {
                break;
            }
            let a = (base + shift).rem_euclid(360.0);
            if angles.iter().all(|&x| !near(x, a, tol)) {
                angles.push(a);
            }
        }
    };
    let cap = if num_types <= 3 { 12 } else { 8 };
    if !near(obb_ang, 0.0, 1.5) && !near(obb_ang, 90.0, 1.5) {
        push_rot_group(&mut angles, obb_ang, 1.5, cap);
    }

    // Align the 2 longest convex-hull edges (+ 180 deg turns).
    let hull = convex_hull_ccw(poly);
    let mut edges: Vec<(f64, f64)> = (0..hull.len())
        .map(|i| {
            let a = hull[i];
            let b = hull[(i + 1) % hull.len()];
            let dx = b.x - a.x;
            let dy = b.y - a.y;
            let len = dx.hypot(dy);
            let ang = (-dy.atan2(dx)).to_degrees().rem_euclid(360.0);
            (len, ang)
        })
        .collect();
    edges.sort_by(|a, b| b.0.total_cmp(&a.0));
    for &(len, ang) in edges.iter().take(2) {
        if len <= 1e-6 || angles.len() >= cap {
            continue;
        }
        for shift in [0.0, 180.0] {
            if angles.len() >= cap {
                break;
            }
            let a = (ang + shift).rem_euclid(360.0);
            if angles.iter().all(|&x| !near(x, a, 2.0)) {
                angles.push(a);
            }
        }
    }

    // Add coarse grid only for low-vertex parts (skip heavy curves when num_types >= 4).
    if poly.len() <= 80 && max_iter >= 200 {
        let step = if num_types <= 3 {
            Some(30.0)
        } else if num_types <= 6 {
            Some(45.0)
        } else {
            None
        };
        if let Some(step) = step {
            let mut a = 0.0;
            while a < 360.0 - 1e-6 && angles.len() < cap {
                if angles.iter().all(|&x| !near(x, a, 2.0)) {
                    angles.push(a);
                }
                a += step;
            }
        }
    }
    (angles, obb_ang)
}

fn same_geom(a: &[SvgPoint], b: &[SvgPoint]) -> bool {
    if a.len() != b.len() {
        return false;
    }
    let sig = |pts: &[SvgPoint]| -> Vec<(i64, i64)> {
        let mut v: Vec<(i64, i64)> = pts
            .iter()
            .map(|p| ((p.x * 1e4).round() as i64, (p.y * 1e4).round() as i64))
            .collect();
        v.sort_unstable();
        v
    };
    sig(a) == sig(b)
}

fn build_types(strip_height: f64, items: &[StripItem], config: &Config) -> (Vec<StripPartType>, Vec<StripVariant>) {
    let mut types = Vec::new();
    let mut all_variants = Vec::new();
    let num_types = items.iter().filter(|i| i.demand > 0 && i.outer.len() >= 3).count();

    for item in items {
        if item.demand == 0 || item.outer.len() < 3 {
            continue;
        }
        let orig_ccw = ensure_ccw(&item.outer);
        if orig_ccw.len() < 3 {
            continue;
        }
        let orig_area = signed_area_ccw(&orig_ccw).abs();
        let (rots, has_free_angles, obb_angle) = match &item.allowed_orientations {
            Some(v) if !v.is_empty() => (v.clone(), false, 0.0),
            _ => {
                let (r, obb) = canonical_free_angles(&orig_ccw, config.max_iterations, num_types);
                (r, true, obb)
            }
        };

        let mut variants: Vec<StripVariant> = Vec::new();
        // Only the allowed angles (the free search set includes the four sides).
        // A part that fits at none of them is not placed: never at a forbidden angle.
        for rot in rots {
            let rot_orig = ensure_ccw(&rotate_points(&orig_ccw, rot));
            let Some(ob) = bounds_of(&rot_orig) else { continue };
            if ob.height() > strip_height + HEIGHT_TOL {
                continue;
            }
            let diag = ob.width().hypot(ob.height()).max(1.0);
            let mut work = rot_orig.clone();
            if work.len() > 44 {
                let base_tol = (0.0025 * diag).clamp(1e-4, 0.25);
                for scale in [1.0, 0.35, 0.1] {
                    let cand = simplify_outer_conservative(&rot_orig, 40, base_tol * scale);
                    if let Some(wb) = bounds_of(&cand) {
                        if wb.height() <= strip_height + HEIGHT_TOL {
                            work = cand;
                            break;
                        }
                    }
                }
            }
            let Some(wb) = bounds_of(&work) else { continue };
            let (dx, dy) = (-wb.min_x, -wb.min_y);
            let work_local = translate_points(&work, dx, dy);
            let orig_local = translate_points(&rot_orig, dx, dy);

            if variants.iter().any(|v| {
                (v.w - wb.width()).abs() < 1e-4
                    && (v.h - wb.height()).abs() < 1e-4
                    && same_geom(&v.orig_local, &orig_local)
            }) {
                continue;
            }

            let convex_raw = convex_decompose(&work_local);
            let is_convex = convex_raw.len() == 1;
            let convex_pieces: Vec<(Bounds, Vec<SvgPoint>)> = convex_raw
                .into_iter()
                .filter_map(|p| bounds_of(&p).map(|b| (b, p)))
                .collect();

            let shape_id = all_variants.len();
            let var = StripVariant {
                shape_id,
                rotation: rot,
                rot_min: (wb.min_x, wb.min_y),
                orig_local,
                work_local,
                convex_pieces,
                w: wb.width(),
                h: wb.height(),
                orig_area,
                is_convex,
            };
            all_variants.push(var.clone());
            variants.push(var);
        }

        if !variants.is_empty() {
            types.push(StripPartType {
                item_id: item.id,
                demand: item.demand,
                area: orig_area,
                has_free_angles,
                obb_angle,
                variants,
            });
        }
    }

    (types, all_variants)
}

#[inline]
fn point_strictly_in_poly(poly: &[SvgPoint], x: f64, y: f64, eps: f64) -> bool {
    let n = poly.len();
    let mut inside = false;
    for i in 0..n {
        let p = poly[i];
        let q = poly[(i + 1) % n];
        if (q.y > y) != (p.y > y) && x < (p.x - q.x) * (y - q.y) / (p.y - q.y) + q.x {
            inside = !inside;
        }
    }
    if !inside {
        return false;
    }
    let eps2 = eps * eps;
    for i in 0..n {
        let a = poly[i];
        let b = poly[(i + 1) % n];
        let dx = b.x - a.x;
        let dy = b.y - a.y;
        let l2 = dx * dx + dy * dy;
        let t = if l2 > 0.0 {
            (((x - a.x) * dx + (y - a.y) * dy) / l2).clamp(0.0, 1.0)
        } else {
            0.0
        };
        let px = a.x + t * dx - x;
        let py = a.y + t * dy - y;
        if px * px + py * py <= eps2 {
            return false;
        }
    }
    true
}

pub(crate) fn pair_valid_fast(a: &StripVariant, ax: f64, ay: f64, b: &StripVariant, bx: f64, by: f64) -> bool {
    crate::work::add(1);
    if ax + a.w <= bx + PLACEMENT_NOISE
        || bx + b.w <= ax + PLACEMENT_NOISE
        || ay + a.h <= by + PLACEMENT_NOISE
        || by + b.h <= ay + PLACEMENT_NOISE
    {
        return true;
    }
    if !a.convex_pieces.is_empty() && !b.convex_pieces.is_empty() {
        for (ab, ap) in &a.convex_pieces {
            for (bb, bp) in &b.convex_pieces {
                if ax + ab.max_x <= bx + bb.min_x + PLACEMENT_NOISE
                    || bx + bb.max_x <= ax + ab.min_x + PLACEMENT_NOISE
                    || ay + ab.max_y <= by + bb.min_y + PLACEMENT_NOISE
                    || by + bb.max_y <= ay + ab.min_y + PLACEMENT_NOISE
                {
                    continue;
                }
                crate::work::add(ap.len() + bp.len());
                if convex_sat_overlap_depth(ap, ax, ay, bp, bx, by, PLACEMENT_NOISE) {
                    return false;
                }
            }
        }
        return true;
    }
    crate::work::add(a.work_local.len() + b.work_local.len());
    !placements_too_close(
        &a.work_local,
        &[],
        (ax, ay),
        &b.work_local,
        &[],
        (bx, by),
        0.0,
        PLACEMENT_NOISE,
        10.0,
    )
}

pub(crate) fn is_valid_strip_pos(
    var: &StripVariant,
    x: f64,
    y: f64,
    strip_height: f64,
    placed: &[PlacedPart],
    skip_idx: Option<usize>,
    types: &[StripPartType],
) -> bool {
    if x < -1e-7 || y < -1e-7 || y + var.h > strip_height + HEIGHT_TOL {
        return false;
    }
    let x = x.max(0.0);
    let y = y.clamp(0.0, (strip_height - var.h).max(0.0));
    for (i, pl) in placed.iter().enumerate() {
        if Some(i) == skip_idx {
            continue;
        }
        let other = &types[pl.type_idx].variants[pl.var_idx];
        if !pair_valid_fast(var, x, y, other, pl.x, pl.y) {
            return false;
        }
    }
    true
}

/// Candidate positions for `var`: the strip's corners, no-fit polygon vertices,
/// their crossings with the walls and with each other. With `thin` set (many
/// parts on the strip) large polygons give every other edge and no crossings.
fn collect_candidates(
    var: &StripVariant,
    strip_height: f64,
    placed: &[PlacedPart],
    skip_idx: Option<usize>,
    cache: &StripNfpCache,
    large_mode: bool,
    thin: bool,
) -> Vec<(f64, f64)> {
    let max_y = (strip_height - var.h).max(0.0);
    let mut pts = Vec::with_capacity(64 + placed.len() * 8);
    pts.push((0.0, 0.0));
    pts.push((0.0, max_y));

    if placed.is_empty() {
        return pts;
    }

    // Pre-fetch NFPs for active placed parts.
    let mut active_nfps: Vec<(f64, f64, Arc<Vec<NfpPoly>>)> = Vec::with_capacity(placed.len());
    for (i, pl) in placed.iter().enumerate() {
        if Some(i) == skip_idx {
            continue;
        }
        let nfps = cache.get(pl.shape_id, var.shape_id);
        active_nfps.push((pl.x, pl.y, nfps));
    }

    let very_large = thin;
    let y_hi = max_y + 1e-6;
    let mut scanned = 0usize;
    for &(px, py, ref nfps) in &active_nfps {
        for nfp in nfps.iter() {
            let n = nfp.points.len();
            if n < 3 {
                continue;
            }
            // Fast Y reject for the whole shifted NFP.
            if nfp.bounds.max_y + py < -1e-6 || nfp.bounds.min_y + py > y_hi || nfp.bounds.max_x + px < -1e-6 {
                continue;
            }
            let step = if very_large && n > 16 { 2 } else { 1 };
            scanned += n / step;
            for k in (0..n).step_by(step) {
                let a = nfp.points[k];
                let b = nfp.points[(k + 1) % n];
                let ax = a.x + px;
                let ay = a.y + py;
                let bx = b.x + px;
                let by = b.y + py;
                if ax >= -1e-6 && ay >= -1e-6 && ay <= y_hi {
                    pts.push((ax.max(0.0), ay.clamp(0.0, max_y)));
                }
                // Wall intersections: y = 0, y = max_y, x = 0.
                let dy = by - ay;
                let dx = bx - ax;
                if dy.abs() > 1e-12 {
                    for wy in [0.0, max_y] {
                        let t = (wy - ay) / dy;
                        if t > 0.0 && t < 1.0 {
                            let ix = ax + t * dx;
                            if ix >= -1e-6 {
                                pts.push((ix.max(0.0), wy));
                            }
                        }
                    }
                }
                if dx.abs() > 1e-12 {
                    let t = (0.0 - ax) / dx;
                    if t > 0.0 && t < 1.0 {
                        let iy = ay + t * dy;
                        if iy >= -1e-6 && iy <= y_hi {
                            pts.push((0.0, iy.clamp(0.0, max_y)));
                        }
                    }
                }
                if !large_mode {
                    let len = dx.hypot(dy);
                    if len > var.w.min(var.h) * 0.4 {
                        let mx = (ax + bx) * 0.5;
                        let my = (ay + by) * 0.5;
                        if mx >= -1e-6 && my >= -1e-6 && my <= y_hi {
                            pts.push((mx.max(0.0), my.clamp(0.0, max_y)));
                        }
                    }
                }
            }
        }
    }

    // NFP-NFP edge crossings for exact pocket slots (bounded for large N).
    if !very_large {
        let max_cross_parts = if large_mode { 28 } else { active_nfps.len() };
        let start_i = active_nfps.len().saturating_sub(max_cross_parts);
        let mut cross_added = 0usize;
        let max_cross = if large_mode { 1200 } else { 6000 };
        'outer: for i in start_i..active_nfps.len() {
            let (px1, py1, ref nfps1) = active_nfps[i];
            for n1 in nfps1.iter() {
                if n1.points.len() > 44 || n1.bounds.max_y + py1 < -1e-6 || n1.bounds.min_y + py1 > y_hi {
                    continue;
                }
                for j in (i + 1)..active_nfps.len() {
                    let (px2, py2, ref nfps2) = active_nfps[j];
                    for n2 in nfps2.iter() {
                        if n2.points.len() > 44 {
                            continue;
                        }
                        if n1.bounds.max_x + px1 < n2.bounds.min_x + px2 - 1e-6
                            || n2.bounds.max_x + px2 < n1.bounds.min_x + px1 - 1e-6
                            || n1.bounds.max_y + py1 < n2.bounds.min_y + py2 - 1e-6
                            || n2.bounds.max_y + py2 < n1.bounds.min_y + py1 - 1e-6
                        {
                            continue;
                        }
                        scanned += n1.points.len() * n2.points.len();
                        for k in 0..n1.points.len() {
                            let u1 = n1.points[k];
                            let u2 = n1.points[(k + 1) % n1.points.len()];
                            let (ax1, ay1) = (u1.x + px1, u1.y + py1);
                            let (rx, ry) = (u2.x - u1.x, u2.y - u1.y);
                            for l in 0..n2.points.len() {
                                let v1 = n2.points[l];
                                let v2 = n2.points[(l + 1) % n2.points.len()];
                                let (bx1, by1) = (v1.x + px2, v1.y + py2);
                                let (sx, sy) = (v2.x - v1.x, v2.y - v1.y);
                                let denom = rx * sy - ry * sx;
                                if denom.abs() < 1e-11 {
                                    continue;
                                }
                                let t = ((bx1 - ax1) * sy - (by1 - ay1) * sx) / denom;
                                let u = ((bx1 - ax1) * ry - (by1 - ay1) * rx) / denom;
                                if t > -1e-7 && t < 1.0 + 1e-7 && u > -1e-7 && u < 1.0 + 1e-7 {
                                    let ix = ax1 + t * rx;
                                    let iy = ay1 + t * ry;
                                    if ix >= -1e-6 && iy >= -1e-6 && iy <= y_hi {
                                        pts.push((ix.max(0.0), iy.clamp(0.0, max_y)));
                                        cross_added += 1;
                                        if cross_added >= max_cross {
                                            break 'outer;
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
    }

    // Filter points strictly inside any NFP right away before scoring (try_place_variant validates on exit).
    scanned += pts.len() * active_nfps.len() / 4;
    if !very_large {
        pts.retain(|&(x, y)| {
            if x < -1e-6 || y < -1e-6 || y > y_hi {
                return false;
            }
            !active_nfps.iter().any(|&(px, py, ref nfps)| {
                nfps.iter().any(|nfp| {
                    let lx = x - px;
                    let ly = y - py;
                    lx > nfp.bounds.min_x + PLACEMENT_NOISE
                        && lx < nfp.bounds.max_x - PLACEMENT_NOISE
                        && ly > nfp.bounds.min_y + PLACEMENT_NOISE
                        && ly < nfp.bounds.max_y - PLACEMENT_NOISE
                        && point_strictly_in_poly(&nfp.points, lx, ly, PLACEMENT_NOISE)
                })
            })
        });
    } else {
        pts.retain(|&(x, y)| x >= -1e-6 && y >= -1e-6 && y <= y_hi);
    }

    crate::work::add(scanned + pts.len());
    pts
}

#[inline]
fn score_tuple(x: f64, y: f64, var: &StripVariant, cur_max_x: f64, mode: ScoreMode) -> (i64, i64, i64) {
    let q = |v: f64| (v * 1e5).round() as i64;
    let right = x + var.w;
    match mode {
        ScoreMode::MinMaxX => (q(right.max(cur_max_x)), q(x), q(y)),
        ScoreMode::LeftMost => (q(x), q(y), q(right)),
        ScoreMode::RightEdge => (q(right), q(y), q(x)),
        ScoreMode::TopLeft => (q(right.max(cur_max_x)), q(x), q(-y)),
    }
}

/// How `try_place_variant` looks for a place.
#[derive(Clone, Copy, PartialEq, Eq)]
enum Pass {
    /// Candidates as usual: thin ones once `THIN_CANDIDATES_FROM` parts are on.
    Usual,
    /// Every edge of every no-fit polygon, with the pocket crossings.
    Full,
    /// Right of everything, at the bottom: clear of every part by its box.
    RightOfAll,
}

fn try_place_variant(
    var: &StripVariant,
    strip_height: f64,
    placed: &[PlacedPart],
    skip_idx: Option<usize>,
    cur_max_x: f64,
    mode: ScoreMode,
    cache: &StripNfpCache,
    types: &[StripPartType],
    large_mode: bool,
    pass: Pass,
) -> Option<((i64, i64, i64), f64, f64)> {
    if var.h > strip_height + HEIGHT_TOL {
        return None;
    }
    let mut cands = match pass {
        Pass::Usual => {
            let thin = placed.len() >= THIN_CANDIDATES_FROM;
            collect_candidates(var, strip_height, placed, skip_idx, cache, large_mode, thin)
        }
        Pass::Full => collect_candidates(var, strip_height, placed, skip_idx, cache, large_mode, false),
        Pass::RightOfAll => {
            let right = placed
                .iter()
                .enumerate()
                .filter(|(i, _)| Some(*i) != skip_idx)
                .map(|(_, p)| p.x + p.w)
                .fold(0.0f64, f64::max);
            vec![(right, 0.0)]
        }
    };
    cands.sort_by(|&(ax, ay), &(bx, by)| {
        score_tuple(ax, ay, var, cur_max_x, mode).cmp(&score_tuple(bx, by, var, cur_max_x, mode))
    });
    for (x, y) in cands {
        let x = x.max(0.0);
        let y = y.clamp(0.0, (strip_height - var.h).max(0.0));
        if is_valid_strip_pos(var, x, y, strip_height, placed, skip_idx, types) {
            return Some((score_tuple(x, y, var, cur_max_x, mode), x, y));
        }
    }
    None
}

/// Places one part of `type_idx`: the best-scoring position over its allowed
/// variants. Only when no variant finds one does it look further, so every
/// placement the usual pass makes stays as it was:
/// - with thin candidates, again over every edge (they may have skipped the only
///   edges with room on them: five kinds of 35 discs as tall as the strip failed
///   every attempt and the run ended without an answer); the work counter pays;
/// - then right of everything, so a part that fits the strip's height is never lost.
pub(crate) fn place_part_strip(
    type_idx: usize,
    force_var: Option<usize>,
    allowed_vars: Option<&[usize]>,
    strip_height: f64,
    placed: &[PlacedPart],
    cur_max_x: f64,
    mode: ScoreMode,
    cache: &StripNfpCache,
    types: &[StripPartType],
    large_mode: bool,
) -> Option<PlacedPart> {
    let pt = &types[type_idx];
    let iter_indices: Vec<usize> = match (force_var, allowed_vars) {
        (Some(vi), _) => vec![vi.min(pt.variants.len() - 1)],
        (None, Some(list)) if !list.is_empty() => list.to_vec(),
        _ => (0..pt.variants.len()).collect(),
    };
    let thin = placed.len() >= THIN_CANDIDATES_FROM;
    let passes: &[Pass] = if thin {
        &[Pass::Usual, Pass::Full, Pass::RightOfAll]
    } else {
        &[Pass::Usual, Pass::RightOfAll]
    };
    for &pass in passes {
        let mut best: Option<((i64, i64, i64), usize, f64, f64)> = None;
        for &vi in &iter_indices {
            let var = &pt.variants[vi];
            if let Some((sc, x, y)) =
                try_place_variant(var, strip_height, placed, None, cur_max_x, mode, cache, types, large_mode, pass)
            {
                if best.is_none_or(|b| sc < b.0) {
                    best = Some((sc, vi, x, y));
                }
            }
        }
        if let Some((_, vi, x, y)) = best {
            let var = &pt.variants[vi];
            return Some(PlacedPart {
                type_idx,
                var_idx: vi,
                shape_id: var.shape_id,
                x,
                y,
                w: var.w,
                h: var.h,
            });
        }
    }
    None
}

fn slide_part(
    placed: &mut [PlacedPart],
    idx: usize,
    ax: f64,
    ay: f64,
    strip_height: f64,
    types: &[StripPartType],
) -> bool {
    let pl = &placed[idx];
    let var = &types[pl.type_idx].variants[pl.var_idx];
    let max_x_step = if ax < 0.0 { pl.x.max(0.0) } else { 0.0 };
    let max_y_step = if ay < 0.0 {
        pl.y.max(0.0)
    } else if ay > 0.0 {
        (strip_height - pl.h - pl.y).max(0.0)
    } else {
        0.0
    };
    let max_step = if ax != 0.0 && ay != 0.0 {
        max_x_step.min(max_y_step)
    } else if ax != 0.0 {
        max_x_step
    } else {
        max_y_step
    };
    if max_step <= 1e-4 {
        return false;
    }

    let ox = pl.x;
    let oy = pl.y;
    let mut lo = 0.0f64;
    let mut hi = max_step;
    if is_valid_strip_pos(var, ox + ax * hi, oy + ay * hi, strip_height, placed, Some(idx), types) {
        lo = hi;
    } else {
        for _ in 0..18 {
            let mid = 0.5 * (lo + hi);
            if is_valid_strip_pos(var, ox + ax * mid, oy + ay * mid, strip_height, placed, Some(idx), types) {
                lo = mid;
            } else {
                hi = mid;
            }
        }
    }
    if lo > 1e-4 {
        placed[idx].x = (ox + ax * lo).max(0.0);
        placed[idx].y = (oy + ay * lo).clamp(0.0, (strip_height - placed[idx].h).max(0.0));
        true
    } else {
        false
    }
}

pub(crate) fn compact_strip(placed: &mut [PlacedPart], strip_height: f64, types: &[StripPartType], passes: usize) {
    let n = placed.len();
    if n <= 1 {
        if let Some(p) = placed.first_mut() {
            p.x = 0.0;
            p.y = 0.0;
        }
        return;
    }
    for _ in 0..passes {
        let mut order: Vec<usize> = (0..n).collect();
        order.sort_by(|&a, &b| placed[a].x.total_cmp(&placed[b].x).then(placed[a].y.total_cmp(&placed[b].y)));
        let mut moved = false;
        for &idx in &order {
            moved |= slide_part(placed, idx, -1.0, 0.0, strip_height, types);
            moved |= slide_part(placed, idx, 0.0, -1.0, strip_height, types);
            if n < 200 {
                moved |= slide_part(placed, idx, -1.0, -1.0, strip_height, types);
                moved |= slide_part(placed, idx, -1.0, 1.0, strip_height, types);
            }
        }
        if !moved {
            break;
        }
    }
}

pub(crate) fn strip_width_of(placed: &[PlacedPart]) -> f64 {
    placed.iter().map(|p| p.x + p.w).fold(0.0, f64::max)
}

fn reinsert_strip(
    placed: &mut Vec<PlacedPart>,
    strip_height: f64,
    cache: &StripNfpCache,
    types: &[StripPartType],
    passes: usize,
    large_mode: bool,
    budget: &Budget,
) {
    for _ in 0..passes {
        if budget.out() {
            break;
        }
        let cur_w = strip_width_of(placed);
        // Prioritize parts closest to the right edge first.
        let mut order: Vec<usize> = (0..placed.len()).collect();
        order.sort_by(|&a, &b| (placed[b].x + placed[b].w).total_cmp(&(placed[a].x + placed[a].w)));
        let limit = order.len().min(if large_mode { 12 } else { 24 });
        let mut improved = false;
        for &idx in &order[..limit] {
            if budget.out() {
                break;
            }
            let old = placed[idx].clone();
            let old_right = old.x + old.w;
            // Only bother moving parts near the right frontier or big parts.
            if old_right < cur_w * 0.85 && idx > 8 {
                continue;
            }
            let others: Vec<PlacedPart> = placed
                .iter()
                .enumerate()
                .filter(|(j, _)| *j != idx)
                .map(|(_, p)| p.clone())
                .collect();
            let others_max_x = strip_width_of(&others);
            if let Some(cand) = place_part_strip(
                old.type_idx,
                None,
                None,
                strip_height,
                &others,
                others_max_x,
                ScoreMode::MinMaxX,
                cache,
                types,
                large_mode,
            ) {
                let new_w = others_max_x.max(cand.x + cand.w);
                if new_w < cur_w - 1e-4 || ((new_w - cur_w).abs() <= 1e-4 && cand.x + cand.w < old_right - 1e-2) {
                    placed[idx] = cand;
                    improved = true;
                }
            }
        }
        if !improved {
            break;
        }
        compact_strip(placed, strip_height, types, 3);
    }
}

/// A finished layout a seed may start from: width, parts, gene, mode.
type Start = (f64, Vec<PlacedPart>, Vec<(usize, Option<usize>)>, ScoreMode);

/// How many of the best distinct layouts seeds 2, 3, ... start from in turn.
const SEED_STARTS: usize = 4;

/// Keeps the few narrowest layouts of distinct widths, first come first kept.
fn add_start(starts: &mut Vec<Start>, w: f64, placed: &[PlacedPart], gene: &[(usize, Option<usize>)], mode: ScoreMode) {
    if starts.iter().any(|s| (s.0 - w).abs() < 1e-4) {
        return;
    }
    if starts.len() >= 2 * SEED_STARTS {
        let (wi, ww) = starts
            .iter()
            .enumerate()
            .map(|(i, s)| (i, s.0))
            .fold((0, f64::NEG_INFINITY), |a, b| if b.1 > a.1 { b } else { a });
        if w >= ww {
            return;
        }
        starts.remove(wi);
    }
    starts.push((w, placed.to_vec(), gene.to_vec(), mode));
}

/// Work units per vertex pair of a no-fit polygon build (calibrated on the kit
/// against the time of the pair tests).
const NFP_WORK: usize = 75;

/// Attempts per parallel batch: fixed, so where the budget runs out does not
/// depend on the machine.
const ATTEMPT_CHUNK: usize = 8;

/// Runs `f` over `items` in parallel and charges the summed work to `budget`.
fn run_parallel<T: Sync, R: Send>(budget: &Budget, items: &[T], f: impl Fn(&T) -> R + Sync) -> Vec<R> {
    budget.before_parallel();
    let out: Vec<(R, u64)> = items.par_iter().map(|it| measured(|| f(it))).collect();
    let work = out.iter().fold(0u64, |a, (_, w)| a.wrapping_add(*w));
    budget.after_parallel(work);
    out.into_iter().map(|(r, _)| r).collect()
}

fn run_attempt(
    gene: &[(usize, Option<usize>)],
    allowed_sets: Option<&[Vec<usize>]>,
    strip_height: f64,
    mode: ScoreMode,
    cache: &StripNfpCache,
    types: &[StripPartType],
    compact_passes: usize,
    large_mode: bool,
) -> (f64, Vec<PlacedPart>) {
    let mut placed: Vec<PlacedPart> = Vec::with_capacity(gene.len());
    let mut cur_max_x = 0.0f64;
    for &(type_idx, force_var) in gene {
        let mask = allowed_sets.map(|s| s[type_idx].as_slice());
        if let Some(p) = place_part_strip(
            type_idx,
            force_var,
            mask,
            strip_height,
            &placed,
            cur_max_x,
            mode,
            cache,
            types,
            large_mode,
        ) {
            cur_max_x = cur_max_x.max(p.x + p.w);
            placed.push(p);
        }
    }
    compact_strip(&mut placed, strip_height, types, compact_passes);
    (strip_width_of(&placed), placed)
}

fn verify_and_build_result(
    placed: &[PlacedPart],
    strip_height: f64,
    types: &[StripPartType],
) -> StripResult {
    let mut world_polys: Vec<Vec<SvgPoint>> = Vec::with_capacity(placed.len());
    let mut out_items: Vec<StripPlacement> = Vec::with_capacity(placed.len());
    let mut max_x = 0.0f64;
    let mut min_x = f64::INFINITY;
    let mut used_area = 0.0f64;

    for pl in placed {
        let pt = &types[pl.type_idx];
        let var = &pt.variants[pl.var_idx];
        let translation = [pl.x - var.rot_min.0, pl.y - var.rot_min.1];
        let world_outer = translate_points(&var.orig_local, pl.x, pl.y);
        if let Some(b) = bounds_of(&world_outer) {
            min_x = min_x.min(b.min_x);
            max_x = max_x.max(b.max_x);
        }
        used_area += var.orig_area;
        world_polys.push(world_outer.clone());
        out_items.push(StripPlacement {
            item_id: pt.item_id,
            rotation: var.rotation,
            translation,
            world_outer,
        });
    }

    // Shift everything flush to x = 0 based on actual original contours.
    if min_x.is_finite() && min_x.abs() > 1e-9 {
        for item in &mut out_items {
            item.translation[0] -= min_x;
            for p in &mut item.world_outer {
                p.x -= min_x;
            }
        }
        max_x -= min_x;
    }

    let strip_width = max_x.max(1e-9);
    let density = (used_area / (strip_width * strip_height)).clamp(0.0, 1.0);
    StripResult {
        strip_width,
        density,
        placements: out_items,
    }
}

/// Validates that no two original contours overlap strictly (`> 1e-3`).
pub(crate) fn orig_layout_valid(placed: &[PlacedPart], types: &[StripPartType]) -> bool {
    let worlds: Vec<(Bounds, Vec<SvgPoint>)> = placed
        .iter()
        .filter_map(|pl| {
            let var = &types[pl.type_idx].variants[pl.var_idx];
            let w = translate_points(&var.orig_local, pl.x, pl.y);
            bounds_of(&w).map(|b| (b, w))
        })
        .collect();
    for i in 0..worlds.len() {
        let (bi, wi) = &worlds[i];
        for (bj, wj) in &worlds[i + 1..] {
            if bi.max_x <= bj.min_x + 1e-4
                || bj.max_x <= bi.min_x + 1e-4
                || bi.max_y <= bj.min_y + 1e-4
                || bj.max_y <= bi.min_y + 1e-4
            {
                continue;
            }
            if polygons_overlap(wi, wj) {
                return false;
            }
        }
    }
    true
}

/// Whether two placed original contours overlap deeper than the placement noise,
/// the tolerance the search and SheetNest's own check allow. `polygons_overlap`
/// alone is stricter: it also flags parts that only touch.
fn overlap_beyond_noise(a: &[SvgPoint], b: &[SvgPoint]) -> bool {
    const SCALE: f64 = 1e5;
    if !polygons_overlap(a, b) {
        return false;
    }
    match nest_clip::try_intersection_paths_at_scale(&[a.to_vec()], &[b.to_vec()], SCALE) {
        None => true,
        // The search itself lays parts up to the noise deep, and a long sliver exactly
        // that deep measured over the limit in the last bits (stoika: 1 to 5 of 68
        // parts left off), so only twice the noise counts as a real overlap.
        Some(pieces) => pieces.iter().any(|p| crate::geom::bites_deeper_than_at_scale(p, 2.0 * PLACEMENT_NOISE, SCALE)),
    }
}

/// Keeps each part, in order, only if its original contour overlaps none kept
/// before by more than the placement noise.
fn drop_overlapping(placed: &mut Vec<PlacedPart>, types: &[StripPartType]) {
    let mut kept: Vec<(PlacedPart, Bounds, Vec<SvgPoint>)> = Vec::with_capacity(placed.len());
    for pl in placed.drain(..) {
        let var = &types[pl.type_idx].variants[pl.var_idx];
        let w = translate_points(&var.orig_local, pl.x, pl.y);
        let Some(b) = bounds_of(&w) else { continue };
        let clash = kept.iter().any(|(_, kb, kw)| {
            !(b.max_x <= kb.min_x + 1e-4
                || kb.max_x <= b.min_x + 1e-4
                || b.max_y <= kb.min_y + 1e-4
                || kb.max_y <= b.min_y + 1e-4)
                && overlap_beyond_noise(&w, kw)
        });
        if !clash {
            kept.push((pl, b, w));
        }
    }
    placed.extend(kept.into_iter().map(|(p, _, _)| p));
}

pub fn nest_strip(
    strip_height: f64,
    items: &[StripItem],
    config: &Config,
    mut on_progress: impl FnMut(f64, f64),
) -> Result<StripResult, NestError> {
    if !strip_height.is_finite() || strip_height <= 0.0 {
        return Err(NestError::NoSheets);
    }
    let total_demand: usize = items.iter().map(|i| i.demand as usize).sum();
    if total_demand == 0 {
        return Ok(StripResult {
            strip_width: 0.0,
            density: 0.0,
            placements: Vec::new(),
        });
    }

    let budget = Budget::new(config.work_limit);

    let (types, all_variants) = build_types(strip_height, items, config);
    if types.is_empty() {
        // No part fits the strip at an allowed angle: they are all left off, and the
        // host still gets an answer (an empty one) instead of none.
        eprintln!("rnest: no part fits the strip height at an allowed angle; all left off");
        return Ok(StripResult {
            strip_width: 0.0,
            density: 0.0,
            placements: Vec::new(),
        });
    }
    let total_area: f64 = types.iter().map(|t| t.area * t.demand as f64).sum();

    let cache = StripNfpCache::new(all_variants);
    budget.before_parallel();
    let warm_work = cache.warm();
    budget.after_parallel(warm_work);

    let mut base_expanded: Vec<usize> = Vec::with_capacity(total_demand);
    for (ti, t) in types.iter().enumerate() {
        for _ in 0..t.demand {
            base_expanded.push(ti);
        }
    }
    let n_parts = base_expanded.len();
    let large_mode = n_parts > 64;
    let very_large = n_parts >= 200;

    if very_large {
        let rows_cands = crate::rows::try_rows_strip(strip_height, &types, &cache, large_mode, &budget);
        if let Some((w, placed)) = rows_cands.into_iter().find(|(_, p)| p.len() == n_parts) {
            let dens = (total_area / (w.max(1e-9) * strip_height)).clamp(0.0, 1.0);
            if dens >= 0.70 && orig_layout_valid(&placed, &types) {
                on_progress(w, dens);
                return Ok(verify_and_build_result(&placed, strip_height, &types));
            }
        }
    }

    let mut sort_orders: Vec<Vec<usize>> = Vec::new();
    let mut by_area = base_expanded.clone();
    by_area.sort_by(|&a, &b| types[b].area.total_cmp(&types[a].area).then(a.cmp(&b)));
    sort_orders.push(by_area);

    let max_dim = |ti: usize| {
        types[ti]
            .variants
            .iter()
            .map(|v| v.w.max(v.h))
            .fold(0.0, f64::max)
    };
    let mut by_max_dim = base_expanded.clone();
    by_max_dim.sort_by(|&a, &b| max_dim(b).total_cmp(&max_dim(a)).then(a.cmp(&b)));
    if !sort_orders.contains(&by_max_dim) {
        sort_orders.push(by_max_dim);
    }

    let max_h = |ti: usize| types[ti].variants.iter().map(|v| v.h).fold(0.0, f64::max);
    let mut by_h = base_expanded.clone();
    by_h.sort_by(|&a, &b| max_h(b).total_cmp(&max_h(a)).then(a.cmp(&b)));
    if !sort_orders.contains(&by_h) {
        sort_orders.push(by_h);
    }

    let max_w = |ti: usize| types[ti].variants.iter().map(|v| v.w).fold(0.0, f64::max);
    let mut by_w = base_expanded.clone();
    by_w.sort_by(|&a, &b| max_w(b).total_cmp(&max_w(a)).then(a.cmp(&b)));
    if !sort_orders.contains(&by_w) {
        sort_orders.push(by_w);
    }

    let lock_tall = |ti: usize, aspect_only: bool| -> Option<usize> {
        let vars = &types[ti].variants;
        if vars.len() < 2 {
            return None;
        }
        if aspect_only {
            let v0 = &vars[0];
            let long = v0.w.max(v0.h);
            let short = v0.w.min(v0.h);
            if short <= 0.0 || long / short < 1.8 {
                return None;
            }
        }
        (0..vars.len()).max_by(|&i, &j| vars[i].h.total_cmp(&vars[j].h).then(j.cmp(&i)))
    };
    let lock_wide = |ti: usize, aspect_only: bool| -> Option<usize> {
        let vars = &types[ti].variants;
        if vars.len() < 2 {
            return None;
        }
        if aspect_only {
            let v0 = &vars[0];
            let long = v0.w.max(v0.h);
            let short = v0.w.min(v0.h);
            if short <= 0.0 || long / short < 1.8 {
                return None;
            }
        }
        (0..vars.len()).max_by(|&i, &j| vars[i].w.total_cmp(&vars[j].w).then(j.cmp(&i)))
    };

    let draft = config.max_iterations <= 150;
    let mut attempts: Vec<(Vec<(usize, Option<usize>)>, ScoreMode)> = Vec::new();
    let score_modes: &[ScoreMode] = if draft || very_large {
        &[ScoreMode::MinMaxX]
    } else {
        &[ScoreMode::MinMaxX, ScoreMode::LeftMost, ScoreMode::RightEdge]
    };

    for (oi, order) in sort_orders.iter().enumerate() {
        if very_large && oi >= 2 {
            continue;
        }
        let gene_free: Vec<(usize, Option<usize>)> = order.iter().map(|&t| (t, None)).collect();
        for &mode in score_modes {
            if draft && oi >= 2 {
                continue;
            }
            attempts.push((gene_free.clone(), mode));
        }
        if oi < 2 && (!very_large || types.iter().any(|t| t.variants.len() > 1)) {
            let g_tall: Vec<(usize, Option<usize>)> = order.iter().map(|&t| (t, lock_tall(t, false))).collect();
            let g_wide: Vec<(usize, Option<usize>)> = order.iter().map(|&t| (t, lock_wide(t, false))).collect();
            let g_asp_tall: Vec<(usize, Option<usize>)> = order.iter().map(|&t| (t, lock_tall(t, true))).collect();
            let g_asp_wide: Vec<(usize, Option<usize>)> = order.iter().map(|&t| (t, lock_wide(t, true))).collect();
            for g in [g_tall, g_wide, g_asp_tall, g_asp_wide] {
                if !attempts.iter().any(|(eg, em)| eg == &g && *em == ScoreMode::MinMaxX) {
                    attempts.push((g, ScoreMode::MinMaxX));
                }
            }
        }
    }

    // Seeded diversification when seed >= 2 or extra iterations remain.
    let mut rng = Rng::new(config.seed);
    if !draft && config.seed >= 2 {
        let mut type_ids: Vec<usize> = (0..types.len()).collect();
        let div_count = if very_large { 1 } else { 4 };
        for k in 0..div_count {
            let mut shuf_types = type_ids.clone();
            rng.shuffle(&mut shuf_types);
            let mut order = Vec::with_capacity(n_parts);
            if k % 2 == 0 {
                // Grouped by shuffled type order
                for &ti in &shuf_types {
                    for _ in 0..types[ti].demand {
                        order.push(ti);
                    }
                }
            } else {
                // Fully shuffled individual pieces
                order = sort_orders[0].clone();
                rng.shuffle(&mut order);
            }
            let gene: Vec<(usize, Option<usize>)> = order
                .iter()
                .map(|&ti| {
                    let vars = &types[ti].variants;
                    let lock = if vars.len() > 1 && rng.below(4) == 0 {
                        Some(rng.below(vars.len()))
                    } else {
                        None
                    };
                    (ti, lock)
                })
                .collect();
            let mode = match k % 3 {
                0 => ScoreMode::MinMaxX,
                1 => ScoreMode::LeftMost,
                _ => ScoreMode::TopLeft,
            };
            attempts.push((gene, mode));
        }
        let _ = &mut type_ids;
    }

    // Deduplicate attempts while preserving deterministic order.
    let mut uniq_attempts: Vec<(Vec<(usize, Option<usize>)>, ScoreMode)> = Vec::new();
    for (g, m) in attempts {
        if !uniq_attempts.iter().any(|(eg, em)| eg == &g && *em == m) {
            uniq_attempts.push((g, m));
        }
    }

    let compact_passes = if very_large {
        1
    } else if draft {
        2
    } else if large_mode {
        3
    } else {
        5
    };

    // Evaluate the constructive portfolio in parallel chunks of a fixed size, so the
    // work budget runs out at the same attempt whatever the number of threads.
    let chunk_size = ATTEMPT_CHUNK;
    let mut best: Option<(f64, Vec<PlacedPart>, Vec<(usize, Option<usize>)>, ScoreMode)> = None;
    let mut constructive_best: Option<(f64, Vec<(usize, Option<usize>)>, ScoreMode)> = None;
    // Seeds 2 and up start the improvement steps from another of the good
    // layouts, so a race of seeds tries several starts (seed 1 is unchanged).
    let diversify = !draft && !very_large && config.seed >= 2;
    let mut starts: Vec<Start> = Vec::new();

    for chunk in uniq_attempts.chunks(chunk_size) {
        if best.is_some() && budget.out() {
            break;
        }
        let results = run_parallel(&budget, chunk, |(gene, mode)| {
            run_attempt(gene, None, strip_height, *mode, &cache, &types, compact_passes, large_mode)
        });

        for ((gene, mode), (w, placed)) in chunk.iter().zip(results) {
            if placed.len() != n_parts {
                continue;
            }
            if diversify {
                add_start(&mut starts, w, &placed, gene, *mode);
            }
            if constructive_best.as_ref().is_none_or(|b| w < b.0 - 1e-6) {
                constructive_best = Some((w, gene.clone(), *mode));
            }
            if best.as_ref().is_none_or(|b| w < b.0 - 1e-6) {
                let dens = (total_area / (w.max(1e-9) * strip_height)).clamp(0.0, 1.0);
                on_progress(w, dens);
                best = Some((w, placed, gene.clone(), *mode));
            }
        }
    }

    // Restricted axial-only and OBB-only attempts for free-rotation jobs.
    if types.iter().any(|t| t.has_free_angles) && !budget.out() {
        let near = |a: f64, b: f64| -> bool {
            let d = (a - b).rem_euclid(360.0);
            d.min(360.0 - d) <= 1.5
        };
        let build_sets = |use_obb: bool| -> Vec<Vec<usize>> {
            types
                .iter()
                .map(|t| {
                    if !t.has_free_angles {
                        return (0..t.variants.len()).collect();
                    }
                    let base = if use_obb { t.obb_angle } else { 0.0 };
                    let v: Vec<usize> = t
                        .variants
                        .iter()
                        .enumerate()
                        .filter(|(_, var)| {
                            [0.0, 90.0, 180.0, 270.0]
                                .iter()
                                .any(|&s| near(var.rotation, base + s))
                        })
                        .map(|(i, _)| i)
                        .collect();
                    if v.is_empty() { (0..t.variants.len()).collect() } else { v }
                })
                .collect()
        };
        let axial_sets = build_sets(false);
        let obb_sets = build_sets(true);
        let mut restricted = Vec::new();
        for order in sort_orders.iter().take(2) {
            let g: Vec<(usize, Option<usize>)> = order.iter().map(|&t| (t, None)).collect();
            for mode in [ScoreMode::MinMaxX, ScoreMode::LeftMost] {
                restricted.push((g.clone(), mode, &axial_sets));
                if obb_sets != axial_sets {
                    restricted.push((g.clone(), mode, &obb_sets));
                }
            }
        }
        let results = run_parallel(&budget, &restricted, |(gene, mode, sets)| {
            run_attempt(gene, Some(sets.as_slice()), strip_height, *mode, &cache, &types, compact_passes, large_mode)
        });
        for ((gene, mode, _), (w, placed)) in restricted.into_iter().zip(results) {
            if placed.len() == n_parts {
                if diversify {
                    add_start(&mut starts, w, &placed, &gene, mode);
                }
                if constructive_best.as_ref().is_none_or(|b| w < b.0 - 1e-6) {
                    constructive_best = Some((w, gene.clone(), mode));
                }
                if best.as_ref().is_none_or(|b| w < b.0 - 1e-6) {
                    let dens = (total_area / (w.max(1e-9) * strip_height)).clamp(0.0, 1.0);
                    on_progress(w, dens);
                    best = Some((w, placed, gene, mode));
                }
            }
        }
    }

    // Regular 180-degree pair/row tiling & near-rectangular skyline candidates.
    if !budget.out() {
        if let Some((w, placed)) = crate::rows::try_skyline_strip(strip_height, &types, &cache, large_mode) {
            if diversify && placed.len() == n_parts {
                let g: Vec<(usize, Option<usize>)> = sort_orders[0].iter().map(|&t| (t, None)).collect();
                add_start(&mut starts, w, &placed, &g, ScoreMode::MinMaxX);
            }
            if placed.len() == n_parts && best.as_ref().is_none_or(|b| w < b.0 - 1e-6) {
                let dens = (total_area / (w.max(1e-9) * strip_height)).clamp(0.0, 1.0);
                on_progress(w, dens);
                let g = sort_orders[0].iter().map(|&t| (t, None)).collect();
                best = Some((w, placed, g, ScoreMode::MinMaxX));
            }
        }
        if !draft && !budget.out() {
            for (w, placed) in crate::rows::try_rows_strip(strip_height, &types, &cache, large_mode, &budget) {
                if diversify && placed.len() == n_parts {
                    let g: Vec<(usize, Option<usize>)> = sort_orders[0].iter().map(|&t| (t, None)).collect();
                    add_start(&mut starts, w, &placed, &g, ScoreMode::MinMaxX);
                }
                if placed.len() == n_parts && best.as_ref().is_none_or(|b| w < b.0 - 1e-6) {
                    let dens = (total_area / (w.max(1e-9) * strip_height)).clamp(0.0, 1.0);
                    on_progress(w, dens);
                    let g = sort_orders[0].iter().map(|&t| (t, None)).collect();
                    best = Some((w, placed, g, ScoreMode::MinMaxX));
                }
            }
        }
    }

    // Seed s >= 2 takes the ((s - 1) mod 4)-th best distinct layout as its start;
    // the best one stays the floor of what it returns.
    let mut floor: Option<(f64, Vec<PlacedPart>)> = None;
    if diversify && starts.len() > 1 {
        starts.sort_by(|a, b| a.0.total_cmp(&b.0));
        let k = ((config.seed - 1) % starts.len().min(SEED_STARTS) as u64) as usize;
        if k > 0 {
            let (w, placed, gene, mode) = starts.swap_remove(k);
            floor = best.take().map(|b| (b.0, b.1));
            constructive_best = Some((w, gene.clone(), mode));
            best = Some((w, placed, gene, mode));
        }
    }
    drop(starts);

    // Seeded local search perturbations around the best constructive gene.
    if !draft && !very_large && best.is_some() && !budget.out() {
        let mut extra_budget = if config.max_iterations > 400 { 32 } else { 16 };
        if n_parts > 40 {
            extra_budget = (extra_budget * 40 / n_parts).max(4);
        }
        let (base_gene, base_mode) = if let Some((_, g, m)) = &constructive_best {
            (g.clone(), *m)
        } else {
            let b = best.as_ref().unwrap();
            (b.2.clone(), b.3)
        };
        let mut mut_attempts = Vec::with_capacity(extra_budget);
        let mut seen_genes: HashMap<Vec<(usize, Option<usize>)>, ()> = HashMap::new();
        seen_genes.insert(base_gene.clone(), ());

        for step in 0..(extra_budget * 3) {
            if mut_attempts.len() >= extra_budget {
                break;
            }
            let mut g = if step % 3 == 0 {
                constructive_best
                    .as_ref()
                    .map_or_else(|| base_gene.clone(), |cb| cb.1.clone())
            } else {
                base_gene.clone()
            };
            let swaps = 1 + rng.below(3);
            for _ in 0..swaps {
                if g.len() >= 2 {
                    let i = rng.below(g.len());
                    let j = rng.below(g.len());
                    g.swap(i, j);
                }
            }
            let muts = 1 + rng.below(3);
            for _ in 0..muts {
                let i = rng.below(g.len());
                let vars = types[g[i].0].variants.len();
                if vars > 1 {
                    g[i].1 = if rng.below(3) == 0 {
                        None
                    } else {
                        Some(rng.below(vars))
                    };
                }
            }
            if seen_genes.insert(g.clone(), ()).is_none() {
                mut_attempts.push((g, base_mode));
            }
        }

        for chunk in mut_attempts.chunks(chunk_size) {
            if budget.out() {
                break;
            }
            let results = run_parallel(&budget, chunk, |(gene, mode)| {
                run_attempt(gene, None, strip_height, *mode, &cache, &types, compact_passes, large_mode)
            });
            for ((gene, mode), (w, placed)) in chunk.iter().zip(results) {
                if placed.len() != n_parts {
                    continue;
                }
                if constructive_best.as_ref().is_none_or(|b| w < b.0 - 1e-6) {
                    constructive_best = Some((w, gene.clone(), *mode));
                }
                if best.as_ref().is_none_or(|b| w < b.0 - 1e-6) {
                    let dens = (total_area / (w.max(1e-9) * strip_height)).clamp(0.0, 1.0);
                    on_progress(w, dens);
                    best = Some((w, placed, gene.clone(), *mode));
                }
            }
        }
    }

    // `place_part_strip` always finds a place for a part that fits the strip's
    // height, so every attempt is complete and this should never happen. Should it,
    // the first attempt's parts go out and the rest are left off: an answer with
    // fewer parts, never none (the host would lose the whole sheet).
    let best = best.or_else(|| {
        let gene: Vec<(usize, Option<usize>)> = sort_orders[0].iter().map(|&t| (t, None)).collect();
        let (w, placed) = run_attempt(&gene, None, strip_height, ScoreMode::MinMaxX, &cache, &types, compact_passes, large_mode);
        eprintln!("rnest: {} of {} part(s) could not be placed and are left off", n_parts - placed.len(), n_parts);
        (!placed.is_empty()).then_some((w, placed, gene, ScoreMode::MinMaxX))
    });
    let Some((_, mut best_placed, _, _)) = best else {
        return Err(NestError::Placement {
            part: "strip".into(),
            msg: "parts do not fit strip_height".into(),
        });
    };

    if !draft && !very_large && !budget.out() {
        let reinsert_passes = if config.max_iterations > 400 { 3 } else { 2 };
        let prev_w = strip_width_of(&best_placed);
        reinsert_strip(
            &mut best_placed,
            strip_height,
            &cache,
            &types,
            reinsert_passes,
            large_mode,
            &budget,
        );
        let new_w = strip_width_of(&best_placed);
        if new_w < prev_w - 1e-4 {
            let dens = (total_area / (new_w.max(1e-9) * strip_height)).clamp(0.0, 1.0);
            on_progress(new_w, dens);
        }
    }

    if !draft && n_parts <= 120 && !budget.out() {
        crate::shrink::shrink_and_separate(
            &mut best_placed,
            strip_height,
            total_area,
            &cache,
            &types,
            config.seed,
            config.max_iterations,
            &budget,
            &mut on_progress,
        );
    }

    // A seed that started elsewhere keeps its own layout only when it is narrower.
    // At the same width the host would get another layout for nothing, and when the
    // strip is longer than the sheet that only changes which parts fall off the end
    // (the door job: a 1915 strip instead of a panel, left off the second sheet).
    if let Some((fw, fp)) = floor {
        if fw <= strip_width_of(&best_placed) + 1e-6 {
            best_placed = fp;
        }
    }

    if !orig_layout_valid(&best_placed, &types) {
        // Should never happen (every position is tested on work_local ⊇ orig_local),
        // but a layout with an overlap must never leave the engine: the parts that
        // overlap one laid before them are left off, and the host lays them again.
        let before = best_placed.len();
        drop_overlapping(&mut best_placed, &types);
        if best_placed.len() < before {
            eprintln!("rnest: {} overlapping part(s) left off", before - best_placed.len());
        }
    }

    if std::env::var_os("RNEST_WORK_LOG").is_some() {
        eprintln!("rnest work: {}", budget.used());
    }
    Ok(verify_and_build_result(&best_placed, strip_height, &types))
}

#[cfg(test)]
mod tests {
    use super::{nest_strip, StripItem};
    use crate::Config;
    use nest_geom::SvgPoint;

    fn rect(w: f64, h: f64) -> Vec<SvgPoint> {
        vec![
            SvgPoint::new(0.0, 0.0),
            SvgPoint::new(w, 0.0),
            SvgPoint::new(w, h),
            SvgPoint::new(0.0, h),
        ]
    }

    #[test]
    fn touching_or_within_noise_is_not_an_overlap() {
        let a = rect(10.0, 10.0);
        let at = |dx: f64| -> Vec<SvgPoint> { rect(10.0, 10.0).iter().map(|p| SvgPoint::new(p.x + dx, p.y)).collect() };
        assert!(!super::overlap_beyond_noise(&a, &at(10.0)), "touching");
        assert!(!super::overlap_beyond_noise(&a, &at(10.0 - 5e-5)), "half the noise deep");
        assert!(!super::overlap_beyond_noise(&a, &at(10.0 - 1e-4)), "exactly the noise deep");
        assert!(super::overlap_beyond_noise(&a, &at(10.0 - 1e-3)), "ten times the noise deep");
        // A long sliver exactly the noise deep, as the search lays it on stoika.
        let long = rect(400.0, 10.0);
        let above: Vec<SvgPoint> = rect(400.0, 10.0).iter().map(|p| SvgPoint::new(p.x, p.y + 10.0 - 1e-4)).collect();
        assert!(!super::overlap_beyond_noise(&long, &above), "a 400 long sliver the noise deep");
    }

    #[test]
    fn a_part_within_the_height_tolerance_is_placed_and_a_taller_one_left_off() {
        // `build_types` and the placement checks once differed (1e-6 and 1e-7): a
        // part 5e-7 too tall was kept but never placed, and the run gave no answer.
        let job = |extra: f64| {
            vec![
                StripItem { id: 0, demand: 1, outer: rect(50.0, 100.0 + extra), allowed_orientations: Some(vec![0.0]) },
                StripItem { id: 1, demand: 6, outer: rect(30.0, 20.0), allowed_orientations: Some(vec![0.0, 90.0]) },
            ]
        };
        let cfg = Config { seed: 1, ..Config::default() };
        let res = nest_strip(100.0, &job(5e-7), &cfg, |_, _| {}).expect("a hair too tall");
        assert_eq!(res.placements.len(), 7, "the part within the tolerance was not placed");
        let res = nest_strip(100.0, &job(5e-4), &cfg, |_, _| {}).expect("clearly too tall");
        assert_eq!(res.placements.len(), 6);
        assert!(res.placements.iter().all(|p| p.item_id == 1), "a part taller than the strip went on");
        // Nothing fits: an empty answer, not an error.
        let only_tall = vec![StripItem { id: 0, demand: 2, outer: rect(50.0, 100.5), allowed_orientations: Some(vec![0.0]) }];
        let res = nest_strip(100.0, &only_tall, &cfg, |_, _| {}).expect("nothing fits");
        assert!(res.placements.is_empty());
    }

    #[test]
    fn many_discs_as_tall_as_the_strip_all_go_on() {
        // Five kinds of 35 twenty-gons, all but as tall as the strip. From 160
        // parts on, candidates take every other edge of a large no-fit polygon;
        // here those skipped the only places left, and every attempt failed.
        let disc = |r: f64| -> Vec<SvgPoint> {
            (0..20)
                .map(|i| {
                    let a = (9.0 + 18.0 * i as f64).to_radians();
                    SvgPoint::new(r * a.cos(), r * a.sin())
                })
                .collect()
        };
        let items: Vec<StripItem> = (0..5)
            .map(|k| StripItem { id: k, demand: 35, outer: disc(50.0 - 0.01 * k as f64), allowed_orientations: Some(vec![0.0]) })
            .collect();
        let cfg = Config { seed: 1, max_iterations: 300, ..Config::default() };
        let res = nest_strip(100.0, &items, &cfg, |_, _| {}).expect("nest_strip");
        assert_eq!(res.placements.len(), 175);
    }

    #[test]
    fn a_part_that_fits_only_at_a_forbidden_angle_is_left_off() {
        // 100 × 10 allowed only at 90°: 100 tall, the strip is 50. At 0° it
        // would fit, but 0° is not allowed.
        let items = vec![
            StripItem { id: 0, demand: 1, outer: rect(100.0, 10.0), allowed_orientations: Some(vec![90.0]) },
            StripItem { id: 1, demand: 3, outer: rect(20.0, 20.0), allowed_orientations: Some(vec![0.0]) },
        ];
        let cfg = Config { seed: 1, ..Config::default() };
        let res = nest_strip(50.0, &items, &cfg, |_, _| {}).expect("nest_strip");
        assert!(res.placements.iter().all(|p| p.item_id == 1), "the 100 × 10 part went on at a forbidden angle");
        assert_eq!(res.placements.len(), 3);
    }

    fn l_job() -> Vec<StripItem> {
        let l = vec![
            SvgPoint::new(0.0, 0.0),
            SvgPoint::new(200.0, 0.0),
            SvgPoint::new(200.0, 50.0),
            SvgPoint::new(50.0, 50.0),
            SvgPoint::new(50.0, 150.0),
            SvgPoint::new(0.0, 150.0),
        ];
        vec![StripItem { id: 0, demand: 12, outer: l, allowed_orientations: Some(vec![0.0, 90.0, 180.0, 270.0]) }]
    }

    fn run(threads: usize, work_limit: Option<u64>) -> Vec<(f64, [f64; 2])> {
        let cfg = Config { seed: 3, max_iterations: 300, work_limit, ..Config::default() };
        let pool = rayon::ThreadPoolBuilder::new().num_threads(threads).build().unwrap();
        let res = pool.install(|| nest_strip(490.0, &l_job(), &cfg, |_, _| {})).expect("nest_strip");
        res.placements.iter().map(|p| (p.rotation, p.translation)).collect()
    }

    #[test]
    fn a_spent_work_budget_gives_the_same_layout_on_any_number_of_threads() {
        for limit in [Some(200_000), Some(2_000_000), None] {
            let one = run(1, limit);
            assert_eq!(one.len(), 12);
            for threads in [2, 5, 8] {
                assert_eq!(run(threads, limit), one, "limit {limit:?}, {threads} threads");
            }
        }
    }
}
