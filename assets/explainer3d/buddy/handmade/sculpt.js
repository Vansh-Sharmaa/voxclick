// The sculptor's tools, shared by every handmade object: solids described by distance and turned into a mesh, lofts, lathes, slabs,
// tubes, materials with a grain, and soft shadows baked in at the end.
import * as THREE from '../three.module.min.js';
import { mergeGeometries, toCreasedNormals } from '../BufferGeometryUtils.js';

export { THREE };
export const TAU = Math.PI * 2, { abs, min, max, sin, cos, sqrt, hypot, PI, exp, floor, atan2, pow } = Math;
export const V = (x = 0, y = 0, z = 0) => new THREE.Vector3(x, y, z);
export const clamp = (x, a = 0, b = 1) => x < a ? a : x > b ? b : x;
export const lerp = (a, b, t) => a + (b - a) * t;
export const smooth = (a, b, x) => { const t = clamp((x - a) / (b - a)); return t * t * (3 - 2 * t); };
export const bump = (x, middle, wide) => exp(-(((x - middle) / wide) ** 2));
/// The same "random" numbers every time.
export const dice = (seed = 1) => () => { seed = seed + 0x6D2B79F5 | 0; let t = Math.imul(seed ^ seed >>> 15, 1 | seed); t = t + Math.imul(t ^ t >>> 7, 61 | t) ^ t; return ((t ^ t >>> 14) >>> 0) / 4294967296; };
export const rgb = hex => { const c = new THREE.Color(hex); return [c.r, c.g, c.b]; };
export const mix = (a, b, t) => [lerp(a[0], b[0], t), lerp(a[1], b[1], t), lerp(a[2], b[2], t)];

const hash = (x, y, z) => { let h = Math.imul(x, 374761393) + Math.imul(y, 668265263) + Math.imul(z, 2147483647) | 0; h = Math.imul(h ^ h >>> 13, 1274126177); return ((h ^ h >>> 16) >>> 0) / 4294967296; };
/// Smooth noise, -1…1.
export function noise(x, y, z) {
  const i = floor(x), j = floor(y), k = floor(z); x -= i; y -= j; z -= k;
  x = x * x * (3 - 2 * x); y = y * y * (3 - 2 * y); z = z * z * (3 - 2 * z);
  const e = (a, b, t) => a + (b - a) * t;
  return e(e(e(hash(i, j, k), hash(i + 1, j, k), x), e(hash(i, j + 1, k), hash(i + 1, j + 1, k), x), y),
    e(e(hash(i, j, k + 1), hash(i + 1, j, k + 1), x), e(hash(i, j + 1, k + 1), hash(i + 1, j + 1, k + 1), x), y), z) * 2 - 1;
}

// Curves and outlines.

/// A smooth function through [x, value] pairs, looked up from a table.
export function curve(pairs) {
  const n = pairs.length, xs = pairs.map(p => p[0]), ys = pairs.map(p => p[1]), d = [], m = [];
  for (let i = 0; i < n - 1; i++) d.push((ys[i + 1] - ys[i]) / (xs[i + 1] - xs[i]));
  for (let i = 0; i < n; i++) m.push(i === 0 ? d[0] : i === n - 1 ? d[n - 2] : d[i - 1] * d[i] <= 0 ? 0 : 2 / (1 / d[i - 1] + 1 / d[i]));
  const N = 600, table = new Float32Array(N + 2), x0 = xs[0], span = xs[n - 1] - x0;
  for (let s = 0, i = 0; s <= N + 1; s++) {
    const x = min(x0 + span * s / N, xs[n - 1]);
    while (i < n - 2 && x > xs[i + 1]) i++;
    const h = xs[i + 1] - xs[i], t = (x - xs[i]) / h, t2 = t * t, t3 = t2 * t;
    table[s] = (2 * t3 - 3 * t2 + 1) * ys[i] + (t3 - 2 * t2 + t) * h * m[i] + (3 * t2 - 2 * t3) * ys[i + 1] + (t3 - t2) * h * m[i + 1];
  }
  return x => { const s = clamp((x - x0) / span) * N, i = floor(s); return table[i] + (table[i + 1] - table[i]) * (s - i); };
}
/// Points on a smooth line through the given ones ([x, y] or [x, y, z]). `closed` joins the end to the start.
export function through(points, steps = 8, closed = false, tension = 0.5) {
  const c = new THREE.CatmullRomCurve3(points.map(p => V(p[0], p[1], p[2] ?? 0)), closed, 'catmullrom', tension);
  const n = steps * (points.length - (closed ? 0 : 1)), out = [];
  for (let i = 0; i < n + (closed ? 0 : 1); i++) { const p = c.getPoint(i / n); out.push(points[0].length > 2 ? [p.x, p.y, p.z] : [p.x, p.y]); }
  return out;
}
/// A polygon with its corners rounded by `r` (one number, or one per corner).
export function rounded(points, r = 0.05, steps = 4, closed = true) {
  const out = [], n = points.length;
  points.forEach((p, i) => {
    const size = Array.isArray(r) ? r[i] : p[2] ?? r;
    if (!size || (!closed && (i === 0 || i === n - 1))) return out.push([p[0], p[1]]);
    const a = points[(i + n - 1) % n], b = points[(i + 1) % n];
    const la = hypot(a[0] - p[0], a[1] - p[1]), lb = hypot(b[0] - p[0], b[1] - p[1]), s = min(size, la * 0.48, lb * 0.48);
    const from = [p[0] + (a[0] - p[0]) / la * s, p[1] + (a[1] - p[1]) / la * s], to = [p[0] + (b[0] - p[0]) / lb * s, p[1] + (b[1] - p[1]) / lb * s];
    for (let k = 0; k <= steps; k++) { const t = k / steps, u = 1 - t; out.push([u * u * from[0] + 2 * u * t * p[0] + t * t * to[0], u * u * from[1] + 2 * u * t * p[1] + t * t * to[1]]); }
  });
  return out;
}
export const circle = (r, n = 32, x = 0, y = 0) => Array.from({ length: n }, (_, i) => [x + r * cos(i / n * TAU), y + r * sin(i / n * TAU)]);
/// The rubber band around points.
export function hull(points) {
  const p = points.slice().sort((a, b) => a[0] - b[0] || a[1] - b[1]), side = list => { const h = []; for (const q of list) { while (h.length > 1 && (h.at(-1)[0] - h.at(-2)[0]) * (q[1] - h.at(-2)[1]) - (h.at(-1)[1] - h.at(-2)[1]) * (q[0] - h.at(-2)[0]) <= 0) h.pop(); h.push(q); } h.pop(); return h; };
  return [...side(p), ...side(p.reverse())];
}
/// How far a point is from a polygon's edge: negative inside.
export function region(points) {
  const n = points.length, x = new Float64Array(n + 1), y = new Float64Array(n + 1);
  for (let i = 0; i <= n; i++) { x[i] = points[i % n][0]; y[i] = points[i % n][1]; }
  return (px, py) => {
    let best = Infinity, inside = false;
    for (let i = 0; i < n; i++) {
      const ex = x[i + 1] - x[i], ey = y[i + 1] - y[i], wx = px - x[i], wy = py - y[i];
      const t = clamp((wx * ex + wy * ey) / (ex * ex + ey * ey || 1)), dx = wx - ex * t, dy = wy - ey * t, d = dx * dx + dy * dy;
      if (d < best) best = d;
      if ((y[i] > py) !== (y[i + 1] > py) && px < ex * (py - y[i]) / ey + x[i]) inside = !inside;
    }
    return inside ? -sqrt(best) : sqrt(best);
  };
}
/// How far a point is from an open line.
export function near(points) {
  const n = points.length - 1;
  return (px, py) => {
    let best = Infinity;
    for (let i = 0; i < n; i++) {
      const [ax, ay] = points[i], ex = points[i + 1][0] - ax, ey = points[i + 1][1] - ay, wx = px - ax, wy = py - ay;
      const t = clamp((wx * ex + wy * ey) / (ex * ex + ey * ey || 1)), dx = wx - ex * t, dy = wy - ey * t;
      best = min(best, dx * dx + dy * dy);
    }
    return sqrt(best);
  };
}

