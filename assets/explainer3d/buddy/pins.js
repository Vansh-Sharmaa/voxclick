// Names on a real model: "POINT 430,520 Faceplate" is a spot in the picture the tutor was shown. A ray through that spot finds the
// place on the model, and the name stays there however it's turned. Parts of a handmade model have names already; only the ones that
// can be seen are pointed at.
import * as THREE from './three.module.min.js';
import { paint } from './pieces.js';

const plain = text => String(text).toLowerCase().replace(/[^a-z0-9 ]+/g, ' ').split(' ').filter(w => w && w !== 'the').map(w => w.length > 3 && /[^su]s$/.test(w) ? w.slice(0, -1) : w);
/// Around a spot, closer ones first: a thin part is easily missed by a hair.
const AROUND = [[0, 0]];
for (const r of [0.012, 0.028, 0.05]) for (let i = 0; i < 6; i++) AROUND.push([r * Math.cos(i * Math.PI / 3), r * Math.sin(i * Math.PI / 3)]);

/// "Human skull" isn't a part of a human skull.
const isWhole = (label, thing) => { const all = plain(thing ?? ''); return plain(label).every(w => all.includes(w) || ['model', 'whole', 'main', 'body'].includes(w)) && plain(label).some(w => all.includes(w)); };

/// The place in a box closest to its middle that isn't inside a smaller part in front of it.
export function middle(box, others) {
  const [x, y] = [(box[0] + box[2]) / 2, (box[1] + box[3]) / 2];
  let best = [x, y], near = Infinity;
  for (let i = 1; i < 10; i++) for (let j = 1; j < 10; j++) {
    const p = [box[0] + (box[2] - box[0]) * i / 10, box[1] + (box[3] - box[1]) * j / 10], d = (p[0] - x) ** 2 + (p[1] - y) ** 2;
    if (d < near && !others.some(o => p[0] > o[0] - 0.03 && p[0] < o[2] + 0.03 && p[1] > o[1] - 0.03 && p[1] < o[3] + 0.03)) { near = d; best = p; }
  }
  return best;
}

/// The middle of the thickest place in a patch of pixels: its edge is taken off until nothing is left. Between two of a kind there's nothing.
export function core(patch, width) {
  for (let left = patch; ;) {
    const own = new Set(left.map(([a, b]) => b * width + a)), inner = left.filter(([a, b]) => [1, -1, width, -width].every(d => own.has(b * width + a + d)));
    if (inner.length) { left = inner; continue; }
    const [x, y] = left[0];
    // What's left can be in several places: the middle of the first one.
    const near = left.filter(([a, b]) => Math.abs(a - x) + Math.abs(b - y) < 12), mid = k => near.reduce((sum, p) => sum + p[k], 0) / near.length, [mx, my] = [mid(0), mid(1)];
    return near.reduce((p, q) => (p[0] - mx) ** 2 + (p[1] - my) ** 2 <= (q[0] - mx) ** 2 + (q[1] - my) ** 2 ? p : q);
  }
}

/// A ray also "hits" lines and loose points from far away. Only a surface counts.
const surfaces = (ray, group) => ray.intersectObject(group, true).filter(h => h.face && h.object.visible && !h.object.isSprite);

/// Where a spot on a body with bones is right now, in its own space: between the same three corners, wherever the bones hold them.
function onSkin(node, [corners, share]) {
  const [a, b, c] = corners.map(i => node.getVertexPosition(i, new THREE.Vector3()));
  return { at: new THREE.Vector3().addScaledVector(a, share[0]).addScaledVector(b, share[1]).addScaledVector(c, share[2]), way: b.clone().sub(a).cross(c.clone().sub(a)).normalize() };
}
/// Which three corners of a skin a hit is between, and how close to each.
function skinOf(hit) {
  const corners = [hit.face.a, hit.face.b, hit.face.c], [a, b, c] = corners.map(i => hit.object.getVertexPosition(i, new THREE.Vector3()));
  const share = new THREE.Triangle(a, b, c).getBarycoord(hit.object.worldToLocal(hit.point.clone()), new THREE.Vector3());
  return share && [corners, share.toArray()];
}

