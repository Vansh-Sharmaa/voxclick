// A real model, taken apart and opened up. "Take it apart": it's split into the pieces it's made of, and each one gets a way out
// where it hides none of the others. "What's inside?": the front half is cut away, or the outside turns to glass, and what nobody
// could see before is found by looking, never guessed: most models are only an outside.
import * as THREE from './three.module.min.js';

const V = (x = 0, y = 0, z = 0) => new THREE.Vector3(x, y, z);
/// Pieces are laid out for somebody looking from here: a little from the right, a little from above.
export const APART = { az: 0.6, el: 0.24 };
const MOST = 10;

/// Which triangles hang together: a number for each triangle, and how many islands there are. Corners on the same spot are one corner.
export function islands(position, index) {
  const count = position.length / 3, box = new THREE.Box3().setFromArray(position), fine = 1e5 / (box.getSize(V()).length() || 1);
  const seen = new Map(), own = new Int32Array(count), up = new Int32Array(count);
  for (let i = 0; i < count; i++) {
    const key = `${Math.round(position[i * 3] * fine)},${Math.round(position[i * 3 + 1] * fine)},${Math.round(position[i * 3 + 2] * fine)}`;
    own[i] = seen.get(key) ?? (seen.set(key, i), i);
    up[i] = own[i];
  }
  const root = i => { while (up[i] !== i) { up[i] = up[up[i]]; i = up[i]; } return i; };
  const corners = index ?? Array.from({ length: count }, (_, i) => i), of = new Int32Array(corners.length / 3), names = new Map();
  for (let i = 0; i < corners.length; i += 3) {
    const a = root(own[corners[i]]);
    up[root(own[corners[i + 1]])] = a;
    up[root(own[corners[i + 2]])] = a;
  }
  for (let i = 0; i < of.length; i++) {
    const r = root(own[corners[i * 3]]);
    if (!names.has(r)) names.set(r, names.size);
    of[i] = names.get(r);
  }
  return { of, count: names.size };
}

const long = box => box.getSize(V()).length();
const volume = box => { const s = box.getSize(V()); return Math.max(1e-9, s.x) * Math.max(1e-9, s.y) * Math.max(1e-9, s.z); };
const shared = (a, b) => { const c = a.clone().intersect(b); return c.isEmpty() ? 0 : volume(c); };
const gap = (a, b) => Math.hypot(...['x', 'y', 'z'].map(k => Math.max(0, a.min[k] - b.max[k], b.min[k] - a.max[k])));

/// The ones worth showing on their own; every screw goes with what it's screwed to. Returns for each box which one it goes with.
export function gather(boxes, { most = MOST, least = 0.12 } = {}) {
  const all = boxes.reduce((a, b) => a.union(b), new THREE.Box3()), whole = long(all);
  const order = boxes.map((_, i) => i).sort((a, b) => long(boxes[b]) - long(boxes[a])), kept = [], goes = new Array(boxes.length).fill(-1);
  for (const i of order) {
    // In the same place as a bigger one: rivets all over a bowl belong to the bowl.
    const twin = kept.find(k => shared(boxes[i], boxes[k]) > 0.6 * Math.max(volume(boxes[i]), volume(boxes[k])));
    if (twin !== undefined) goes[i] = twin;
    else if (kept.length < most && long(boxes[i]) >= least * whole) { kept.push(i); goes[i] = i; }
  }
  for (const i of order) {
    if (goes[i] >= 0) continue;
    goes[i] = kept.reduce((a, b) => { const x = gap(boxes[i], boxes[a]), y = gap(boxes[i], boxes[b]); return Math.abs(x - y) < 0.005 * whole ? (long(boxes[a]) < long(boxes[b]) ? a : b) : x < y ? a : b; });
  }
  return goes;
}

