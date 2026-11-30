//! Convex polygon decomposition (ear-clipping + Hertel-Mehlhorn merging),
//! exact O(n+m) convex Minkowski sum, and SAT penetration-depth testing.

use crate::SvgPoint;

/// Signed area in standard mathematical orientation (> 0 for CCW polygons).
pub fn signed_area_ccw(points: &[SvgPoint]) -> f64 {
    if points.len() < 3 {
        return 0.0;
    }
    let n = points.len();
    let mut sum = 0.0;
    for i in 0..n {
        let a = points[i];
        let b = points[(i + 1) % n];
        sum += a.x * b.y - b.x * a.y;
    }
    0.5 * sum
}

#[inline]
fn cross(o: SvgPoint, a: SvgPoint, b: SvgPoint) -> f64 {
    (a.x - o.x) * (b.y - o.y) - (a.y - o.y) * (b.x - o.x)
}

#[inline]
fn same_pt(a: SvgPoint, b: SvgPoint, tol: f64) -> bool {
    (a.x - b.x).abs() <= tol && (a.y - b.y).abs() <= tol
}

/// Remove consecutive duplicate / collinear vertices and orient CCW.
pub fn clean_ccw(points: &[SvgPoint]) -> Vec<SvgPoint> {
    let mut out: Vec<SvgPoint> = Vec::with_capacity(points.len());
    for &p in points {
        if let Some(&last) = out.last() {
            if (p.x - last.x).hypot(p.y - last.y) < 1e-9 {
                continue;
            }
        }
        out.push(p);
    }
    while out.len() > 1 {
        let first = out[0];
        let last = out[out.len() - 1];
        if (first.x - last.x).hypot(first.y - last.y) < 1e-9 {
            out.pop();
        } else {
            break;
        }
    }
    if out.len() < 3 {
        return out;
    }
    if signed_area_ccw(&out) < 0.0 {
        out.reverse();
    }
    // Remove collinear runs (keeping sharp turns).
    let mut i = 0;
    while out.len() >= 3 && i < out.len() {
        let n = out.len();
        let prev = out[(i + n - 1) % n];
        let curr = out[i];
        let next = out[(i + 1) % n];
        let l1 = (curr.x - prev.x).hypot(curr.y - prev.y);
        let l2 = (next.x - curr.x).hypot(next.y - curr.y);
        let c = cross(prev, curr, next);
        let d = (curr.x - prev.x) * (next.x - curr.x) + (curr.y - prev.y) * (next.y - curr.y);
        if c.abs() <= 1e-9 * l1 * l2 && d >= 0.0 {
            out.remove(i);
            i = i.saturating_sub(1);
        } else {
            i += 1;
        }
    }
    out
}

/// True if `pts` is a simple convex CCW polygon (no self-wrapping).
pub fn is_convex_ccw(pts: &[SvgPoint]) -> bool {
    let n = pts.len();
    if n < 3 {
        return false;
    }
    let mut has_pos = false;
    let mut y_reversals = 0usize;
    let mut prev_dy_sign = 0i8;
    for i in 0..n {
        let a = pts[i];
        let b = pts[(i + 1) % n];
        let c = pts[(i + 2) % n];
        let l1 = (b.x - a.x).hypot(b.y - a.y);
        let l2 = (c.x - b.x).hypot(c.y - b.y);
        let cr = cross(a, b, c);
        let tol = 1e-9 * (l1 * l2).max(1.0);
        if cr < -tol {
            return false;
        }
        if cr > tol {
            has_pos = true;
        }
        let dy = b.y - a.y;
        let sign = if dy > 1e-9 {
            1
        } else if dy < -1e-9 {
            -1
        } else {
            0
        };
        if sign != 0 {
            if prev_dy_sign != 0 && sign != prev_dy_sign {
                y_reversals += 1;
            }
            prev_dy_sign = sign;
        }
    }
    has_pos && y_reversals <= 2
}

fn point_in_tri(p: SvgPoint, a: SvgPoint, b: SvgPoint, c: SvgPoint, eps: f64) -> bool {
    let c1 = cross(a, b, p);
    let c2 = cross(b, c, p);
    let c3 = cross(c, a, p);
    c1 >= -eps && c2 >= -eps && c3 >= -eps
}

