// Проверка и оценка ответа движка по протоколу v2 (ENGINE_PROTOCOL_V2.md).
//
//   node tools/check2.mjs <job.json> <result.json> [--svg out.svg] [--json]
//
// Проверяется (п. 4–6 протокола):
//   1. каждая деталь из задания, угол разрешён, зеркало — только где можно;
//   2. каждой детали не больше max; min выполнен (иначе ответ должен быть status: "partial");
//   3. комплекты целые: n комплектов → каждой детали ровно n × её число;
//   4. деталь внутри листа (рамки или outline) не ближе margin к краю и к keep_out;
//   5. между деталями не меньше (зазор a + зазор b) / 2; деталь в отверстии другой — целиком в отверстии
//      и не ближе того же зазора к его кромке; наложение глубже tolerance — нарушение.
// Оценка (п. 5): min выполнены → площадь по ступеням приоритета 1…10 → площадь заполнителей → занятая длина.
//
// Код выхода: 0 — верно, 1 — нарушения, 2 — не прочитать файлы.
import fs from 'node:fs';

const args = process.argv.slice(2);
const flag = (name) => {
  const i = args.indexOf(name);
  if (i < 0) return null;
  const v = args[i + 1];
  args.splice(i, 2);
  return v;
};
const svgPath = flag('--svg');
const vsPath = flag('--vs');
const asJson = args.includes('--json');
const [jobPath, resPath] = args.filter((a) => !a.startsWith('--'));
if (!jobPath || !resPath) {
  console.error('usage: node tools/check2.mjs <job.json> <result.json> [--svg out.svg] [--json]');
  process.exit(2);
}
let job, res;
try {
  job = JSON.parse(fs.readFileSync(jobPath, 'utf8'));
  res = JSON.parse(fs.readFileSync(resPath, 'utf8'));
} catch (e) {
  console.error('не прочитать: ' + e.message);
  process.exit(2);
}

const TOL = job.tolerance ?? 1e-5;
const errors = [];
const sheet = job.sheet;
const W = sheet.width, H = sheet.height, M = sheet.margin ?? 0;
const items = new Map(job.items.map((it) => [it.id, it]));
const spacingOf = (it) => it.spacing ?? job.spacing ?? 0;

// ---------- геометрия ----------
const area = (p) => Math.abs(p.reduce((s, [x, y], i) => {
  const [px, py] = p[(i + p.length - 1) % p.length];
  return s + (px * y - x * py);
}, 0)) / 2;
const bbox = (p) => {
  let x0 = Infinity, y0 = Infinity, x1 = -Infinity, y1 = -Infinity;
  for (const [x, y] of p) { if (x < x0) x0 = x; if (x > x1) x1 = x; if (y < y0) y0 = y; if (y > y1) y1 = y; }
  return { x0, y0, x1, y1 };
};
const boxesApart = (a, b, d) => a.x1 + d < b.x0 || b.x1 + d < a.x0 || a.y1 + d < b.y0 || b.y1 + d < a.y0;
function inside(x, y, poly) { // чётность
  let c = false;
  for (let i = 0, j = poly.length - 1; i < poly.length; j = i++) {
    const [xi, yi] = poly[i], [xj, yj] = poly[j];
    if ((yi > y) !== (yj > y) && x < ((xj - xi) * (y - yi)) / (yj - yi) + xi) c = !c;
  }
  return c;
}
function segDist(px, py, ax, ay, bx, by) {
  const dx = bx - ax, dy = by - ay, l = dx * dx + dy * dy;
  let t = l > 0 ? ((px - ax) * dx + (py - ay) * dy) / l : 0;
  t = Math.max(0, Math.min(1, t));
  return Math.hypot(px - (ax + t * dx), py - (ay + t * dy));
}
const cross = (ax, ay, bx, by, cx, cy) => (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);
function segsCross(a, b, c, d) {
  const d1 = cross(c[0], c[1], d[0], d[1], a[0], a[1]), d2 = cross(c[0], c[1], d[0], d[1], b[0], b[1]);
  const d3 = cross(a[0], a[1], b[0], b[1], c[0], c[1]), d4 = cross(a[0], a[1], b[0], b[1], d[0], d[1]);
  return ((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) && ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0));
}
// наименьшее расстояние между контурами (0, если пересекаются); limit — дальше не нужно смотреть
function ringDist(p, q, limit) {
  const qb = bbox(q);
  let best = Infinity;
  for (let i = 0; i < p.length; i++) {
    const a = p[i], b = p[(i + 1) % p.length];
    const sb = { x0: Math.min(a[0], b[0]), y0: Math.min(a[1], b[1]), x1: Math.max(a[0], b[0]), y1: Math.max(a[1], b[1]) };
    if (boxesApart(sb, qb, limit)) continue;
    for (let j = 0; j < q.length; j++) {
      const c = q[j], d = q[(j + 1) % q.length];
      if (segsCross(a, b, c, d)) return 0;
      const m = Math.min(segDist(a[0], a[1], c[0], c[1], d[0], d[1]), segDist(b[0], b[1], c[0], c[1], d[0], d[1]),
        segDist(c[0], c[1], a[0], a[1], b[0], b[1]), segDist(d[0], d[1], a[0], a[1], b[0], b[1]));
      if (m < best) best = m;
    }
  }
  return best;
}
// глубже TOL внутри: точка внутри и дальше TOL от кромки
const deepInside = (pt, poly) => inside(pt[0], pt[1], poly) && ringDist([pt, pt], poly, TOL) > TOL;