// Solids by distance: every function takes x, y, z and says how far the surface is (negative inside).

export const smin = (a, b, k) => { const h = max(k - abs(a - b), 0) / k; return min(a, b) - h * h * k * 0.25; };
export const smax = (a, b, k) => { const h = max(k - abs(a - b), 0) / k; return max(a, b) + h * h * k * 0.25; };
export const ball = (x, y, z, cx, cy, cz, r) => sqrt((x - cx) ** 2 + (y - cy) ** 2 + (z - cz) ** 2) - r;
export const egg = (x, y, z, cx, cy, cz, rx, ry, rz) => {
  x = (x - cx) / rx; y = (y - cy) / ry; z = (z - cz) / rz;
  const k = sqrt(x * x + y * y + z * z), g = sqrt((x / rx) ** 2 + (y / ry) ** 2 + (z / rz) ** 2);
  return g < 1e-9 ? -min(rx, ry, rz) : k * (k - 1) / g;
};
export const brick = (x, y, z, cx, cy, cz, hx, hy, hz, r = 0) => {
  x = abs(x - cx) - hx + r; y = abs(y - cy) - hy + r; z = abs(z - cz) - hz + r;
  return sqrt(max(x, 0) ** 2 + max(y, 0) ** 2 + max(z, 0) ** 2) + min(max(x, y, z), 0) - r;
};
/// A limb from a to b, as thick as ra at one end and rb at the other.
export const limb = (x, y, z, ax, ay, az, bx, by, bz, ra, rb = ra) => {
  const ex = bx - ax, ey = by - ay, ez = bz - az, wx = x - ax, wy = y - ay, wz = z - az;
  const t = clamp((wx * ex + wy * ey + wz * ez) / (ex * ex + ey * ey + ez * ez));
  return sqrt((wx - ex * t) ** 2 + (wy - ey * t) ** 2 + (wz - ez * t) ** 2) - ra - (rb - ra) * t;
};
/// A limb through many points [x, y, z, radius], smooth along the way.
export function vine(points, steps = 6) {
  const c = new THREE.CatmullRomCurve3(points.map(p => V(p[0], p[1], p[2]))), n = steps * (points.length - 1), r = curve(points.map((p, i) => [i, p[3]]));
  const a = new Float64Array((n + 1) * 4), lo = [Infinity, Infinity, Infinity], hi = [-Infinity, -Infinity, -Infinity];
  for (let i = 0; i <= n; i++) {
    const p = c.getPoint(i / n), w = r(i / steps);
    [p.x, p.y, p.z, w].forEach((v, k) => { a[i * 4 + k] = v; if (k < 3) { lo[k] = min(lo[k], v - w); hi[k] = max(hi[k], v + w); } });
  }
  return (x, y, z) => {
    // Far away, the box around it is close enough.
    const ox = max(lo[0] - x, 0, x - hi[0]), oy = max(lo[1] - y, 0, y - hi[1]), oz = max(lo[2] - z, 0, z - hi[2]), out = ox * ox + oy * oy + oz * oz;
    if (out > 0.16) return sqrt(out) + 0.05;
    let best = Infinity;
    for (let i = 0; i < n * 4; i += 4) {
      const ex = a[i + 4] - a[i], ey = a[i + 5] - a[i + 1], ez = a[i + 6] - a[i + 2], wx = x - a[i], wy = y - a[i + 1], wz = z - a[i + 2];
      const t = clamp((wx * ex + wy * ey + wz * ez) / (ex * ex + ey * ey + ez * ez || 1));
      const d = sqrt((wx - ex * t) ** 2 + (wy - ey * t) ** 2 + (wz - ez * t) ** 2) - a[i + 3] - (a[i + 7] - a[i + 3]) * t;
      if (d < best) best = d;
    }
    return best;
  };
}