/// Finds the shortest way out: along one of the six directions, to where a piece neither covers nor is covered, seen from the front.
class Room {
  constructor(whole, { az, el } = APART) {
    const way = V(Math.sin(az) * Math.cos(el), Math.sin(el), Math.cos(az) * Math.cos(el));
    Object.assign(this, { size: long(whole), right: V(Math.cos(az), 0, -Math.sin(az)), taken: [] });
    this.up = way.clone().cross(this.right);
  }
  flat(box, off) {
    const r = [Infinity, Infinity, -Infinity, -Infinity];
    for (let i = 0; i < 8; i++) {
      const p = V(i & 1 ? box.max.x : box.min.x, i & 2 ? box.max.y : box.min.y, i & 4 ? box.max.z : box.min.z).add(off), x = p.dot(this.right), y = p.dot(this.up);
      [r[0], r[1], r[2], r[3]] = [Math.min(r[0], x), Math.min(r[1], y), Math.max(r[2], x), Math.max(r[3], y)];
    }
    return r;
  }
  take(box, off = V()) { this.taken.push(this.flat(box, off)); }
  // Boxes are bigger than what's in them: corners may overlap a little.
  clash(a, b) {
    const room = 0.015 * this.size, w = Math.min(a[2], b[2]) - Math.max(a[0], b[0]) + room, h = Math.min(a[3], b[3]) - Math.max(a[1], b[1]) + room;
    return w > 0 && h > 0 && w * h > 0.1 * Math.min((a[2] - a[0]) * (a[3] - a[1]), (b[2] - b[0]) * (b[3] - b[1]));
  }
  /// `d`: which way it sits from the middle.
  out(box, d) {
    let best = null, least = Infinity;
    for (const dir of [V(1), V(-1), V(0, 1), V(0, -1), V(0, 0, 1), V(0, 0, -1)]) {
      const step = 0.03 * this.size / Math.hypot(dir.dot(this.right), dir.dot(this.up));
      for (let n = 5; n <= 90; n++) {  // everyone moves, also who's in nobody's way
        const cost = n * 0.03 * (1.7 - d.dot(dir)) + (dir.z < 0 ? 0.1 : 0);
        if (cost >= least) break;
        const off = dir.clone().multiplyScalar(n * step), mine = this.flat(box, off);
        if (this.taken.some(t => this.clash(t, mine))) continue;
        // The camera has to back off for whatever makes the whole picture wider or, sooner, taller.
        const all = [...this.taken, mine], wide = Math.max(...all.map(p => p[2])) - Math.min(...all.map(p => p[0])), tall = Math.max(...all.map(p => p[3])) - Math.min(...all.map(p => p[1]));
        const real = cost + 1.6 * Math.max(wide / 1.4, tall) / this.size;
        if (real < least) [best, least] = [off, real];
        break;
      }
    }
    return best ?? V();
  }
}
const from = (box, core) => { const d = box.getCenter(V()).sub(core.getCenter(V())).divide(core.getSize(V()).multiplyScalar(0.5).addScalar(1e-6)); return d; };
const unit_ = d => d.length() > 0.05 ? d.clone().normalize() : V();
const biggest = boxes => boxes.reduce((best, b, i) => volume(b) > volume(boxes[best]) ? i : best, 0);

/// How far each piece goes when all of them come out at once. The biggest one stays.
export function spread(boxes) {
  if (boxes.length < 2) return boxes.map(() => V());
  const room = new Room(boxes.reduce((a, b) => a.union(b), new THREE.Box3())), core = biggest(boxes), offs = boxes.map(() => V()), away = boxes.map(b => from(b, boxes[core]));
  room.take(boxes[core]);
  // The ones in the middle first: what's further out goes further out.
  boxes.map((_, i) => i).filter(i => i !== core).sort((a, b) => away[a].length() - away[b].length()).forEach(i => {
    offs[i] = room.out(boxes[i], unit_(away[i]));
    room.take(boxes[i], offs[i]);
  });
  return offs;
}

