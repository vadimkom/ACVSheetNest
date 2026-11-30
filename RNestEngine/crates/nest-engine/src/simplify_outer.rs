//! Conservative outer polygon simplification: reduces high-vertex-count
//! curves (arcs) to `<= max_verts` while guaranteeing `original ⊆ simplified`.
//! Any non-overlapping placement of simplified contours is therefore guaranteed
//! overlap-free for the original contours.

use nest_geom::convex::{clean_ccw, signed_area_ccw};
use nest_geom::{point_in_polygon, SvgPoint};

#[inline]
fn cross(o: SvgPoint, a: SvgPoint, b: SvgPoint) -> f64 {
    (a.x - o.x) * (b.y - o.y) - (a.y - o.y) * (b.x - o.x)
}

fn seg_dist(p: SvgPoint, a: SvgPoint, b: SvgPoint) -> f64 {
    let dx = b.x - a.x;
    let dy = b.y - a.y;
    let l2 = dx * dx + dy * dy;
    let t = if l2 > 0.0 {
        (((p.x - a.x) * dx + (p.y - a.y) * dy) / l2).clamp(0.0, 1.0)
    } else {
        0.0
    };
    (a.x + t * dx - p.x).hypot(a.y + t * dy - p.y)
}

fn point_in_tri_inclusive(p: SvgPoint, a: SvgPoint, b: SvgPoint, c: SvgPoint, eps: f64) -> bool {
    cross(a, b, p) >= -eps && cross(b, c, p) >= -eps && cross(c, a, p) >= -eps
}

fn segs_cross_or_touch(a1: SvgPoint, a2: SvgPoint, b1: SvgPoint, b2: SvgPoint, eps: f64) -> bool {
    let (ax0, ax1) = (a1.x.min(a2.x) - eps, a1.x.max(a2.x) + eps);
    let (ay0, ay1) = (a1.y.min(a2.y) - eps, a1.y.max(a2.y) + eps);
    let (bx0, bx1) = (b1.x.min(b2.x) - eps, b1.x.max(b2.x) + eps);
    let (by0, by1) = (b1.y.min(b2.y) - eps, b1.y.max(b2.y) + eps);
    if ax1 < bx0 || bx1 < ax0 || ay1 < by0 || by1 < ay0 {
        return false;
    }
    let o1 = cross(a1, a2, b1);
    let o2 = cross(a1, a2, b2);
    let o3 = cross(b1, b2, a1);
    let o4 = cross(b1, b2, a2);
    let s = |v: f64| if v.abs() <= eps { 0i8 } else if v > 0.0 { 1 } else { -1 };
    let (s1, s2, s3, s4) = (s(o1), s(o2), s(o3), s(o4));
    if s1 * s2 < 0 && s3 * s4 < 0 {
        return true;
    }
    if s1 == 0 && seg_dist(b1, a1, a2) <= eps { return true; }
    if s2 == 0 && seg_dist(b2, a1, a2) <= eps { return true; }
    if s3 == 0 && seg_dist(a1, b1, b2) <= eps { return true; }
    if s4 == 0 && seg_dist(a2, b1, b2) <= eps { return true; }
    false
}

fn proper_cross(a1: SvgPoint, a2: SvgPoint, b1: SvgPoint, b2: SvgPoint, eps: f64) -> bool {
    let (ax0, ax1) = (a1.x.min(a2.x), a1.x.max(a2.x));
    let (ay0, ay1) = (a1.y.min(a2.y), a1.y.max(a2.y));
    let (bx0, bx1) = (b1.x.min(b2.x), b1.x.max(b2.x));
    let (by0, by1) = (b1.y.min(b2.y), b1.y.max(b2.y));
    if ax1 < bx0 - eps || bx1 < ax0 - eps || ay1 < by0 - eps || by1 < ay0 - eps {
        return false;
    }
    let o1 = cross(a1, a2, b1);
    let o2 = cross(a1, a2, b2);
    let o3 = cross(b1, b2, a1);
    let o4 = cross(b1, b2, a2);
    ((o1 > eps && o2 < -eps) || (o1 < -eps && o2 > eps))
        && ((o3 > eps && o4 < -eps) || (o3 < -eps && o4 > eps))
}

#[derive(Clone, Copy)]
enum Move {
    RemoveConcave { idx: usize, area: f64 },
    MergeConvex { idx: usize, apex: SvgPoint, area: f64 },
}