/// Turns a solid into a mesh (dual contouring: flat faces stay flat and edges stay sharp). `cell` is the size of the smallest detail.
/// `color(x, y, z, nx, ny, nz)` gives [r, g, b]. `drop(x, y, z)` leaves out what nobody sees, like the inside of a shell. `mirror`: left and right are the same, so only half is worked out.
export function carve(sdf, { from, to, cell, mirror = false, color = null, slack = 1.6, sharp = 0.86, drop = null }) {
  if (mirror) from = [-to[0], from[1], from[2]];
  const nx = Math.ceil((to[0] - from[0]) / cell), ny = Math.ceil((to[1] - from[1]) / cell), nz = Math.ceil((to[2] - from[2]) / cell);
  const h = mirror ? (to[0] - from[0]) / nx : cell, [x0, y0, z0] = from, sx = nx + 1, sy = ny + 1, sz = nz + 1, sxy = sx * sy;
  const vals = new Float32Array(sxy * sz).fill(NaN);
  const val = (i, j, k) => {
    const n = i + sx * j + sxy * k; let v = vals[n];
    if (v !== v) { v = sdf(x0 + i * h, y0 + j * h, z0 + k * h) || 1e-7; vals[n] = v; if (mirror) vals[nx - i + sx * j + sxy * k] = v; }
    return v;
  };
  const e = h * 0.2, g = [0, 0, 0];
  const slope = (x, y, z) => {
    const a = sdf(x + e, y - e, z - e), b = sdf(x - e, y - e, z + e), c = sdf(x - e, y + e, z - e), d = sdf(x + e, y + e, z + e);
    let gx = a - b - c + d, gy = -a - b + c + d, gz = -a + b - c + d; const l = sqrt(gx * gx + gy * gy + gz * gz) || 1;
    g[0] = gx / l; g[1] = gy / l; g[2] = gz / l;
  };
  // Where each grid edge meets the surface, and which way the surface faces there.
  const edges = new Int32Array(sxy * sz * 3), hits = [0, 0, 0, 0, 0, 0];
  const hit = (i, j, k, axis) => {
    const n = (i + sx * j + sxy * k) * 3 + axis; let at = edges[n];
    if (at) return at;
    const a = val(i, j, k), b = val(i + (axis === 0), j + (axis === 1), k + (axis === 2));
    let t = a / (a - b);
    const x = x0 + i * h, y = y0 + j * h, z = z0 + k * h, px = axis === 0 ? 1 : 0, py = axis === 1 ? 1 : 0, pz = axis === 2 ? 1 : 0;
    const m = sdf(x + px * t * h, y + py * t * h, z + pz * t * h);
    if ((m < 0) === (a < 0)) t += (1 - t) * m / (m - b); else t *= a / (a - m);
    if (!(t >= 0 && t <= 1)) t = 0.5;
    const X = x + px * t * h, Y = y + py * t * h, Z = z + pz * t * h;
    slope(X, Y, Z);
    at = edges[n] = hits.length; hits.push(X, Y, Z, g[0], g[1], g[2]);
    return at;
  };
  const cells = new Int32Array(sxy * sz), pos = [0, 0, 0], normal = [0, 0, 0], sharpAt = [0], active = [];
  const B = 6, reach = slack * h * B * 0.87;
  const EDGES = [[0, 0, 0, 0], [0, 1, 0, 0], [0, 0, 1, 0], [0, 1, 1, 0], [0, 0, 0, 1], [1, 0, 0, 1], [0, 0, 1, 1], [1, 0, 1, 1], [0, 0, 0, 2], [1, 0, 0, 2], [0, 1, 0, 2], [1, 1, 0, 2]];
  const found = [];
  for (let bk = 0; bk < nz; bk += B) for (let bj = 0; bj < ny; bj += B) for (let bi = 0; bi < nx; bi += B) {
    if (abs(sdf(x0 + (bi + B / 2) * h, y0 + (bj + B / 2) * h, z0 + (bk + B / 2) * h)) > reach) continue;
    for (let k = bk; k < min(bk + B, nz); k++) for (let j = bj; j < min(bj + B, ny); j++) for (let i = bi; i < min(bi + B, nx); i++) {
      const s = val(i, j, k) < 0;
      if ((val(i + 1, j, k) < 0) === s && (val(i, j + 1, k) < 0) === s && (val(i + 1, j + 1, k) < 0) === s && (val(i, j, k + 1) < 0) === s && (val(i + 1, j, k + 1) < 0) === s
        && (val(i, j + 1, k + 1) < 0) === s && (val(i + 1, j + 1, k + 1) < 0) === s) continue;
      found.length = 0;
      let mx = 0, my = 0, mz = 0;
      for (const [di, dj, dk, axis] of EDGES) {
        const a = val(i + di, j + dj, k + dk) < 0, b = val(i + di + (axis === 0), j + dj + (axis === 1), k + dk + (axis === 2)) < 0;
        if (a === b) continue;
        const at = hit(i + di, j + dj, k + dk, axis); found.push(at); mx += hits[at]; my += hits[at + 1]; mz += hits[at + 2];
      }
      const n = found.length; mx /= n; my /= n; mz /= n;
      // The point that fits all the tangent planes best.
      const R = 0.03 * n; let axx = R, axy = 0, axz = 0, ayy = R, ayz = 0, azz = R, bx = 0, by = 0, bz = 0, flat = 1;
      const [fx, fy, fz] = [hits[found[0] + 3], hits[found[0] + 4], hits[found[0] + 5]];
      for (const at of found) {
        const a = hits[at + 3], b = hits[at + 4], c = hits[at + 5], d = a * (hits[at] - mx) + b * (hits[at + 1] - my) + c * (hits[at + 2] - mz);
        axx += a * a; axy += a * b; axz += a * c; ayy += b * b; ayz += b * c; azz += c * c; bx += a * d; by += b * d; bz += c * d;
        flat = min(flat, a * fx + b * fy + c * fz);
      }
      const c0 = ayy * azz - ayz * ayz, c1 = axz * ayz - axy * azz, c2 = axy * ayz - axz * ayy, det = axx * c0 + axy * c1 + axz * c2;
      const lim = h * 0.55, X = x0 + (i + 0.5) * h, Y = y0 + (j + 0.5) * h, Z = z0 + (k + 0.5) * h;
      const px = clamp(mx + (c0 * bx + c1 * by + c2 * bz) / det, X - lim, X + lim);
      const py = clamp(my + (c1 * bx + (axx * azz - axz * axz) * by + (axy * axz - axx * ayz) * bz) / det, Y - lim, Y + lim);
      const pz = clamp(mz + (c2 * bx + (axy * axz - axx * ayz) * by + (axx * ayy - axy * axy) * bz) / det, Z - lim, Z + lim);
      cells[i + sx * j + sxy * k] = pos.length / 3; active.push(i, j, k);
      pos.push(px, py, pz); sharpAt.push(flat < sharp ? 1 : 0);
      if (flat < sharp) normal.push(0, 0, 0); else { slope(px, py, pz); normal.push(g[0], g[1], g[2]); }
    }
  }
  const index = [];
  const split = (v, cx, cy, cz) => {
    if (!sharpAt[v]) return v;
    const x = pos[v * 3], y = pos[v * 3 + 1], z = pos[v * 3 + 2];
    slope(x + (cx - x) * 0.6, y + (cy - y) * 0.6, z + (cz - z) * 0.6);
    pos.push(x, y, z); normal.push(g[0], g[1], g[2]); sharpAt.push(0);
    return pos.length / 3 - 1;
  };
  const quad = (a, b, c, d) => {
    if (!a || !b || !c || !d) return;
    const P = pos, m = i => (P[a * 3 + i] + P[b * 3 + i] + P[c * 3 + i] + P[d * 3 + i]) / 4, X = m(0), Y = m(1), Z = m(2);
    if (drop && drop(X, Y, Z)) return;
    const far = (p, q) => (P[p * 3] - P[q * 3]) ** 2 + (P[p * 3 + 1] - P[q * 3 + 1]) ** 2 + (P[p * 3 + 2] - P[q * 3 + 2]) ** 2, one = far(a, c) <= far(b, d);
    a = split(a, X, Y, Z); b = split(b, X, Y, Z); c = split(c, X, Y, Z); d = split(d, X, Y, Z);
    if (one) index.push(a, b, c, a, c, d); else index.push(b, c, d, b, d, a);
  };
  for (let n = 0; n < active.length; n += 3) {
    const i = active[n], j = active[n + 1], k = active[n + 2], c = i + sx * j + sxy * k, s = vals[c] < 0;
    if (j && k && (vals[c + 1] < 0) !== s) { const q = [cells[c - sx - sxy], cells[c - sxy], cells[c], cells[c - sx]]; s ? quad(q[0], q[1], q[2], q[3]) : quad(q[3], q[2], q[1], q[0]); }
    if (i && k && (vals[c + sx] < 0) !== s) { const q = [cells[c - 1 - sxy], cells[c - 1], cells[c], cells[c - sxy]]; s ? quad(q[0], q[1], q[2], q[3]) : quad(q[3], q[2], q[1], q[0]); }
    if (i && j && (vals[c + sxy] < 0) !== s) { const q = [cells[c - 1 - sx], cells[c - sx], cells[c], cells[c - 1]]; s ? quad(q[0], q[1], q[2], q[3]) : quad(q[3], q[2], q[1], q[0]); }
  }
  const out = new THREE.BufferGeometry();
  out.setAttribute('position', new THREE.BufferAttribute(new Float32Array(pos), 3));
  out.setAttribute('normal', new THREE.BufferAttribute(new Float32Array(normal), 3));
  if (color) tint(out, color);
  out.setIndex(index);
  return out;
}
/// Which way a solid's surface faces at a point.
export function facing(sdf, x, y, z, e = 0.004) {
  const a = sdf(x + e, y - e, z - e), b = sdf(x - e, y - e, z + e), c = sdf(x - e, y + e, z - e), d = sdf(x + e, y + e, z + e);
  return V(a - b - c + d, -a - b + c + d, -a + b - c + d).normalize();
}
/// Moves a point onto a solid's surface.
export function settle(sdf, p, lift = 0, steps = 6) {
  p = V(...p);
  const e = 0.004;
  for (let i = 0; i < steps; i++) {
    // Not every solid measures true distances, so the slope says how far to go.
    const n = facing(sdf, p.x, p.y, p.z), d = sdf(p.x, p.y, p.z), slope = (sdf(p.x + n.x * e, p.y + n.y * e, p.z + n.z * e) - d) / e;
    p.addScaledVector(n, -clamp(d / clamp(slope, 0.3, 1.5) - lift, -0.2, 0.2));
  }
  return p;
}
/// A thin line drawn on a solid: a seam between plates, a stitch line, a vein. Points are [x, y, z] near the surface.
export function seam(sdf, points, width = 0.012, { steps = 6, lift = 0.0025, closed = false, tension = 0 } = {}) {
  const line = through(points, steps, closed, tension).map(p => settle(sdf, p, lift)), n = line.length, pos = [], normal = [], index = [];
  line.forEach((p, i) => {
    const a = line[closed ? (i + n - 1) % n : max(i - 1, 0)], b = line[closed ? (i + 1) % n : min(i + 1, n - 1)], up = facing(sdf, p.x, p.y, p.z), side = b.clone().sub(a).cross(up).normalize();
    const w = width / 2 * (closed || (i && i < n - 1) ? 1 : 0.2);
    for (const s of [1, -1]) { const q = settle(sdf, p.clone().addScaledVector(side, s * w).toArray(), lift, 2); pos.push(q.x, q.y, q.z); normal.push(up.x, up.y, up.z); }
    if (i < n - 1 || closed) { const k = i * 2, m = (i + 1) % n * 2; index.push(k, m, k + 1, m, m + 1, k + 1); }
  });
  const g = new THREE.BufferGeometry();
  g.setAttribute('position', new THREE.Float32BufferAttribute(pos, 3)); g.setAttribute('normal', new THREE.Float32BufferAttribute(normal, 3)); g.setIndex(index);
  return g;
}
/// A plate cut out of a skin (a mesh from `carve`): what's inside `region(x, y, z)` (negative there), lifted off by `lift`, with a
/// rounded rim (`edge`) and sides that go `thick` deep. The cut follows the outline exactly, however coarse the skin is.
export function panel(skin, region, { lift = 0, thick = 0.05, edge = 0.008 } = {}) {
  const P = skin.attributes.position.array, N = skin.attributes.normal.array, I = skin.index.array, count = P.length / 3;
  const f = new Float32Array(count), made = new Int32Array(count).fill(-1), pos = [], nor = [], index = [], cuts = new Map(), open = [];
  for (let i = 0; i < count; i++) f[i] = region(P[i * 3], P[i * 3 + 1], P[i * 3 + 2]) + edge || 1e-7;
  const point = (x, y, z, a, b, c) => { const l = sqrt(a * a + b * b + c * c) || 1; a /= l; b /= l; c /= l; pos.push(x + a * lift, y + b * lift, z + c * lift); nor.push(a, b, c); return pos.length / 3 - 1; };
  const keep = i => made[i] >= 0 ? made[i] : (made[i] = point(P[i * 3], P[i * 3 + 1], P[i * 3 + 2], N[i * 3], N[i * 3 + 1], N[i * 3 + 2]));
  const cutAt = (a, b) => {
    // Skins have double points at sharp creases, so the place counts and not the number.
    if (a > b) [a, b] = [b, a];
    const key = a * 1048576 + b; let at = cuts.get(key);
    if (at !== undefined) return at;
    let lo = 0, hi = 1, flo = f[a], fhi = f[b], t = 0.5;
    const mix = (A, k, t) => A[a * 3 + k] + (A[b * 3 + k] - A[a * 3 + k]) * t;
    for (let n = 0; n < 4; n++) { t = clamp(lo + (hi - lo) * flo / (flo - fhi), lo + (hi - lo) * 0.02, hi - (hi - lo) * 0.02); const m = region(mix(P, 0, t), mix(P, 1, t), mix(P, 2, t)) + edge; if ((m < 0) === (flo < 0)) { lo = t; flo = m; } else { hi = t; fhi = m; } }
    at = point(mix(P, 0, t), mix(P, 1, t), mix(P, 2, t), mix(N, 0, t), mix(N, 1, t), mix(N, 2, t));
    cuts.set(key, at);
    return at;
  };
  for (let t = 0; t < I.length; t += 3) {
    const v = [I[t], I[t + 1], I[t + 2]], s = v.map(i => f[i] < 0), n = s[0] + s[1] + s[2];
    if (!n) continue;
    if (n === 3) { index.push(keep(v[0]), keep(v[1]), keep(v[2])); continue; }
    const k = n === 1 ? s.indexOf(true) : s.indexOf(false), [a, b, c] = [v[k], v[(k + 1) % 3], v[(k + 2) % 3]], p = cutAt(a, b), q = cutAt(a, c);
    if (n === 1) { index.push(keep(a), p, q); open.push(p, q); } else { index.push(p, keep(b), keep(c), p, keep(c), q); open.push(q, p); }
  }
  // The rim: rounded over the edge, then straight down.
  const rim = new Map(), e = 0.004;
  const row = i => {
    if (rim.has(i)) return rim.get(i);
    const [x, y, z] = [pos[i * 3], pos[i * 3 + 1], pos[i * 3 + 2]], n = V(nor[i * 3], nor[i * 3 + 1], nor[i * 3 + 2]);
    const o = V(region(x + e, y, z) - region(x - e, y, z), region(x, y + e, z) - region(x, y - e, z), region(x, y, z + e) - region(x, y, z - e));
    o.addScaledVector(n, -o.dot(n)).normalize();
    const add = (out, down, a, b) => { const w = n.clone().multiplyScalar(a).addScaledVector(o, b).normalize(); pos.push(x + o.x * out - n.x * down, y + o.y * out - n.y * down, z + o.z * out - n.z * down); nor.push(w.x, w.y, w.z); return pos.length / 3 - 1; };
    const r = [i, add(edge * 0.7, edge * 0.3, 0.7, 0.7), add(edge, edge, 0.05, 1), add(edge, thick, 0, 1)];
    rim.set(i, r);
    return r;
  };
  for (let i = 0; i < open.length; i += 2) { const a = row(open[i]), b = row(open[i + 1]); for (let k = 0; k < 3; k++) index.push(a[k], a[k + 1], b[k], b[k], a[k + 1], b[k + 1]); }
  const g = new THREE.BufferGeometry();
  g.setAttribute('position', new THREE.Float32BufferAttribute(pos, 3)); g.setAttribute('normal', new THREE.Float32BufferAttribute(nor, 3)); g.setIndex(index);
  return g;
}
/// The part of a skin where `keep(x, y, z)` is true, triangle by triangle.
export function only(skin, keep) {
  const g = skin.clone(), I = skin.index.array, p = skin.attributes.position.array, out = [];
  for (let i = 0; i < I.length; i += 3) { const a = I[i] * 3, b = I[i + 1] * 3, c = I[i + 2] * 3, q = k => (p[a + k] + p[b + k] + p[c + k]) / 3; if (keep(q(0), q(1), q(2))) out.push(I[i], I[i + 1], I[i + 2]); }
  g.setIndex(out);
  return g;
}
/// Colors a mesh point by point.
export function tint(geometry, color) {
  const p = geometry.attributes.position, n = geometry.attributes.normal, c = new Float32Array(p.count * 3);
  for (let i = 0; i < p.count; i++) { const v = color(p.getX(i), p.getY(i), p.getZ(i), n.getX(i), n.getY(i), n.getZ(i)); c[i * 3] = v[0]; c[i * 3 + 1] = v[1]; c[i * 3 + 2] = v[2]; }
  geometry.setAttribute('color', new THREE.BufferAttribute(c, 3));
  return geometry;
}