/// One mesh for each island of a mesh. Null when it's all one, or can't be split.
function cutUp(mesh) {
  const g = mesh.geometry, position = g.attributes.position;
  if (Array.isArray(mesh.material) || !position || g.drawRange.count !== Infinity || Object.keys(g.morphAttributes).length || position.count > 900000) return null;
  const flat = position.isInterleavedBufferAttribute || !(position.array instanceof Float32Array) ? Float32Array.from({ length: position.count * 3 }, (_, i) => position.getComponent(i / 3 | 0, i % 3)) : position.array;
  const { of, count } = islands(flat, g.index?.array);
  if (count < 2 || count > 20000) return null;
  const boxes = Array.from({ length: count }, () => new THREE.Box3()), p = V(), corner = i => g.index ? g.index.getX(i) : i;
  of.forEach((n, t) => { for (let k = 0; k < 3; k++) boxes[n].expandByPoint(p.fromArray(flat, corner(t * 3 + k) * 3)); });
  const goes = gather(boxes, { least: 0.2 }), lists = new Map();
  of.forEach((n, t) => { const to = goes[n]; if (!lists.has(to)) lists.set(to, []); lists.get(to).push(corner(t * 3), corner(t * 3 + 1), corner(t * 3 + 2)); });
  if (lists.size < 2) return null;
  return [...lists.values()].map(list => {
    const part = new THREE.BufferGeometry();
    // The same corners, only other triangles.
    Object.entries(g.attributes).forEach(([k, a]) => part.setAttribute(k, a));
    part.setIndex(list);
    part.boundingBox = new THREE.Box3();
    list.forEach(i => part.boundingBox.expandByPoint(p.fromArray(flat, i * 3)));
    part.boundingSphere = part.boundingBox.getBoundingSphere(new THREE.Sphere());
    return new THREE.Mesh(part, mesh.material);
  });
}

const RIM = new THREE.Color(0xEF3E36);  // the kit's red
/// Teaches a material to look right where it's cut: a red edge, and the inside of a wall darker than its outside.
function openable(m) {
  if (m.userData.openable) return;
  m.userData.openable = true;
  const has = Object.hasOwn(m, 'onBeforeCompile'), before = m.onBeforeCompile, key = Object.hasOwn(m, 'customProgramCacheKey') ? m.customProgramCacheKey.bind(m) : () => has ? before.toString() : '';
  m.onBeforeCompile = function (shader, renderer) {
    if (has) before.call(this, shader, renderer);
    shader.uniforms.rim = { value: RIM };
    shader.fragmentShader = shader.fragmentShader.replace('void main() {', 'uniform vec3 rim;\nvoid main() {').replace('#include <dithering_fragment>', `#include <dithering_fragment>
      #if NUM_CLIPPING_PLANES > 0
        float left_ = clippingPlanes[0].w - dot(vClipPosition, clippingPlanes[0].xyz);
        if (!gl_FrontFacing) gl_FragColor.rgb *= 0.75;
        if (left_ < min(0.035, fwidth(left_) * 3.0)) gl_FragColor = vec4(rim, 1.0);
      #endif`);
  };
  m.customProgramCacheKey = () => `open ${key()}`;
  m.needsUpdate = true;
}

const plainName = text => String(text).toLowerCase().replace(/[^a-z0-9]+/g, ' ').trim();