/// Decompose a simple polygon into convex CCW pieces (ear-clipping + Hertel-Mehlhorn).
/// Returns an empty Vec if the input is degenerate or self-intersecting.
pub fn convex_decompose(poly: &[SvgPoint]) -> Vec<Vec<SvgPoint>> {
    let pts = clean_ccw(poly);
    if pts.len() < 3 || signed_area_ccw(&pts) <= 1e-12 {
        return Vec::new();
    }
    if is_convex_ccw(&pts) {
        return vec![pts];
    }

    let (mut min_x, mut min_y, mut max_x, mut max_y) = (f64::INFINITY, f64::INFINITY, f64::NEG_INFINITY, f64::NEG_INFINITY);
    for &p in &pts {
        min_x = min_x.min(p.x);
        min_y = min_y.min(p.y);
        max_x = max_x.max(p.x);
        max_y = max_y.max(p.y);
    }
    let diag2 = ((max_x - min_x).powi(2) + (max_y - min_y).powi(2)).max(1.0);
    let area_eps = 1e-12 * diag2;

    let mut rem: Vec<usize> = (0..pts.len()).collect();
    let mut tris: Vec<Vec<SvgPoint>> = Vec::with_capacity(pts.len().saturating_sub(2));

    while rem.len() > 3 {
        let m = rem.len();
        let mut clipped = false;
        for i in 0..m {
            let ip = (i + m - 1) % m;
            let in_ = (i + 1) % m;
            let (ia, ib, ic) = (rem[ip], rem[i], rem[in_]);
            let (a, b, c) = (pts[ia], pts[ib], pts[ic]);
            if cross(a, b, c) <= area_eps {
                continue;
            }
            let contains_other = rem.iter().any(|&k| {
                k != ia && k != ib && k != ic && point_in_tri(pts[k], a, b, c, area_eps)
            });
            if contains_other {
                continue;
            }
            tris.push(vec![a, b, c]);
            rem.remove(i);
            clipped = true;
            break;
        }
        if !clipped {
            return Vec::new();
        }
    }
    if rem.len() == 3 {
        let tri = vec![pts[rem[0]], pts[rem[1]], pts[rem[2]]];
        if signed_area_ccw(&tri) > area_eps {
            tris.push(tri);
        }
    }
    if tris.is_empty() {
        return Vec::new();
    }

    // Hertel-Mehlhorn greedy merge of adjacent convex pieces sharing a diagonal.
    let mut pieces = tris;
    let merge_tol = 1e-8 * diag2.sqrt().max(1.0);
    'outer: loop {
        for i in 0..pieces.len() {
            for j in (i + 1)..pieces.len() {
                if let Some(merged) = try_merge_convex(&pieces[i], &pieces[j], merge_tol) {
                    pieces[i] = merged;
                    pieces.swap_remove(j);
                    continue 'outer;
                }
            }
        }
        break;
    }
    pieces
}

fn try_merge_convex(a: &[SvgPoint], b: &[SvgPoint], tol: f64) -> Option<Vec<SvgPoint>> {
    let na = a.len();
    let nb = b.len();
    for ia in 0..na {
        let a0 = a[ia];
        let a1 = a[(ia + 1) % na];
        for ib in 0..nb {
            let b0 = b[ib];
            let b1 = b[(ib + 1) % nb];
            // Shared diagonal runs a0->a1 in A and b0->b1 = a1->a0 in B.
            if same_pt(a0, b1, tol) && same_pt(a1, b0, tol) {
                let mut merged = Vec::with_capacity(na + nb - 2);
                for k in 1..=na {
                    merged.push(a[(ia + k) % na]);
                }
                for k in 2..nb {
                    merged.push(b[(ib + k) % nb]);
                }
                let cleaned = clean_ccw(&merged);
                if cleaned.len() >= 3 && is_convex_ccw(&cleaned) {
                    return Some(cleaned);
                }
            }
        }
    }
    None
}

/// Exact O(n + m) Minkowski sum A ⊕ B of two convex CCW polygons.
/// For outer NFP(A, B) = A ⊕ (-B), pass `-B` (which stays CCW).
pub fn convex_minkowski_sum(a: &[SvgPoint], b: &[SvgPoint]) -> Vec<SvgPoint> {
    let na = a.len();
    let nb = b.len();
    if na < 3 || nb < 3 {
        return Vec::new();
    }
    let lowest = |pts: &[SvgPoint]| -> usize {
        let mut best = 0;
        for (i, &p) in pts.iter().enumerate().skip(1) {
            if p.y < pts[best].y - 1e-12
                || ((p.y - pts[best].y).abs() <= 1e-12 && p.x < pts[best].x)
            {
                best = i;
            }
        }
        best
    };
    let ia0 = lowest(a);
    let ib0 = lowest(b);
    let mut i = 0usize;
    let mut j = 0usize;
    let mut out = Vec::with_capacity(na + nb);
    while i < na || j < nb {
        let pa = a[(ia0 + i) % na];
        let pb = b[(ib0 + j) % nb];
        out.push(SvgPoint::new(pa.x + pb.x, pa.y + pb.y));
        if i == na {
            j += 1;
            continue;
        }
        if j == nb {
            i += 1;
            continue;
        }
        let pa_next = a[(ia0 + i + 1) % na];
        let pb_next = b[(ib0 + j + 1) % nb];
        let eax = pa_next.x - pa.x;
        let eay = pa_next.y - pa.y;
        let ebx = pb_next.x - pb.x;
        let eby = pb_next.y - pb.y;
        let la = eax.hypot(eay);
        let lb = ebx.hypot(eby);
        let c = eax * eby - eay * ebx;
        let eps = 1e-11 * la * lb;
        if c > eps {
            i += 1;
        } else if c < -eps {
            j += 1;
        } else {
            // Parallel edges (check same direction dot >= 0)
            if eax * ebx + eay * eby >= 0.0 {
                i += 1;
                j += 1;
            } else if i < na {
                i += 1;
            } else {
                j += 1;
            }
        }
    }
    out
}