// Other ways to make a shape. All return geometry around 0,0,0, to be put in place with `put`.

const matrix = new THREE.Matrix4(), euler = new THREE.Euler(), quaternion = new THREE.Quaternion();
/// Moves, turns (radians) and sizes a geometry, and returns it.
export function put(geometry, x = 0, y = 0, z = 0, rx = 0, ry = 0, rz = 0, s = 1) {
  const size = Array.isArray(s) ? V(...s) : V(s, s, s);
  geometry.applyMatrix4(matrix.compose(V(x, y, z), quaternion.setFromEuler(euler.set(rx, ry, rz)), size));
  if (size.x * size.y * size.z < 0) flip(geometry);
  return geometry;
}
function flip(g) {
  if (g.index) { const a = g.index.array; for (let i = 0; i < a.length; i += 3) { const t = a[i]; a[i] = a[i + 1]; a[i + 1] = t; } return g; }
  for (const { array: a, itemSize: s } of Object.values(g.attributes)) for (let i = 0; i < a.length; i += 3 * s) for (let k = 0; k < s; k++) { const t = a[i + k]; a[i + k] = a[i + s + k]; a[i + s + k] = t; }
  return g;
}
/// Moves every point of a geometry: `to(x, y, z)` gives [x, y, z].
export function bend(geometry, to) {
  const p = geometry.attributes.position;
  for (let i = 0; i < p.count; i++) p.setXYZ(i, ...to(p.getX(i), p.getY(i), p.getZ(i)));
  if (!geometry.index) return crease(geometry, 0.6);
  geometry.computeVertexNormals();
  return geometry;
}
/// The other side: left becomes right.
export const other = geometry => put(geometry.clone(), 0, 0, 0, 0, 0, 0, [-1, 1, 1]);
export const both = geometry => [geometry, other(geometry)];
/// Something that points up (+y) made to reach from a to b instead, starting at a.
export function reach(geometry, a, b, roll = 0) {
  const way = V(...b).sub(V(...a)).normalize(), q = new THREE.Quaternion().setFromUnitVectors(V(0, 1, 0), way);
  if (roll) q.multiply(new THREE.Quaternion().setFromAxisAngle(V(0, 1, 0), roll));
  return geometry.applyMatrix4(matrix.compose(V(...a), q, V(1, 1, 1)));
}
/// Copies around the y axis (or another).
export const around = (geometry, count, axis = 'y', from = 0) => Array.from({ length: count }, (_, i) => { const a = from + i / count * TAU; return put(geometry.clone(), 0, 0, 0, axis === 'x' ? a : 0, axis === 'y' ? a : 0, axis === 'z' ? a : 0); });
export const crease = (geometry, angle = 0.6) => toCreasedNormals(geometry, angle);