impl Move {
    fn area(&self) -> f64 {
        match *self {
            Move::RemoveConcave { area, .. } | Move::MergeConvex { area, .. } => area,
        }
    }
}

/// Simplifies `poly` to at most `max_verts` vertices (when geometrically safe)
/// while guaranteeing `original ⊆ simplified`.
pub fn simplify_outer_conservative(poly: &[SvgPoint], max_verts: usize, max_tol: f64) -> Vec<SvgPoint> {
    let orig = clean_ccw(poly);
    if orig.len() <= max_verts || orig.len() <= 3 || max_tol <= 0.0 {
        return orig;
    }
    let orig_area = signed_area_ccw(&orig);
    if orig_area <= 1e-9 {
        return orig;
    }

    let (mut min_x, mut min_y, mut max_x, mut max_y) = (f64::INFINITY, f64::INFINITY, f64::NEG_INFINITY, f64::NEG_INFINITY);
    for &p in &orig {
        min_x = min_x.min(p.x);
        min_y = min_y.min(p.y);
        max_x = max_x.max(p.x);
        max_y = max_y.max(p.y);
    }
    let diag = (max_x - min_x).hypot(max_y - min_y).max(1.0);
    let eps = 1e-9 * diag * diag;
    let seg_eps = 1e-8 * diag;
    let max_added_area = orig_area * 0.015;
    let mut added_area = 0.0;
    let mut pts = orig.clone();

    while pts.len() > max_verts && pts.len() > 4 {
        let n = pts.len();
        let mut best: Option<Move> = None;

        for i in 0..n {
            let im1 = (i + n - 1) % n;
            let ip1 = (i + 1) % n;
            let ip2 = (i + 2) % n;
            let (pm1, p0, p1, p2) = (pts[im1], pts[i], pts[ip1], pts[ip2]);

            // Case 1: concave vertex p0 -> replace (pm1, p0, p1) with outer chord (pm1, p1).
            let cr_concave = cross(pm1, p0, p1);
            if cr_concave < -eps {
                let d = seg_dist(p0, pm1, p1);
                if d <= max_tol {
                    let area = 0.5 * (-cr_concave);
                    if best.is_none_or(|b| area < b.area()) && added_area + area <= max_added_area {
                        let any_inside = (0..n).any(|k| {
                            k != im1 && k != i && k != ip1 && point_in_tri_inclusive(pts[k], pm1, p1, p0, eps)
                        });
                        let any_cross = !any_inside && (0..n).any(|j| {
                            let jn = (j + 1) % n;
                            if j == im1 || j == i || j == ip1 || jn == im1 || jn == i || jn == ip1 {
                                return false;
                            }
                            segs_cross_or_touch(pm1, p1, pts[j], pts[jn], seg_eps)
                        });
                        if !any_inside && !any_cross {
                            best = Some(Move::RemoveConcave { idx: i, area });
                        }
                    }
                }
                continue;
            }

            // Case 2: convex edge (p0, p1) -> extend (pm1->p0) and (p2->p1) to outer apex M.
            let c1 = cr_concave;
            let c2 = cross(p0, p1, p2);
            if c1 > eps && c2 > eps {
                let d1x = p0.x - pm1.x;
                let d1y = p0.y - pm1.y;
                let d2x = p1.x - p2.x;
                let d2y = p1.y - p2.y;
                let l1 = d1x.hypot(d1y);
                let l2 = d2x.hypot(d2y);
                let det = -d1x * d2y + d1y * d2x;
                if det.abs() > 1e-7 * l1 * l2 {
                    let dvx = p1.x - p0.x;
                    let dvy = p1.y - p0.y;
                    let u1 = (-dvx * d2y + dvy * d2x) / det;
                    let u2 = (d1x * dvy - d1y * dvx) / det;
                    if u1 >= 0.0 && u2 >= 0.0 {
                        let apex = SvgPoint::new(p0.x + u1 * d1x, p0.y + u1 * d1y);
                        let d = seg_dist(apex, p0, p1);
                        let cr_ext = -cross(p0, p1, apex);
                        if d <= max_tol && cr_ext > 0.0 {
                            let area = 0.5 * cr_ext;
                            if best.is_none_or(|b| area < b.area()) && added_area + area <= max_added_area {
                                let any_inside = (0..n).any(|k| {
                                    k != im1
                                        && k != i
                                        && k != ip1
                                        && k != ip2
                                        && point_in_tri_inclusive(pts[k], p0, apex, p1, eps)
                                });
                                let any_cross = !any_inside && (0..n).any(|j| {
                                    let jn = (j + 1) % n;
                                    if j == im1 || j == i || j == ip1 {
                                        return false;
                                    }
                                    segs_cross_or_touch(p0, apex, pts[j], pts[jn], seg_eps)
                                        || segs_cross_or_touch(apex, p1, pts[j], pts[jn], seg_eps)
                                });
                                if !any_inside && !any_cross {
                                    best = Some(Move::MergeConvex { idx: i, apex, area });
                                }
                            }
                        }
                    }
                }
            }
        }

        match best {
            Some(Move::RemoveConcave { idx, area }) => {
                pts.remove(idx);
                added_area += area;
            }
            Some(Move::MergeConvex { idx, apex, area }) => {
                let n = pts.len();
                let next = (idx + 1) % n;
                pts[idx] = apex;
                pts.remove(next);
                added_area += area;
            }
            None => break,
        }
    }

    let pts = clean_ccw(&pts);
    if pts.len() < 3 || signed_area_ccw(&pts) <= orig_area * 0.999 {
        return orig;
    }

    // Strict verification: no simplified edge crosses any original edge,
    // and every original vertex and edge midpoint is inside or on the boundary of `pts`.
    if !verify_contains(&pts, &orig, diag) {
        return orig;
    }
    pts
}