// ---------- детали на листе ----------
function rotationAllowed(it, r) {
  const o = it.orientations;
  if (o === 'free' || o == null) return true;
  const norm = (a) => ((a % 360) + 360) % 360;
  const near = (a, b) => { const d = Math.abs(norm(a) - norm(b)); return Math.min(d, 360 - d) < 1e-6; };
  if (Array.isArray(o)) return o.some((a) => near(a, r));
  if (o.step) { const k = Math.round(norm(r) / o.step); return near(k * o.step, r); }
  return false;
}
function place(ring, p) {
  const r = ((p.rotation ?? 0) * Math.PI) / 180, c = Math.cos(r), s = Math.sin(r), f = p.mirror ? -1 : 1;
  return ring.map(([x, y]) => [(f * x) * c - y * s + p.x, (f * x) * s + y * c + p.y]);
}

const placements = res.placements ?? [];
const parts = [];
placements.forEach((p, k) => {
  const it = items.get(p.item);
  if (!it) { errors.push(`#${k}: нет детали ${p.item} в задании`); return; }
  if (!rotationAllowed(it, p.rotation ?? 0)) errors.push(`#${k}: угол ${p.rotation} не разрешён детали ${p.item}`);
  if (p.mirror && !it.mirror) errors.push(`#${k}: зеркало не разрешено детали ${p.item}`);
  const outer = place(it.shape.outer, p);
  const holes = (it.shape.holes ?? []).map((h) => place(h, p));
  parts.push({ k, it, outer, holes, bb: bbox(outer), sp: spacingOf(it), area: area(it.shape.outer) - (it.shape.holes ?? []).reduce((s, h) => s + area(h), 0) });
});

// ---------- счёт и комплекты ----------
const count = new Map();
for (const p of parts) count.set(p.it.id, (count.get(p.it.id) ?? 0) + 1);
let minOk = true;
for (const it of job.items) {
  const n = count.get(it.id) ?? 0;
  if (it.max != null && n > it.max) errors.push(`детали ${it.id}: ${n} при max ${it.max}`);
  if (n < (it.min ?? 0)) minOk = false;
}
if (!minOk && res.status !== 'partial') errors.push('min не выполнен, а status не "partial"');
for (const [ki, kit] of (job.kits ?? []).entries()) {
  const mem = Object.entries(kit.members).map(([id, k]) => [Number(id), k]);
  const sets = mem.map(([id, k]) => (count.get(id) ?? 0) / k);
  if (sets.some((s) => s !== sets[0]) || !Number.isInteger(sets[0])) {
    errors.push(`комплект ${ki} не целый: ${mem.map(([id]) => `${id}×${count.get(id) ?? 0}`).join(', ')}`);
  }
}

// ---------- лист ----------
const sheetRing = sheet.outline ?? [[0, 0], [W, 0], [W, H], [0, H]];
const keepOut = sheet.keep_out ?? [];
const bad = new Set();
for (const p of parts) {
  if (p.outer.some(([x, y]) => !inside(x, y, sheetRing) && ringDist([[x, y], [x, y]], sheetRing, TOL) > TOL)) {
    errors.push(`#${p.k} (деталь ${p.it.id}) вне листа`); bad.add(p.k); continue;
  }
  const dEdge = ringDist(p.outer, sheetRing, M);
  if (dEdge < M - TOL) { errors.push(`#${p.k} (деталь ${p.it.id}) у края листа ${dEdge.toFixed(4)} < поля ${M}`); bad.add(p.k); }
  for (const [z, ko] of keepOut.entries()) {
    const d = ringDist(p.outer, ko, M);
    const covered = ko.some((pt) => deepInside(pt, p.outer)) || p.outer.some((pt) => deepInside(pt, ko));
    if (covered || d < M - TOL) { errors.push(`#${p.k} (деталь ${p.it.id}) у запретной зоны ${z}: ${covered ? 'заходит' : d.toFixed(4)}`); bad.add(p.k); }
  }
}