/// Turned on a lathe around the y axis: [[radius, y], …], from the bottom up on the outside. Corners get a small rounding, `soft`.
export function lathe(profile, { soft = 0.01, sides = 48, from = 0, turn = TAU, angle = 0.5 } = {}) {
  const line = soft ? rounded(profile, soft, 3, false) : profile;
  const g = new THREE.LatheGeometry(line.map(p => new THREE.Vector2(max(p[0], 0), p[1])), sides, from, turn);
  return soft ? g : crease(g, angle);
}
export const rod = (r, length, sides = 20, r2 = r) => { const b = min(r, r2) * 0.12; return lathe([[0, 0], [r, 0], [r2, length], [0, length]], { soft: min(b, length * 0.2), sides }); };
/// A rod from a to b.
export const bar = (a, b, r, sides = 12, r2 = r) => reach(rod(r, hypot(b[0] - a[0], b[1] - a[1], b[2] - a[2]), sides, r2), a, b);
/// A flat outline ([[x, y], …], with holes) given a depth, its edges rounded by `edge`. Lies in x and y, centered on z.
export function slab(outline, depth, { edge = 0.02, holes = [], steps = 3, angle = 0.7 } = {}) {
  const s = new THREE.Shape(outline.map(p => new THREE.Vector2(p[0], p[1])));
  s.holes = holes.map(h => new THREE.Path(h.map(p => new THREE.Vector2(p[0], p[1]))));
  const e = min(edge, depth * 0.49), g = new THREE.ExtrudeGeometry(s, { depth: depth - e * 2, bevelEnabled: e > 0, bevelThickness: e, bevelSize: e, bevelOffset: -e, bevelSegments: steps, curveSegments: 1 });
  g.translate(0, 0, -depth / 2 + e);
  return crease(g, angle);
}
export const box = (w, h, d, edge = 0.02, steps = 2) => {
  const x = w / 2, y = h / 2, r = min(edge, x * 0.95, y * 0.95, d * 0.45);
  return slab(rounded([[-x, -y], [x, -y], [x, y], [-x, y]], r, steps + 1), d, { edge: r, steps });
};
/// Skin over a row of sections, each a loop of [x, y, z] with the same number of points. Ends can be closed.
export function loft(sections, { closed = true, caps = true, angle = 0, around: ring = false } = {}) {
  const n = sections[0].length, m = sections.length, p = [], uv = [], index = [], w = closed ? n + 1 : n;
  sections.forEach((s, i) => { for (let j = 0; j < w; j++) { p.push(...s[j % n]); uv.push(j / (w - 1), i / (m - 1)); } });
  for (let i = 0; i < m - 1 + (ring ? 1 : 0); i++) for (let j = 0; j < w - 1; j++) { const a = i * w + j, b = (i + 1) % m * w + j; index.push(a, a + 1, b, a + 1, b + 1, b); }
  if (caps && closed && !ring) [0, m - 1].forEach((row, end) => {
    const s = sections[row], c = [0, 1, 2].map(k => s.reduce((t, q) => t + q[k], 0) / n), start = p.length / 3;
    p.push(...c); uv.push(0.5, 0.5);
    s.forEach(q => { p.push(...q); uv.push(0.5, 0.5); });
    for (let j = 0; j < n; j++) end ? index.push(start, start + 1 + j, start + 1 + (j + 1) % n) : index.push(start, start + 1 + (j + 1) % n, start + 1 + j);
  });
  const g = new THREE.BufferGeometry();
  g.setAttribute('position', new THREE.Float32BufferAttribute(p, 3));
  g.setAttribute('uv', new THREE.Float32BufferAttribute(uv, 2));
  // The outside is outside, whichever way the sections were drawn.
  if (closed) { let v = 0; for (let i = 0; i < index.length; i += 3) { const [a, b, c] = [index[i] * 3, index[i + 1] * 3, index[i + 2] * 3]; v += p[a] * (p[b + 1] * p[c + 2] - p[b + 2] * p[c + 1]) + p[a + 1] * (p[b + 2] * p[c] - p[b] * p[c + 2]) + p[a + 2] * (p[b] * p[c + 1] - p[b + 1] * p[c]); } if (v < 0) for (let i = 0; i < index.length; i += 3) [index[i], index[i + 1]] = [index[i + 1], index[i]]; }
  g.setIndex(index);
  if (angle) return crease(g, angle);
  g.computeVertexNormals();
  if (closed) for (let i = 0; i < m; i++) {
    // No seam where the loop meets itself.
    const a = i * w, b = a + w - 1, N = g.attributes.normal, s = V(N.getX(a) + N.getX(b), N.getY(a) + N.getY(b), N.getZ(a) + N.getZ(b)).normalize();
    N.setXYZ(a, s.x, s.y, s.z); N.setXYZ(b, s.x, s.y, s.z);
  }
  return g;
}
/// A tube along a smooth line through points. `r` is a number or a function of 0…1; `flat` squashes it.
export function tube(points, r = 0.05, { sides = 10, steps = 8, closed = false, flat = 1, caps = true, up = null } = {}) {
  const c = new THREE.CatmullRomCurve3(points.map(p => V(...p)), closed), n = steps * (points.length - (closed ? 0 : 1)), frames = c.computeFrenetFrames(n, closed), rows = [];
  for (let i = 0; i < n + (closed ? 0 : 1); i++) {
    const p = c.getPointAt(i / n), w = typeof r === 'function' ? r(i / n) : r;
    let N = frames.normals[i], B = frames.binormals[i];
    if (up) { const u = up === true ? V(0, 1, 0) : V(...up); B = frames.tangents[i].clone().cross(u).normalize(); N = B.clone().cross(frames.tangents[i]).normalize(); }
    rows.push(Array.from({ length: sides }, (_, j) => { const a = -j / sides * TAU, x = cos(a) * w * flat, y = sin(a) * w; return [p.x + N.x * x + B.x * y, p.y + N.y * x + B.y * y, p.z + N.z * x + B.z * y]; }));
  }
  return loft(rows, { caps: caps && !closed, around: closed });
}
/// A belt or band: a closed loop of [x, y] with a width along z and a thickness.
export const band = (loop, wide, thick) => crease(loft(loop.map((p, i) => {
  const a = loop[(i + loop.length - 1) % loop.length], b = loop[(i + 1) % loop.length], l = hypot(b[0] - a[0], b[1] - a[1]), nx = (b[1] - a[1]) / l * thick, ny = -(b[0] - a[0]) / l * thick;
  return [[p[0], p[1], -wide / 2], [p[0], p[1], wide / 2], [p[0] + nx, p[1] + ny, wide / 2], [p[0] + nx, p[1] + ny, -wide / 2]];
}), { around: true }), 0.7);
/// Straight beams with a square section, all in one: [[from, to, thickness], …]. For lattices.
export function beams(list) {
  const pos = [], nor = [], index = [], X = V(), Y = V(), w = V();
  for (const [a, b, t] of list) {
    w.set(b[0] - a[0], b[1] - a[1], b[2] - a[2]).normalize();
    X.set(0, 1, 0); if (abs(w.y) > 0.9) X.set(1, 0, 0);
    X.cross(w).normalize(); Y.crossVectors(w, X);
    for (let k = 0; k < 4; k++) {
      const n = [X, Y][k % 2], u = [Y, X][k % 2], s = k < 2 ? 1 : -1, f = (k === 0 || k === 3) ? 1 : -1, at = pos.length / 3;
      for (const [e, q] of [[a, -1], [a, 1], [b, 1], [b, -1]]) { const h = t / 2; pos.push(e[0] + (n.x * s + u.x * q * f) * h, e[1] + (n.y * s + u.y * q * f) * h, e[2] + (n.z * s + u.z * q * f) * h); nor.push(n.x * s, n.y * s, n.z * s); }
      index.push(at, at + 1, at + 2, at, at + 2, at + 3);
    }
  }
  const g = new THREE.BufferGeometry();
  g.setAttribute('position', new THREE.Float32BufferAttribute(pos, 3)); g.setAttribute('normal', new THREE.Float32BufferAttribute(nor, 3)); g.setIndex(index);
  return g;
}
/// Turned on a lathe, but with a piece cut out so that one can look in: `profile` is a closed outline of [radius, y]. Returns the skin and the two cut faces.
export function opened(profile, from, turn, sides = 64) {
  const loop = [...profile, profile[0]], skin = crease(new THREE.LatheGeometry(loop.map(p => new THREE.Vector2(max(p[0], 0), p[1])), sides, from, turn), 0.5);
  const face = (a, back) => { const g = new THREE.ShapeGeometry(new THREE.Shape(profile.map(p => new THREE.Vector2(p[0], p[1])))); const area = profile.reduce((t, p, i) => { const q = profile[(i + 1) % profile.length]; return t + p[0] * q[1] - q[0] * p[1]; }, 0); g.rotateY(a - PI / 2); g.computeVertexNormals(); const n = g.attributes.normal, want = V(cos(a), 0, -sin(a)).multiplyScalar(back ? -1 : 1); if (want.dot(V(n.getX(0), n.getY(0), n.getZ(0))) < 0) { flip(g); g.computeVertexNormals(); } return area ? g : null; };
  // Outside out: a profile may go round either way.
  const area = profile.reduce((t, q, i) => { const r = profile[(i + 1) % profile.length]; return t + q[0] * r[1] - r[0] * q[1]; }, 0);
  if (area < 0) { flip(skin); const n = skin.attributes.normal; for (let i = 0; i < n.array.length; i++) n.array[i] *= -1; }
  return { skin, faces: [face(from, true), face(from + turn, false)] };
}
/// A curved plate: `at(u, v)` gives a point for u and v from 0 to 1, and it's `thick` deep on the inside.
export function sheet(at, nu = 24, nv = 6, thick = 0.03, { angle = 0.6 } = {}) {
  const e = 0.002, rows = [];
  for (let i = 0; i <= nu; i++) {
    const u = i / nu, top = [], under = [];
    for (let j = 0; j <= nv; j++) {
      const v = j / nv, p = at(u, v), a = at(min(u + e, 1), v), b = at(max(u - e, 0), v), c = at(u, min(v + e, 1)), d = at(u, max(v - e, 0));
      const n = V(a[0] - b[0], a[1] - b[1], a[2] - b[2]).cross(V(c[0] - d[0], c[1] - d[1], c[2] - d[2])).normalize();
      top.push(p); under.unshift([p[0] - n.x * thick, p[1] - n.y * thick, p[2] - n.z * thick]);
    }
    rows.push([...top, ...under]);
  }
  return loft(rows, { angle });
}
/// A toothed wheel lying in x and y: `hollow` is the radius inside the rim, with `arms` spokes to the hub.
export function gear(r, teeth, { deep = r * 0.08, thick = 0.05, hollow = r * 0.78, arms = 5, hub = r * 0.22, arm = r * 0.07, point = 0.35, edge = 0.006 } = {}) {
  const out = [];
  for (let i = 0; i < teeth; i++) for (const [t, q] of [[-0.27, r - deep], [-point * 0.4, r], [point * 0.4, r], [0.27, r - deep]]) { const a = (i + t) / teeth * TAU; out.push([cos(a) * q, sin(a) * q]); }
  const holes = [];
  if (arms) for (let k = 0; k < arms; k++) {
    const a = k / arms * TAU, b = (k + 1) / arms * TAU, h = [], turn = q => Math.asin(min(0.9, arm / q));
    for (let i = 0; i <= 10; i++) { const t = lerp(a + turn(hollow), b - turn(hollow), i / 10); h.push([cos(t) * hollow, sin(t) * hollow]); }
    for (let i = 0; i <= 4; i++) { const t = lerp(b - turn(hub), a + turn(hub), i / 4); h.push([cos(t) * hub, sin(t) * hub]); }
    holes.push(rounded(h, r * 0.03, 2));
  }
  return slab(out, thick, { edge, steps: 1, holes, angle: 0.4 });
}
/// A bolt head pointing up (+y), standing on 0.
export const bolt = (r = 0.03, h = r * 0.8) => put(slab(circle(r, 6), h, { edge: r * 0.15, steps: 1, angle: 0.4 }), 0, h / 2, 0, -PI / 2);
export const sphere = (r, a = 24, b = 16) => new THREE.SphereGeometry(r, a, b);
export const ring = (r, thick, a = 48, b = 10) => new THREE.TorusGeometry(r, thick, b, a);