export class Pieces {
  /// `object`: the model as the stage holds it, standing still from now on.
  constructor(object) {
    Object.assign(this, { object, units: [], cut: 0, cutting: 0, plane: new THREE.Plane(), planes: null, glass: false, inner: null, isNamed: false });
    object.updateMatrixWorld(true);
    const back = object.matrixWorld.clone().invert(), meshes = [];
    this.box = new THREE.Box3().setFromObject(object).applyMatrix4(back);
    let isAlive = false;
    object.traverseVisible(o => { if (o.isSkinnedMesh || o.isInstancedMesh) isAlive = true; else if (o.isMesh && o.geometry.attributes.position) meshes.push(o); });
    // A body on bones is one body.
    if (isAlive || !meshes.length) return;
    this.isNamed = meshes.some(o => o.userData.part);
    let raw = meshes.map(o => ({ o, place: back.clone().multiply(o.matrixWorld), name: o.userData.part ?? null }));
    // Hardly any pieces of its own: maybe there are some within them.
    if (!this.isNamed && meshes.length < 4) raw = raw.flatMap(r => cutUp(r.o)?.map(o => ({ o, place: r.place, name: null, from: r.o })) ?? [r]);
    const groups = [], byName = new Map();
    for (const r of raw) {
      r.o.geometry.boundingBox ?? r.o.geometry.computeBoundingBox();
      const box = r.o.geometry.boundingBox.clone().applyMatrix4(r.place), same = r.name && byName.get(r.name);
      if (same) { same.all.push(r); same.box.union(box); continue; }
      const made = { all: [r], box, name: r.name };
      groups.push(made);
      if (r.name) byName.set(r.name, made);
    }
    const goes = gather(groups.map(g => g.box)), units = new Map();
    goes.forEach((to, i) => { if (to === i) units.set(i, { name: groups[i].name, also: [], node: new THREE.Group(), box: groups[i].box.clone(), now: 0, goal: 0, wait: 0 }); });
    groups.forEach((g, i) => {
      const unit = units.get(goes[i]);
      if (goes[i] !== i) { unit.box.union(g.box); if (g.name) unit.also.push(g.name); }
      for (const r of g.all) {
        (r.from ?? r.o).removeFromParent();
        // Exactly where it was, also when it was squeezed or mirrored on the way there.
        r.o.matrixAutoUpdate = false;
        r.o.matrix.copy(r.place);
        r.o.userData.unit = unit;
        unit.node.add(r.o);
      }
    });
    this.units = [...units.values()].sort((a, b) => long(b.box) - long(a.box));
    this.units.forEach(u => object.add(u.node));
    spread(this.units.map(u => u.box)).forEach((off, i) => { this.units[i].off = this.units[i].aside = off; });
    object.updateMatrixWorld(true);
  }

  get canPart() { return this.units.length > 1; }
  get isApart() { return this.units.some(u => u.goal > 0); }
  get names() { return [...new Set(this.units.map(u => u.name).filter(Boolean))]; }
  /// Names somebody read off a picture where the pieces had numbers, from 1. Pieces of the same name go together.
  name(names) {
    this.units.forEach((u, i) => { const n = names[i + 1]; if (typeof n === 'string' && n.trim()) { const t = n.trim().slice(0, 32); u.name = t[0].toUpperCase() + t.slice(1); } });
    return this.names;
  }
  find(name) {
    const asked = plainName(name), fits = [u => plainName(u.name) === asked, u => u.also.some(n => plainName(n) === asked), u => plainName(u.name).includes(asked) || asked.includes(plainName(u.name))];
    for (const fit of fits) { const found = asked ? this.units.filter(u => u.name && fit(u)) : []; if (found.length) return found; }
    return [];
  }

  /// One after the other: each goes only as far as it has to, next to what's left and to the ones that are out already.
  slide(units, instant) {
    for (const u of units) {
      if (u.goal > 0) continue;
      const room = new Room(this.box), rest = this.units.filter(o => o !== u);
      rest.forEach(o => room.take(o.box, o.goal ? o.off : V()));
      const home = rest.filter(o => !o.goal);
      u.off = room.out(u.box, unit_(from(u.box, home.length ? home[biggest(home.map(o => o.box))].box : this.box)));
      u.goal = 1;
      if (instant) { u.now = 1; this.place(u); }
    }
  }
  /// All at once, each to its own place.
  apart(instant) { this.units.forEach(u => { u.off = u.aside; this.place(u); }); this.move([...this.units].reverse(), 1, instant); }
  move(units, goal, instant) { units.forEach((u, i) => { u.goal = goal; u.wait = instant ? 0 : i * 0.07; if (instant) { u.now = goal; this.place(u); } }); }
  place(u) { const x = u.now; u.node.position.copy(u.off).multiplyScalar(x * x * (3 - 2 * x)); }
  open(on, glass, instant) {
    this.cutting = on && !glass ? 1 : 0;
    if (instant) this.cut = this.cutting;
    if (this.glass !== !!(on && glass)) this.turnToGlass(!!(on && glass));
  }
  /// Everything back to how it came.
  reset() { this.move(this.units, 0, true); this.open(false, false, true); this.aimCut(V(0, 0, 1), V()); }
  tick(dt) {
    for (const u of this.units) {
      if (u.wait > 0) { u.wait -= dt; continue; }
      if (u.now === u.goal) continue;
      u.now = u.goal > u.now ? Math.min(u.goal, u.now + dt / 0.9) : Math.max(u.goal, u.now - dt / 0.7);
      this.place(u);
    }
    if (this.cut !== this.cutting) this.cut = this.cutting > this.cut ? Math.min(1, this.cut + dt / 1.4) : Math.max(0, this.cut - dt / 0.8);
  }