/// Parts that were named and checked ahead of time (packed.js): { name: [where it is, which way it faces, the mesh that says where if it moves,
/// and on a body with bones the three corners it's between, how close to each, and 1 or -1 for the side it's seen from] }.
export function ready(parts, group) {
  const pins = new Map();
  group.updateMatrixWorld(true);
  for (const [name, [at, way, mesh, skin]] of Object.entries(parts)) {
    const node = mesh && group.getObjectByName(mesh), pin = { at: new THREE.Vector3(...at), way: new THREE.Vector3(...way) };
    if (mesh && !node) continue;
    if (node) { Object.assign(pin, { node, own: pin.at, ownWay: pin.way, skin }); follow(pin, group); }
    pins.set(name, pin);
  }
  return pins;
}
/// On a model that moves by itself, a name goes where its part goes. Once that part is cut into pieces, it stays where it was.
function follow(pin, group) {
  let top = pin.node;
  while (top && top !== group) top = top.parent;
  if (!top) return;
  if (pin.skin && pin.node.isSkinnedMesh) {
    const now = onSkin(pin.node, pin.skin);
    [pin.own, pin.ownWay] = [now.at, now.way.multiplyScalar(pin.skin[2])];
  }
  pin.at = group.worldToLocal(pin.node.localToWorld(pin.own.clone()));
  pin.way = pin.ownWay.clone().transformDirection(pin.node.matrixWorld);
}

/// A body with bones reaches further now than in the pose it was measured in: rays would miss its paws.
const rebound = model => model.moves && model.group.traverse(o => { if (o.isSkinnedMesh) { o.computeBoundingSphere(); o.computeBoundingBox(); } });

export class Pins {
  constructor(world, camera, renderer, turnTo) {
    Object.assign(this, { world, camera, renderer, turnTo, all: new Map(), last: null, eye: null, known: new Map(), spots: new Map() });
    world.cleared = () => this.clear();
  }
  model() { return [...this.world.things.values()].find(t => t.kind === 'model') ?? null; }
  /// What was known stays known: going back in a lesson points at the same places.
  clear() { this.all.clear(); this.last = null; this.isCounting = false; }

  /// The camera as it is now: the picture is taken from here.
  remember() {
    this.camera.updateMatrixWorld();
    this.eye = this.camera.clone();
    this.eye.updateMatrixWorld(true);
  }
  parts(model) {
    let isNamed = false;
    model.group.traverse(o => { isNamed ||= !!o.userData.part; });
    if (isNamed) this.spots.set(model.p.of, this.visible(model));
    // Named ahead of time, on the whole model: cut open, it's about what's in there, and somebody has to look.
    else if (model.parts) {
      const isOpen = !!model.pieces?.planes, areReady = !!this.spots.get(model.p.of)?.areReady;
      if (isOpen && areReady) this.spots.delete(model.p.of);
      else if (!isOpen && !areReady) this.spots.set(model.p.of, Object.assign(ready(model.parts, model.group), { areReady: true }));
    }
    return [...(this.spots.get(model.p.of)?.keys() ?? [])];
  }
  /// The named parts that can be seen from here, the biggest first, each with a spot in the middle of what shows of it.
  visible(model) {
    const W = 360, H = Math.max(1, Math.round(W / this.eye.aspect));
    const found = paint(this.renderer, model.outer, this.eye, o => o.userData.part ?? '', { wide: W, aspect: this.eye.aspect, planes: model.pieces?.planes });
    const spots = new Map();
    [...found].filter(([name, seen]) => name && seen.length > 25).sort((a, b) => b[1].length - a[1].length).forEach(([name, seen]) => {
      const best = core(seen, W);
      const pin = this.seen(model, [(best[0] + 0.5) / W, 1 - (best[1] + 0.5) / H]);
      if (pin) spots.set(name, pin);
    });
    return spots;
  }
  /// The parts someone found in the picture, each with its box (0 to 1, top left to bottom right): from now on they have names.
  name(found) {
    const model = this.model();
    if (!model || !this.eye) return [];
    const area = b => (b[2] - b[0]) * (b[3] - b[1]), whole = this.outline(model), spots = new Map();
    for (const { label, box } of found) {
      const name = label[0].toUpperCase() + label.slice(1);
      // The thing itself isn't a part of it, and of two eyes one is enough.
      if (spots.has(name) || isWhole(name, model.p.of) || area(box) <= 0 || area(box) > 0.8 * area(whole)) continue;
      const pin = this.seen(model, middle(box, found.map(f => f.box).filter(b => b !== box && area(b) < area(box) * 0.8)));
      // Two names for one spot: the first is enough.
      if (pin && ![...spots.values()].some(s => s.at.distanceTo(pin.at) < 0.2)) spots.set(name, pin);
    }
    this.spots.set(model.p.of, spots);
    return this.parts(model);
  }
  /// How much of the picture it takes up.
  outline(model) {
    const b = [1, 1, 0, 0];
    for (const p of model.round_ ?? []) {
      const q = p.clone().add(model.outer.position).project(this.eye), x = (q.x + 1) / 2, y = (1 - q.y) / 2;
      [b[0], b[1], b[2], b[3]] = [Math.min(b[0], x), Math.min(b[1], y), Math.max(b[2], x), Math.max(b[3], y)];
    }
    return b[2] > b[0] ? b : [0, 0, 1, 1];
  }