// Materials.

const GRAINS = {
  // Each says how high the surface is at p, about 0…1.
  noise: 'return fbm(p);',
  skin: 'vec2 c = cells(p); return smoothstep(0.02, 0.35, c.y - c.x) * 0.8 + 0.4 * fbm(p * 0.4);',
  leather: 'vec2 c = cells(p + 0.4 * vec3(fbm(p), fbm(p + 9.0), fbm(p + 5.0))); return smoothstep(0.0, 0.25, c.y - c.x);',
  pits: 'vec2 c = cells(p); return smoothstep(0.1, 0.45, c.x) + 0.6 * fbm(p * 0.35);',
  beads: 'vec2 c = cells(p); return 1.0 - smoothstep(0.0, 0.8, c.x);',
  // Watchmaker's finishes: broad stripes, and rows of little polished circles.
  stripes: 'float s = fract((p.x + p.y) * 0.70711); return 3.0 * s * (1.0 - s) + 0.008 * n3(vec3((p.x + p.y) * 24.0, (p.x - p.y) * 1.5, 1.0));',
  perlage: 'vec2 q = p.xy; q.x += 0.5 * mod(floor(q.y), 2.0); return 0.5 + 0.5 * cos(min(length(fract(q) - 0.5), 0.5) * 37.7);',
  brushed: 'return n3(vec3(p.x * 1.0, p.y * 1.0, p.z * 1.0)) * 0.6 + n3(p * vec3(2.3)) * 0.4;',
  weave: 'vec3 s = sin(p * 3.14159); return 0.5 + 0.5 * s.x * s.y * s.z + 0.2 * fbm(p * 2.0);',
};
const NOISE = `
uniform float grainSize, grainDepth; uniform vec3 grainStretch; varying vec3 vPlace;
float h1(vec3 p) { p = fract(p * 0.3183099 + 0.1); p *= 17.0; return fract(p.x * p.y * p.z * (p.x + p.y + p.z)); }
vec3 h3(vec3 p) { return fract(sin(vec3(dot(p, vec3(127.1, 311.7, 74.7)), dot(p, vec3(269.5, 183.3, 246.1)), dot(p, vec3(113.5, 271.9, 124.6)))) * 43758.5453); }
float n3(vec3 x) { vec3 i = floor(x), f = fract(x); f = f * f * (3.0 - 2.0 * f);
  return mix(mix(mix(h1(i), h1(i + vec3(1, 0, 0)), f.x), mix(h1(i + vec3(0, 1, 0)), h1(i + vec3(1, 1, 0)), f.x), f.y), mix(mix(h1(i + vec3(0, 0, 1)), h1(i + vec3(1, 0, 1)), f.x), mix(h1(i + vec3(0, 1, 1)), h1(i + vec3(1, 1, 1)), f.x), f.y), f.z); }
float fbm(vec3 p) { return n3(p) * 0.55 + n3(p * 2.03 + 7.1) * 0.3 + n3(p * 4.1 + 3.7) * 0.15; }
vec2 cells(vec3 x) { vec3 n = floor(x), f = fract(x); float a = 8.0, b = 8.0;
  for (int k = -1; k <= 1; k++) for (int j = -1; j <= 1; j++) for (int i = -1; i <= 1; i++) { vec3 g = vec3(float(i), float(j), float(k)), r = g + h3(n + g) - f; float d = dot(r, r); if (d < a) { b = a; a = d; } else if (d < b) b = d; }
  return sqrt(vec2(a, b)); }`;