/// Separating Axis Theorem penetration depth for two convex polygons translated by
/// `(ax, ay)` and `(bx, by)`. Returns `0.0` when separated or merely touching.
pub fn convex_sat_penetration(
    a: &[SvgPoint],
    ax: f64,
    ay: f64,
    b: &[SvgPoint],
    bx: f64,
    by: f64,
) -> f64 {
    let (dx, dy) = (bx - ax, by - ay);
    let mut min_ov = f64::INFINITY;
    let mut check_axes = |poly: &[SvgPoint]| -> bool {
        let n = poly.len();
        for i in 0..n {
            let p = poly[i];
            let q = poly[(i + 1) % n];
            let ex = q.x - p.x;
            let ey = q.y - p.y;
            let len = ex.hypot(ey);
            if len <= 1e-12 {
                continue;
            }
            let nx = ey / len;
            let ny = -ex / len;
            let (mut min_a, mut max_a) = (f64::INFINITY, f64::NEG_INFINITY);
            for &v in a {
                let pr = v.x * nx + v.y * ny;
                min_a = min_a.min(pr);
                max_a = max_a.max(pr);
            }
            let (mut min_b, mut max_b) = (f64::INFINITY, f64::NEG_INFINITY);
            for &v in b {
                let pr = v.x * nx + v.y * ny;
                min_b = min_b.min(pr);
                max_b = max_b.max(pr);
            }
            let shift = dx * nx + dy * ny;
            min_b += shift;
            max_b += shift;
            let ov = max_a.min(max_b) - min_a.max(min_b);
            if ov <= 0.0 {
                return false;
            }
            if ov < min_ov {
                min_ov = ov;
            }
        }
        true
    };
    if !check_axes(a) || !check_axes(b) {
        return 0.0;
    }
    if min_ov.is_finite() { min_ov.max(0.0) } else { 0.0 }
}

/// Separating Axis Theorem overlap check for two convex polygons translated by `(ax, ay)` and `(bx, by)`.
/// Returns `true` only when penetration depth exceeds `tol` along every axis.
pub fn convex_sat_overlap_depth(
    a: &[SvgPoint],
    ax: f64,
    ay: f64,
    b: &[SvgPoint],
    bx: f64,
    by: f64,
    tol: f64,
) -> bool {
    convex_sat_penetration(a, ax, ay, b, bx, by) > tol
}

/// Convex hull in CCW order using Andrew's monotone chain.
pub fn convex_hull_ccw(pts: &[SvgPoint]) -> Vec<SvgPoint> {
    if pts.len() <= 2 {
        return pts.to_vec();
    }
    let mut sorted = pts.to_vec();
    sorted.sort_by(|a, b| a.x.total_cmp(&b.x).then(a.y.total_cmp(&b.y)));
    sorted.dedup_by(|a, b| (a.x - b.x).abs() <= 1e-11 && (a.y - b.y).abs() <= 1e-11);
    if sorted.len() <= 2 {
        return sorted;
    }
    let mut lower: Vec<SvgPoint> = Vec::with_capacity(sorted.len());
    for &p in &sorted {
        while lower.len() >= 2 && cross(lower[lower.len() - 2], lower[lower.len() - 1], p) <= 1e-12 {
            lower.pop();
        }
        lower.push(p);
    }
    let mut upper: Vec<SvgPoint> = Vec::with_capacity(sorted.len());
    for &p in sorted.iter().rev() {
        while upper.len() >= 2 && cross(upper[upper.len() - 2], upper[upper.len() - 1], p) <= 1e-12 {
            upper.pop();
        }
        upper.push(p);
    }
    lower.pop();
    upper.pop();
    lower.extend(upper);
    lower
}