  /// The cut goes through the middle, facing the viewer: it comes in from the front. `way`: toward the viewer; `at`: where the model is.
  aimCut(way, at) {
    const on = this.cut > 0;
    if (on) {
      const n = V(way.x, 0, way.z).normalize();
      let near = -Infinity;
      for (let i = 0; i < 4; i++) near = Math.max(near, n.x * (i & 1 ? this.box.max.x : this.box.min.x) + n.z * (i & 2 ? this.box.max.z : this.box.min.z));
      const x = this.cut;
      this.plane.normal.copy(n).negate();
      this.plane.constant = near * (1 - x * x * (3 - 2 * x)) + 0.001 + n.dot(at);
    }
    if (on === !!this.planes) return;
    this.planes = on ? [this.plane] : null;
    this.object.traverse(o => [o.material].flat().filter(Boolean).forEach(m => {
      if (on) { openable(m); m.userData.side ??= m.side; m.side = THREE.DoubleSide; } else if (m.userData.side !== undefined) m.side = m.userData.side;
      m.clippingPlanes = this.planes;
      m.needsUpdate = true;
    }));
  }
  /// Is this spot in the half that was cut away?
  isGone(point) { return !!this.planes && this.plane.distanceToPoint(point) < 0; }

  turnToGlass(on) {
    this.glass = on;
    const outside = this.units.filter(u => !this.inner?.has(u));
    for (const u of outside) u.node.children.forEach(o => {
      if (!on) { if (o.userData.solid) { o.material = o.userData.solid; o.renderOrder = o.userData.order; } return; }
      o.userData.solid ??= o.material;
      o.userData.order ??= o.renderOrder;
      const clear = m => { const c = m.clone(); Object.assign(c, { transparent: true, opacity: 0.16, depthWrite: false }); if (Object.hasOwn(m, 'onBeforeCompile')) { c.onBeforeCompile = m.onBeforeCompile; c.customProgramCacheKey = m.customProgramCacheKey; } return c; };
      o.userData.clear ??= Array.isArray(o.userData.solid) ? o.userData.solid.map(clear) : clear(o.userData.solid);
      o.material = o.userData.clear;
      o.renderOrder = 3;
    });
  }

  /// The pieces nobody can see from outside: from all around, hardly any of them shows. Looked for once.
  hidden(renderer) {
    if (this.inner) return this.inner;
    this.inner = new Set();
    this.innerNames = [];
    if (this.units.length < 2) return this.inner;
    // As it is when it's whole, whatever is out right now.
    this.units.forEach(u => u.node.position.set(0, 0, 0));
    const keyOf = o => o.userData.part ?? o.userData.unit ?? null, keys = new Set(), shows = new Map();
    this.units.forEach(u => u.node.children.forEach(o => keys.add(keyOf(o))));
    const middle = this.box.getCenter(V()), r = long(this.box) / 2, eye = new THREE.OrthographicCamera(-r, r, r, -r, 0.01, r * 4);
    for (const way of [V(0, 0, 1), V(0, 0, -1), V(1), V(-1), V(0.01, 1), V(0.01, -1), V(1, 1, 1), V(-1, 0.6, -1)]) {
      eye.position.copy(middle).addScaledVector(way.normalize(), r * 2);
      eye.lookAt(middle);
      eye.updateMatrixWorld(true);
      const together = paint(renderer, this.object, eye, keyOf, { wide: 120 });
      for (const k of keys) {
        const alone = paint(renderer, this.object, eye, keyOf, { wide: 120, only: k }).get(k)?.length ?? 0, seen = together.get(k)?.length ?? 0;
        if (alone > 5) shows.set(k, [...(shows.get(k) ?? []), [seen, alone]]);
      }
    }
    this.units.forEach(this.place);
    const isHidden = k => {
      const all = shows.get(k) ?? [], sum = i => all.reduce((s, x) => s + x[i], 0);
      return sum(1) > 40 && sum(0) < 0.3 * sum(1) && all.every(([seen, alone]) => seen < 0.7 * alone);
    };
    for (const u of this.units) if (isHidden(this.isNamed ? u.name : u)) this.inner.add(u);
    if (this.isNamed) this.innerNames = [...keys].filter(isHidden);
    return this.inner;
  }