  point(said, line) {
    const model = this.model();
    if (!model || isWhole(said.label, model.p.of)) return false;
    const key = `${model.p.of}|${line}`;
    const pin = this.known.get(key) ?? this.named(model, said.label) ?? (said.at && this.eye && this.seen(model, said.at));
    if (!pin) return false;
    this.known.set(key, pin);
    this.last = { ...pin, label: said.label };
    this.all.delete(said.label);
    this.all.set(said.label, this.last);
    // More than five names hide the thing itself.
    if (this.all.size > 5) this.all.delete(this.all.keys().next().value);
    this.turnTo(pin.way);
    return true;
  }
  /// A part by its name: the same words, or all of one's words in the other.
  named(model, label) {
    const asked = plain(label);
    let best = null, most = 0;
    this.spots.get(model.p.of)?.forEach((pin, name) => {
      const own = plain(name), same = asked.filter(w => own.includes(w)).length;
      const score = same === asked.length || same === own.length ? same / Math.max(own.length, asked.length) : 0;
      if (score > most) { most = score; best = pin; }
    });
    return best;
  }
  /// The names of all the meshes under a spot, the closest first.
  under(model, [x, y]) {
    const ray = new THREE.Raycaster();
    rebound(model);
    ray.setFromCamera(new THREE.Vector2(x * 2 - 1, 1 - y * 2), this.eye);
    return [...new Set(surfaces(ray, model.group).map(h => h.object.name))];
  }
  /// The place on the model under a spot in the picture.
  seen(model, [x, y], mesh = null) {
    const ray = new THREE.Raycaster();
    model.outer.updateMatrixWorld(true);
    rebound(model);
    for (const [dx, dy] of AROUND) {
      ray.setFromCamera(new THREE.Vector2((x + dx) * 2 - 1, 1 - (y + dy) * 2), this.eye);
      let hits = surfaces(ray, model.group);
      // "inside": behind glass that's one piece with what's in it, so not its front and not its back.
      if (mesh === 'inside' && hits.length) {
        const front = hits[0].distance, deep = hits.at(-1).distance - front;
        hits = hits.filter(h => h.distance > front + 0.15 * deep && h.distance < front + 0.85 * deep);
      }
      const hit = hits.find(h => (!mesh || mesh === 'inside' || h.object.name === mesh) && !model.pieces?.isGone(h.point));
      if (!hit) continue;
      const isSkin = hit.object.isSkinnedMesh, skin = isSkin ? skinOf(hit) : null;
      const way = (skin ? onSkin(hit.object, skin).way : hit.face.normal.clone()).transformDirection(hit.object.matrixWorld);
      // Seen from behind (a thin shell): it still faces whoever saw it.
      const isBehind = way.dot(ray.ray.direction) > 0;
      if (isBehind) way.negate();
      const unit = hit.object.userData.unit, at = model.group.worldToLocal(hit.point.clone());
      const pin = { at: unit ? at.sub(unit.node.position) : at, way, unit, mesh: hit.object.name };
      if (model.moves && !unit && (!isSkin || skin))
        Object.assign(pin, { skin: skin && [...skin, isBehind ? -1 : 1], node: hit.object, own: hit.object.worldToLocal(hit.point.clone()), ownWay: way.clone().transformDirection(hit.object.matrixWorld.clone().invert()) });
      return pin;
    }
    return null;
  }

  /// A piece that's sliding out, and its name on it.
  out(model, label, units, way) {
    const unit = units[0];
    this.last = { at: model.pieces.spot(unit, way), way, unit, isPiece: true, label: unit.name ?? label };
    this.all.delete(this.last.label);
    this.all.set(this.last.label, this.last);
  }
  /// The ones that face the viewer now, with where they are.
  shown(model) {
    // Its bones have just moved: without this a name is one step behind a running leg.
    if ([...this.all.values()].some(p => p.node)) model.group.updateMatrixWorld(true);
    return [...this.all.values()].flatMap(p => {
      if (p.node) follow(p, model.group);
      const where = model.group.localToWorld(p.unit ? p.at.clone().add(p.unit.node.position) : p.at.clone()), way = p.way.clone().transformDirection(model.group.matrixWorld);
      return p.isPiece || (!model.pieces?.isGone(where) && way.dot(this.camera.position.clone().sub(where).normalize()) > -0.15) ? [Object.assign(p, { where })] : [];
    });
  }
  /// What was clicked: its part's name, or the name that's already next to it.
  nameOf(model, hit) {
    if (hit.object.userData.part) return hit.object.userData.part;
    if (hit.object.userData.unit?.name) return hit.object.userData.unit.name;
    const at = model.group.worldToLocal(hit.point.clone());
    const near = [...this.all.values()].sort((a, b) => a.at.distanceTo(at) - b.at.distanceTo(at))[0];
    return near && near.at.distanceTo(at) < 0.45 ? near.label : null;
  }
}