/// Returns an angle in `[0, 90)` degrees that aligns the minimum-area oriented bounding box
/// of `pts` with the coordinate axes.
pub fn min_area_obb_angle_deg(pts: &[SvgPoint]) -> f64 {
    let hull = convex_hull_ccw(pts);
    if hull.len() < 3 {
        return 0.0;
    }
    let mut best_area = f64::INFINITY;
    let mut best_angle = 0.0f64;
    let n = hull.len();
    for i in 0..n {
        let a = hull[i];
        let b = hull[(i + 1) % n];
        let dx = b.x - a.x;
        let dy = b.y - a.y;
        if dx.hypot(dy) <= 1e-12 {
            continue;
        }
        let rot_deg = (-dy.atan2(dx)).to_degrees().rem_euclid(90.0);
        let rad = rot_deg.to_radians();
        let (s, c) = rad.sin_cos();
        let (mut min_x, mut min_y) = (f64::INFINITY, f64::INFINITY);
        let (mut max_x, mut max_y) = (f64::NEG_INFINITY, f64::NEG_INFINITY);
        for &p in &hull {
            let rx = p.x * c - p.y * s;
            let ry = p.x * s + p.y * c;
            min_x = min_x.min(rx);
            max_x = max_x.max(rx);
            min_y = min_y.min(ry);
            max_y = max_y.max(ry);
        }
        let area = (max_x - min_x) * (max_y - min_y);
        if area < best_area - 1e-9 {
            best_area = area;
            best_angle = rot_deg;
        }
    }
    best_angle
}

#[cfg(test)]
mod tests {
    use super::*;

    fn pt(x: f64, y: f64) -> SvgPoint {
        SvgPoint::new(x, y)
    }

    #[test]
    fn l_shape_decomposes_into_two_convex_pieces() {
        let l = vec![
            pt(0.0, 0.0),
            pt(20.0, 0.0),
            pt(20.0, 10.0),
            pt(10.0, 10.0),
            pt(10.0, 20.0),
            pt(0.0, 20.0),
        ];
        let pieces = convex_decompose(&l);
        assert_eq!(pieces.len(), 2, "L-shape should merge into 2 rectangles, got {}", pieces.len());
        let total_area: f64 = pieces.iter().map(|p| signed_area_ccw(p)).sum();
        assert!((total_area - 300.0).abs() < 1e-6);
    }

    #[test]
    fn concave_c_shape_decomposes_and_preserves_area() {
        // CW input should also work.
        let mut c = vec![
            pt(0.0, 0.0),
            pt(30.0, 0.0),
            pt(30.0, 10.0),
            pt(10.0, 10.0),
            pt(10.0, 20.0),
            pt(30.0, 20.0),
            pt(30.0, 30.0),
            pt(0.0, 30.0),
        ];
        c.reverse();
        let pieces = convex_decompose(&c);
        assert_eq!(pieces.len(), 3);
        let total_area: f64 = pieces.iter().map(|p| signed_area_ccw(p)).sum();
        assert!((total_area - 700.0).abs() < 1e-6);
    }

    #[test]
    fn convex_minkowski_nfp_matches_exact_area() {
        let a = vec![pt(0.0, 0.0), pt(10.0, 0.0), pt(10.0, 10.0), pt(0.0, 10.0)];
        let b = vec![pt(0.0, 0.0), pt(4.0, 0.0), pt(0.0, 3.0)];
        let neg_b: Vec<SvgPoint> = b.iter().map(|p| pt(-p.x, -p.y)).collect();
        let sum = convex_minkowski_sum(&a, &neg_b);
        // Area(A) + Area(B) + mixed terms: 100 + 6 + 10*4 + 10*3 = 176
        assert!((signed_area_ccw(&sum) - 176.0).abs() < 1e-6);
    }

    #[test]
    fn sat_respects_penetration_tolerance() {
        let sq = vec![pt(0.0, 0.0), pt(10.0, 0.0), pt(10.0, 10.0), pt(0.0, 10.0)];
        assert!(!convex_sat_overlap_depth(&sq, 0.0, 0.0, &sq, 10.0, 0.0, 1e-4));
        assert!(!convex_sat_overlap_depth(&sq, 0.0, 0.0, &sq, 9.99995, 0.0, 1e-4));
        assert!(convex_sat_overlap_depth(&sq, 0.0, 0.0, &sq, 9.99, 0.0, 1e-4));
        assert!((convex_sat_penetration(&sq, 0.0, 0.0, &sq, 8.5, 0.0) - 1.5).abs() < 1e-9);
    }

    #[test]
    fn obb_angle_realigns_rotated_rectangle() {
        let ang = 37.0f64.to_radians();
        let (s, c) = ang.sin_cos();
        let rot = |x: f64, y: f64| pt(x * c - y * s, x * s + y * c);
        let rect = vec![rot(0.0, 0.0), rot(40.0, 0.0), rot(40.0, 10.0), rot(0.0, 10.0)];
        let align = min_area_obb_angle_deg(&rect);
        let back = (37.0 + align).rem_euclid(90.0);
        assert!(back < 1e-6 || (90.0 - back) < 1e-6, "align={align}, 37+align mod 90 = {back}");
    }
}