fn on_or_inside(p: SvgPoint, container: &[SvgPoint], tol: f64) -> bool {
    if !matches!(point_in_polygon(p, container, (0.0, 0.0)), Some(false)) {
        return true;
    }
    for i in 0..container.len() {
        let a = container[i];
        let b = container[(i + 1) % container.len()];
        if seg_dist(p, a, b) <= tol {
            return true;
        }
    }
    false
}

fn verify_contains(outer: &[SvgPoint], inner: &[SvgPoint], diag: f64) -> bool {
    let tol = (1e-6 * diag).max(1e-6);
    let cross_eps = 1e-7 * diag;
    for i in 0..outer.len() {
        let o1 = outer[i];
        let o2 = outer[(i + 1) % outer.len()];
        // Self-intersection check on outer
        for j in (i + 2)..outer.len() {
            if i == 0 && j + 1 == outer.len() {
                continue;
            }
            if proper_cross(o1, o2, outer[j], outer[(j + 1) % outer.len()], cross_eps) {
                return false;
            }
        }
        // No outer edge crosses an inner edge
        for j in 0..inner.len() {
            if proper_cross(o1, o2, inner[j], inner[(j + 1) % inner.len()], cross_eps) {
                return false;
            }
        }
    }
    for i in 0..inner.len() {
        let a = inner[i];
        let b = inner[(i + 1) % inner.len()];
        if !on_or_inside(a, outer, tol) {
            return false;
        }
        let mid = SvgPoint::new((a.x + b.x) * 0.5, (a.y + b.y) * 0.5);
        if !on_or_inside(mid, outer, tol) {
            return false;
        }
    }
    true
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn circle_simplifies_and_strictly_contains_original() {
        let n = 200;
        let r = 50.0;
        let orig: Vec<SvgPoint> = (0..n)
            .map(|i| {
                let a = std::f64::consts::TAU * i as f64 / n as f64;
                SvgPoint::new(r * a.cos(), r * a.sin())
            })
            .collect();
        let simp = simplify_outer_conservative(&orig, 32, 0.5);
        assert!(simp.len() <= 32, "got {} verts", simp.len());
        assert!(verify_contains(&simp, &orig, 2.0 * r));
    }

    #[test]
    fn concave_arc_simplifies_and_strictly_contains_original() {
        // Rectangle with a semicircular concave bite on the top edge.
        let mut pts = vec![
            SvgPoint::new(0.0, 0.0),
            SvgPoint::new(100.0, 0.0),
            SvgPoint::new(100.0, 40.0),
        ];
        let steps = 40;
        for i in 0..=steps {
            let a = std::f64::consts::PI * i as f64 / steps as f64;
            pts.push(SvgPoint::new(50.0 + 25.0 * a.cos(), 40.0 - 25.0 * a.sin()));
        }
        pts.push(SvgPoint::new(0.0, 40.0));
        let simp = simplify_outer_conservative(&pts, 16, 0.5);
        assert!(simp.len() <= 16, "got {} verts", simp.len());
        assert!(verify_contains(&simp, &pts, 120.0));
    }
}