/// Gives a material a fine surface, worked out where it's drawn: leather, skin, pitted or brushed metal, wood.
/// `size` is how big one bump is, `depth` how strong, `stretch` makes it long in a direction, `stain` colors the low places.
export function grain(material, { kind = 'noise', size = 0.05, depth = 0.5, stretch = [1, 1, 1], stain = null, rough = 0 } = {}) {
  const low = new THREE.Color(stain ?? 0);
  material.onBeforeCompile = s => {
    Object.assign(s.uniforms, { grainSize: { value: size }, grainDepth: { value: depth }, grainStretch: { value: V(...stretch) }, grainStain: { value: low } });
    s.vertexShader = s.vertexShader.replace('#include <common>', '#include <common>\nvarying vec3 vPlace;').replace('#include <begin_vertex>', '#include <begin_vertex>\nvPlace = position;');
    s.fragmentShader = s.fragmentShader.replace('#include <common>', `#include <common>\n${NOISE}\nuniform vec3 grainStain;\nfloat height(vec3 p) { ${GRAINS[kind]} }`)
      .replace('#include <color_fragment>', `#include <color_fragment>
        vec3 gp = vPlace / (grainSize * grainStretch); float wide = length(fwidth(gp)), fade = 1.0 - smoothstep(0.35, 1.1, wide), gh = height(gp);
        ${stain === null ? '' : 'diffuseColor.rgb = mix(diffuseColor.rgb, diffuseColor.rgb * grainStain, (1.0 - clamp(gh, 0.0, 1.0)) * mix(0.45, 1.0, fade));'}`)
      .replace('#include <roughnessmap_fragment>', `#include <roughnessmap_fragment>\nroughnessFactor = clamp(roughnessFactor + ${rough.toFixed(3)} * (gh - 0.5) * fade, 0.05, 1.0);`)
      .replace('#include <normal_fragment_maps>', `#include <normal_fragment_maps>
        { vec3 px = dFdx(-vViewPosition), py = dFdy(-vViewPosition); float hx = height(gp + dFdx(gp)) - gh, hy = height(gp + dFdy(gp)) - gh;
          vec3 r1 = cross(py, normal), r2 = cross(normal, px); float det = dot(px, r1) * faceDirection;
          float world = grainSize * grainDepth * length(px) / max(length(dFdx(vPlace)), 1e-6);
          vec3 lean = sign(det) * (hx * r1 + hy * r2) * world * fade; normal = normalize(abs(det) * normal - lean); }`);
  };
  material.customProgramCacheKey = () => `grain ${kind} ${stain === null} ${rough}`;
  return material;
}
const standard = (color, roughness, metalness, more) => new THREE.MeshStandardMaterial({ color, roughness, metalness, vertexColors: true, ...more });
export const metal = (color = 0xc8ccd0, rough = 0.28, more) => standard(color, rough, 1, more);
export const matte = (color = 0xdddddd, rough = 0.75, more) => standard(color, rough, 0, more);
/// Glossy paint: a colored coat under a clear one. `flake` makes it metallic.
export const paint = (color, { rough = 0.35, flake = 0, coat = 1, ...more } = {}) => new THREE.MeshPhysicalMaterial({ color, roughness: rough, metalness: flake, clearcoat: coat, clearcoatRoughness: 0.06, vertexColors: true, ...more });
export const glass = (color = 0xffffff, opacity = 0.25, more) => airy(new THREE.MeshPhysicalMaterial({ color, roughness: 0.04, metalness: 0, transparent: true, opacity, depthWrite: false, side: THREE.DoubleSide, clearcoat: 1, vertexColors: true, ...more }));
export const glow = (color, strength = 1) => airy(standard(0x000000, 1, 0, { emissive: color, emissiveIntensity: strength }));
/// For seams and other lines drawn on a surface.
export const ink = (color = 0x0c0c0e) => airy(standard(color, 0.8, 0, { polygonOffset: true, polygonOffsetFactor: -2, polygonOffsetUnits: -2, side: THREE.DoubleSide }));
/// Makes no shadow and gets none.
export const airy = m => { m.userData.airy = true; return m; };

/// A picture painted in code, for decals. Nothing outside a browser (tests).
export function picture(w, h, draw, { color = true, repeat = false } = {}) {
  if (typeof document === 'undefined') return null;
  const c = document.createElement('canvas'); c.width = w; c.height = h;
  draw(c.getContext('2d'), w, h);
  const t = new THREE.CanvasTexture(c);
  if (color) t.colorSpace = THREE.SRGBColorSpace;
  if (repeat) t.wrapS = t.wrapT = THREE.RepeatWrapping;
  t.anisotropy = 8;
  return t;
}
/// Lays a picture flat onto a geometry, seen from the front (or along another axis): the box from [x, y] to [x, y] is the whole picture.
export function project(geometry, from, to, axes = [0, 1]) {
  const p = geometry.attributes.position, uv = new Float32Array(p.count * 2);
  for (let i = 0; i < p.count; i++) for (let k = 0; k < 2; k++) uv[i * 2 + k] = (p.array[i * 3 + axes[k]] - from[k]) / (to[k] - from[k]);
  geometry.setAttribute('uv', new THREE.BufferAttribute(uv, 2));
  return geometry;
}

// Putting it together.

function even(g) {
  const n = g.attributes.position.count;
  if (!g.attributes.normal) g.computeVertexNormals();
  if (!g.attributes.uv) g.setAttribute('uv', new THREE.BufferAttribute(new Float32Array(n * 2), 2));
  if (!g.attributes.color) g.setAttribute('color', new THREE.BufferAttribute(new Float32Array(n * 3).fill(1), 3));
  for (const k of Object.keys(g.attributes)) if (!['position', 'normal', 'uv', 'color'].includes(k)) g.deleteAttribute(k);
  if (!g.index) g.setIndex(Array.from({ length: n }, (_, i) => i));
  g.morphAttributes = {};
  return g;
}
/// Splits long triangles, so that shadows have somewhere to go.
function finer(g, limit) {
  const names = ['position', 'normal', 'uv', 'color'], data = names.map(k => Array.from(g.attributes[k].array)), sizes = [3, 3, 2, 3], P = data[0], index = [], middles = new Map(), L = limit * limit;
  const long = (a, b) => (P[a * 3] - P[b * 3]) ** 2 + (P[a * 3 + 1] - P[b * 3 + 1]) ** 2 + (P[a * 3 + 2] - P[b * 3 + 2]) ** 2 > L;
  const middle = (a, b) => {
    const key = a < b ? a * 4194304 + b : b * 4194304 + a; let m = middles.get(key);
    if (m === undefined) { m = P.length / 3; middles.set(key, m); data.forEach((d, k) => { for (let i = 0; i < sizes[k]; i++) d.push((d[a * sizes[k] + i] + d[b * sizes[k] + i]) / 2); }); }
    return m;
  };
  const go = (a, b, c, deep) => {
    const x = deep < 7 && long(a, b), y = deep < 7 && long(b, c), z = deep < 7 && long(c, a), n = x + y + z, d = deep + 1;
    if (!n) return index.push(a, b, c);
    if (n === 3) { const p = middle(a, b), q = middle(b, c), r = middle(c, a); go(a, p, r, d); go(p, b, q, d); go(r, q, c, d); go(p, q, r, d); return; }
    if (n === 1) { if (x) { const p = middle(a, b); go(a, p, c, d); go(p, b, c, d); } else if (y) { const p = middle(b, c); go(b, p, a, d); go(p, c, a, d); } else { const p = middle(c, a); go(c, p, b, d); go(p, a, b, d); } return; }
    if (!x) { const q = middle(b, c), r = middle(c, a); go(c, r, q, d); go(r, a, b, d); go(r, b, q, d); } else if (!y) { const p = middle(a, b), r = middle(c, a); go(a, p, r, d); go(p, b, c, d); go(p, c, r, d); } else { const p = middle(a, b), q = middle(b, c); go(b, q, p, d); go(q, c, a, d); go(q, a, p, d); }
  };
  const I = g.index.array;
  for (let i = 0; i < I.length; i += 3) go(I[i], I[i + 1], I[i + 2], 0);
  names.forEach((k, n) => g.setAttribute(k, new THREE.BufferAttribute(new Float32Array(data[n]), sizes[n])));
  g.setIndex(index);
  return g;
}