// ---------- пары ----------
for (let i = 0; i < parts.length; i++) {
  for (let j = i + 1; j < parts.length; j++) {
    const A = parts[i], B = parts[j], gap = (A.sp + B.sp) / 2;
    if (boxesApart(A.bb, B.bb, gap)) continue;
    const check = (host, guest) => { // guest в отверстии host?
      if (!guest.outer.some((pt) => deepInside(pt, host.outer))) return null;
      for (const h of host.holes) {
        if (guest.outer.every(([x, y]) => inside(x, y, h) || ringDist([[x, y], [x, y]], h, TOL) <= TOL)) {
          const d = ringDist(guest.outer, h, gap);
          return d < gap - TOL ? `#${guest.k} в отверстии #${host.k}: зазор ${d.toFixed(4)} < ${gap}` : 'ok';
        }
      }
      return `#${guest.k} заходит в #${host.k}`;
    };
    const nested = check(A, B) ?? check(B, A);
    if (nested === 'ok') continue;
    if (nested) { errors.push(nested); bad.add(A.k); bad.add(B.k); continue; }
    const d = ringDist(A.outer, B.outer, gap);
    if (d < gap - TOL) {
      errors.push(`#${A.k}×#${B.k} (детали ${A.it.id}, ${B.it.id}): ${d === 0 ? 'наложение' : 'зазор ' + d.toFixed(4)} < ${gap}`);
      bad.add(A.k); bad.add(B.k);
    }
  }
}

// ---------- оценка ----------
const tiers = Array(10).fill(0);
let fillArea = 0, placedArea = 0;
for (const p of parts) {
  placedArea += p.area;
  if (p.it.max == null) fillArea += p.area;
  else tiers[Math.min(10, Math.max(1, p.it.priority ?? 5)) - 1] += p.area;
}
const xs = parts.flatMap((p) => [p.bb.x0, p.bb.x1]);
const used = !parts.length ? 0 : sheet.anchor === 'bottom_right' ? W - Math.min(...xs) : Math.max(...xs);
const sheetArea = area(sheetRing) - keepOut.reduce((s, k) => s + area(k), 0);
const byItem = Object.fromEntries([...count.entries()].sort((a, b) => a[0] - b[0]));
const score = { minOk, tiers: tiers.map((a) => Math.round(a)), fillArea: Math.round(fillArea), usedLength: +used.toFixed(3), utilization: +(placedArea / sheetArea).toFixed(4) };

if (svgPath) {
  const s = 800 / Math.max(W, H), path = (r) => 'M' + r.map(([x, y]) => `${(x * s).toFixed(2)},${((H - y) * s).toFixed(2)}`).join('L') + 'Z';
  const shapes = parts.map((p) => `<path d="${path(p.outer)} ${p.holes.map(path).join(' ')}" fill-rule="evenodd" fill="${bad.has(p.k) ? '#e33' : '#7ab'}" stroke="#234" stroke-width="0.5"><title>#${p.k} деталь ${p.it.id} ${placements[p.k].rotation}°</title></path>`);
  const svg = `<svg xmlns="http://www.w3.org/2000/svg" width="${W * s + 2}" height="${H * s + 2}"><path d="${path(sheetRing)} ${keepOut.map(path).join(' ')}" fill-rule="evenodd" fill="#eee" stroke="#000"/>${shapes.join('')}</svg>`;
  fs.writeFileSync(svgPath, svg);
}

// Сравнение двух оценок по п. 5: >0 — a лучше, <0 — хуже, 0 — вровень; why — на чём решилось.
function compare(a, b) {
  if (a.minOk !== b.minOk) return { d: a.minOk ? 1 : -1, why: 'min' };
  for (let t = 0; t < 10; t++) {
    const d = a.tiers[t] - b.tiers[t];
    if (Math.abs(d) > 0.5) return { d, why: `ступень ${t + 1}: ${d > 0 ? '+' : ''}${d}` };
  }
  const f = a.fillArea - b.fillArea;
  if (Math.abs(f) > 0.5) return { d: f, why: `заполнители ${f > 0 ? '+' : ''}${f}` };
  const u = b.usedLength - a.usedLength;
  if (Math.abs(u) > 1e-3) return { d: u, why: `длина ${u > 0 ? '−' : '+'}${Math.abs(u).toFixed(3)}` };
  return { d: 0, why: '' };
}
let vs = null;
if (vsPath) {
  const { execFileSync } = await import('node:child_process');
  let out;
  try {
    out = execFileSync(process.execPath, [process.argv[1], jobPath, vsPath, '--json']).toString();
  } catch (e) {
    out = e.stdout?.toString() ?? '';
  }
  const ref = JSON.parse(out);
  const c = compare(score, ref.score);
  vs = { verdict: c.d > 0 ? 'better' : c.d < 0 ? 'worse' : 'equal', why: c.why, refOk: ref.ok };
}

const ok = errors.length === 0;
if (asJson) {
  console.log(JSON.stringify({ ok, placed: parts.length, byItem, score, vs, errors }));
} else {
  const vsText = vs ? `  vs: ${{ better: 'ЛУЧШЕ', worse: 'хуже', equal: 'вровень' }[vs.verdict]}${vs.why ? ' (' + vs.why + ')' : ''}` : '';
  console.log(`${ok ? 'OK ' : 'BAD'}  placed ${parts.length} ${JSON.stringify(byItem)}  util ${(score.utilization * 100).toFixed(2)}%  used ${score.usedLength}  fill ${score.fillArea}  min ${minOk ? 'ok' : 'НЕТ'}${vsText}`);
  for (const e of errors.slice(0, 40)) console.log('  - ' + e);
  if (errors.length > 40) console.log(`  … ещё ${errors.length - 40}`);
}
process.exit(ok ? 0 : 1);