  /// Its corners where they're going, for the camera.
  corners() {
    return this.units.flatMap(u => Array.from({ length: 8 }, (_, i) => V(i & 1 ? u.box.max.x : u.box.min.x, i & 2 ? u.box.max.y : u.box.min.y, i & 4 ? u.box.max.z : u.box.min.z).addScaledVector(u.off, u.goal)));
  }
  /// A place on a piece to point at, as seen from `way`, where it is when the model is whole.
  spot(unit, way) {
    const middle = unit.box.getCenter(V()), ray = new THREE.Raycaster(), size = long(unit.box);
    const turned = way.clone().transformDirection(this.object.matrixWorld), here = p => this.object.localToWorld(p.clone().add(unit.node.position));
    this.object.updateMatrixWorld(true);
    const side = V(turned.z, 0, -turned.x).normalize(), up = turned.clone().cross(side);
    for (const r of [0, 0.08, 0.16, 0.24, 0.32]) for (let i = 0; i < (r ? 8 : 1); i++) {
      const from = here(middle).addScaledVector(side, r * size * Math.cos(i * Math.PI / 4)).addScaledVector(up, r * size * Math.sin(i * Math.PI / 4)).addScaledVector(turned, size * 2);
      ray.set(from, turned.clone().negate());
      const hit = ray.intersectObject(unit.node, true)[0];
      if (hit) return this.object.worldToLocal(hit.point.clone()).sub(unit.node.position);
    }
    return middle;
  }
}

/// Paints every part in a color of its own, small and out of sight, and says which pixels show which: a Map from `keyOf` to [x, y] lists.
/// - Parameter only: just the parts with this key.
export function paint(renderer, object, eye, keyOf, { wide = 360, aspect = 1, planes = null, only = null } = {}) {
  const W = wide, H = Math.max(1, Math.round(W / aspect)), keys = [], paints = [], changed = [];
  object.traverse(o => {
    if (!o.isMesh) return;
    const faint = [o.material].flat().every(m => m.transparent && m.opacity < 0.5) || (only && keyOf(o) !== only), key = keyOf(o);
    let i = keys.indexOf(key);
    if (i < 0) { i = keys.push(key) - 1; paints.push(new THREE.MeshBasicMaterial({ color: new THREE.Color().setRGB((i + 1) / 255, 0, 0, THREE.LinearSRGBColorSpace), side: THREE.DoubleSide, toneMapped: false, clippingPlanes: planes })); }
    changed.push([o, o.material, o.visible]);
    if (faint) o.visible = false; else o.material = paints[i];
  });
  const target = new THREE.WebGLRenderTarget(W, H), pixels = new Uint8Array(W * H * 4), scene = new THREE.Scene(), parent = object.parent, clear = renderer.getClearAlpha();
  scene.add(object);
  renderer.setClearAlpha(0);
  renderer.setRenderTarget(target);
  renderer.clear();
  renderer.render(scene, eye);
  renderer.readRenderTargetPixels(target, 0, 0, W, H, pixels);
  renderer.setRenderTarget(null);
  renderer.setClearAlpha(clear);
  parent?.add(object);
  changed.forEach(([o, material, shown]) => { o.material = material; o.visible = shown; });
  paints.forEach(p => p.dispose());
  target.dispose();
  const found = new Map(keys.map(k => [k, []]));
  for (let i = 0; i < W * H; i++) if (pixels[i * 4]) found.get(keys[pixels[i * 4] - 1])?.push([i % W, Math.floor(i / W)]);
  return found;
}