/// Soft shadows where things are close together, put into the colors. The object is turned into a cloud of small cubes and every point looks around.
export function shade(meshes, { strength = 0.85, reach: far = 0.22, detail = 90 } = {}) {
  const box = new THREE.Box3(), solid = meshes.filter(m => !m.material.userData.airy);
  solid.forEach(m => { m.geometry.computeBoundingBox(); box.union(m.geometry.boundingBox); });
  if (box.isEmpty()) return;
  const size = box.getSize(V()), c = max(size.x, size.y, size.z) / detail, pad = 2, X0 = box.min.x - pad * c, Y0 = box.min.y - pad * c, Z0 = box.min.z - pad * c;
  const nx = Math.ceil(size.x / c) + pad * 2 + 1, ny = Math.ceil(size.y / c) + pad * 2 + 1, nz = Math.ceil(size.z / c) + pad * 2 + 1, full = new Float32Array(nx * ny * nz);
  for (const m of solid) {
    finer(m.geometry, c * 5);
    const p = m.geometry.attributes.position.array, I = m.geometry.index.array;
    for (let t = 0; t < I.length; t += 3) {
      const a = I[t] * 3, b = I[t + 1] * 3, d = I[t + 2] * 3;
      const ux = p[b] - p[a], uy = p[b + 1] - p[a + 1], uz = p[b + 2] - p[a + 2], vx = p[d] - p[a], vy = p[d + 1] - p[a + 1], vz = p[d + 2] - p[a + 2];
      const n = Math.ceil(max(sqrt(ux * ux + uy * uy + uz * uz), sqrt(vx * vx + vy * vy + vz * vz)) / c * 1.3);
      const area = 0.5 * hypot(uy * vz - uz * vy, uz * vx - ux * vz, ux * vy - uy * vx) / (c * c), each = area / ((n + 1) * (n + 2) / 2);
      for (let i = 0; i <= n; i++) for (let j = 0; j <= n - i; j++) {
        const s = i / n, r = j / n;
        full[floor((p[a] + ux * s + vx * r - X0) / c) + nx * (floor((p[a + 1] + uy * s + vy * r - Y0) / c) + ny * floor((p[a + 2] + uz * s + vz * r - Z0) / c))] += each;
      }
    }
  }
  for (let i = 0; i < full.length; i++) full[i] = min(1, full[i] * 1.2);
  const look = (x, y, z) => {
    x = (x - X0) / c - 0.5; y = (y - Y0) / c - 0.5; z = (z - Z0) / c - 0.5;
    const i = floor(x), j = floor(y), k = floor(z);
    if (i < 0 || j < 0 || k < 0 || i >= nx - 1 || j >= ny - 1 || k >= nz - 1) return -1;
    x -= i; y -= j; z -= k; const n = i + nx * (j + ny * k), m = n + nx, o = n + nx * ny, q = o + nx, u = 1 - x;
    return ((full[n] * u + full[n + 1] * x) * (1 - y) + (full[m] * u + full[m + 1] * x) * y) * (1 - z) + ((full[o] * u + full[o + 1] * x) * (1 - y) + (full[q] * u + full[q + 1] * x) * y) * z;
  };
  const ways = [], N = 26;
  for (let i = 0; i < N; i++) { const y = 1 - (i + 0.5) * 2 / N, r = sqrt(1 - y * y), a = i * 2.39996; ways.push([cos(a) * r, y, sin(a) * r]); }
  const steps = [2.2, 3.4, 5, 7.2, 10, 14, 19].filter(s => s < far * detail), wide = steps.map(s => 1 / (1 + (s / (far * detail * 0.5)) ** 2));
  for (const m of solid) {
    const p = m.geometry.attributes.position.array, n = m.geometry.attributes.normal.array, col = m.geometry.attributes.color.array;
    for (let i = 0; i < p.length; i += 3) {
      const a = n[i], b = n[i + 1], d = n[i + 2]; let sum = 0, open = 0;
      for (const [wx, wy, wz] of ways) {
        const w = a * wx + b * wy + d * wz;
        if (w < 0.12) continue;
        let clear = 1;
        for (let s = 0; s < steps.length; s++) {
          const l = steps[s] * c, f = look(p[i] + a * c * 0.7 + wx * l, p[i + 1] + b * c * 0.7 + wy * l, p[i + 2] + d * c * 0.7 + wz * l);
          if (f < 0) break;
          clear *= 1 - f * wide[s];
          if (clear < 0.02) break;
        }
        sum += w; open += w * clear;
      }
      const light = 1 - strength * (1 - (sum ? open / sum : 1));
      col[i] *= light; col[i + 1] *= light; col[i + 2] *= light;
    }
  }
}

/// Collects shapes by part and material. `done()` gives the finished group: one mesh for each part and material, each with
/// `userData.part` (its name in plain words) and `userData.at` (a point on its surface to point at, as [x, y, z] in the group's own space).
export class Kit {
  constructor() { this.parts = new Map(); this.places = {}; }
  add(part, material, ...shapes) {
    const key = `${part}|${material.uuid}`;
    if (!this.parts.has(key)) this.parts.set(key, { part, material, shapes: [] });
    this.parts.get(key).shapes.push(...shapes.flat(3).filter(Boolean));
    return this;
  }
  static join(shapes) { return shapes.length === 1 ? even(shapes[0]) : mergeGeometries(shapes.map(even)); }
  /// Where to point for a part, if its front middle isn't good.
  at(part, x, y, z) { this.places[part] = [x, y, z]; return this; }
  /// `turn`: degrees, so that the stage's usual view (a little from the right) sees the best side first.
  done({ turn = 0, ...shadow } = {}) {
    const spin = turn * PI / 180, group = new THREE.Group(), meshes = [], boxes = new Map();
    for (const { part, material, shapes } of this.parts.values()) {
      const g = Kit.join(shapes);
      if (turn) g.rotateY(spin);
      const mesh = new THREE.Mesh(g, material);
      mesh.name = mesh.userData.part = part;
      if (material.transparent) mesh.renderOrder = 2;
      meshes.push(mesh); group.add(mesh);
      g.computeBoundingBox();
      boxes.set(part, (boxes.get(part) ?? new THREE.Box3()).union(g.boundingBox));
    }
    shade(meshes, shadow);
    for (const k in this.places) this.places[k] = V(...this.places[k]).applyAxisAngle(V(0, 1, 0), spin).toArray();
    for (const [part, b] of boxes) {
      const goal = this.places[part] ?? [(b.min.x + b.max.x) / 2, (b.min.y + b.max.y) / 2, b.max.z]; let best = Infinity, at = goal;
      const own = meshes.filter(m => m.userData.part === part);
      for (const m of own) { const p = m.geometry.attributes.position.array; for (let i = 0; i < p.length; i += 3) { const d = (p[i] - goal[0]) ** 2 + (p[i + 1] - goal[1]) ** 2 + (p[i + 2] - goal[2]) ** 2; if (d < best) { best = d; at = [p[i], p[i + 1], p[i + 2]]; } } }
      own.forEach(m => { m.userData.at = at; });
    }
    return group;
  }
}
