// The stage: keeps what's on it, moves the camera, writes the labels, and tells the app what was clicked.
import * as THREE from './three.module.min.js';
import { parse, numbers, color, yes, list } from './script.js';
import { parts, theme, palette, V, solid } from './parts.js';
import { setSource, prepare } from './model.js';
import { isOpenAlready } from './handmade.js';
import { Pins } from './pins.js';
import { APART } from './pieces.js';

// Changing one of these eases to the new value; anything else redraws the part.
const LIVE = new Set(['at', 'size', 'speed', 'glow', 'strength', 'open', 'loud', 'highlight', 'done', 'spin', 'rotate', 'swing', 'label', 'reverse', 'pulse', 'thrust', 'fire']);
const LIVE_TOO = { wave: ['height', 'length'], spring: ['height', 'length'] };
const REFERS = ['from', 'to', 'toward', 'along', 'path', 'around', 'of', 'through', 'lens', 'mesh', 'with', 'orbit', 'orbits'];
const LINES = new Set(['wire', 'flow', 'arrow', 'line', 'rays', 'wave', 'field']);
// These belong around or in other things.
const INSIDE = new Set(['ring', 'field', 'loop', 'coil', 'text', 'lens', 'planet', 'graph', 'bars', 'plate', ...LINES]);
const TWO_ENDS = new Set(['battery', 'bulb', 'resistor', 'switch', 'coil']);
const FITS = new Set(['helix', 'atom', 'molecule', 'engine', 'bulb', 'battery', 'person', 'spring', 'device', 'gear']);
const ease = x => 1 - (1 - x) ** 3;
const spring = x => x >= 1 ? 1 : 1 + 2.2 * (x - 1) ** 3 + 1.2 * (x - 1) ** 2;

class Thing {
  constructor(world, said) {
    Object.assign(this, { world, id: said.id, name: said.name ?? said.id, kind: said.kind, said: said.said, p: said.props, values: {}, phase: 0, angle: 0, turn: 0, grown: 0, age: 0, used: new Set(), dt: 0 });
    this.build();
  }
  build() {
    this.discard();
    this.meshed = false;
    Object.assign(this, { outer: new THREE.Group(), group: new THREE.Group(), extras: [], names: [], solids: [], grow: null, place: null, driver: null, extent: null, reach: 0, spinAxis: 'y', usualSpin: 0 });
    this.outer.add(this.group);
    this.outer.userData.thing = this;
    this.ref = JSON.stringify(this.world.refs(this));
    const made = parts[this.kind](this) ?? {};
    Object.assign(this, { path: made.path, anchors: made.anchors ?? {}, out: made.out, absolute: made.absolute, words: made.words, update: made.update, pathParent: made.pathParent, center: made.center });
    if (!this.meshed && (this.p.at || !this.place)) this.place = this.world.spot(this.p.at, this) ?? this.place ?? this.world.freeSpot(this);
    if (this.absolute) this.place = V();
    else this.p.at && !this.rides && !this.settled && (this.nudge = true);
    if (!this.rides) this.outer.position.copy(this.moving ?? this.place);
    const turn = numbers(this.p.rotate).map(d => d * Math.PI / 180);
    if (turn.length === 3) this.outer.rotation.set(...turn); else if (turn.length) this.outer.rotation.z = turn[0];
    this.world.root.add(this.outer);
    this.group.updateMatrixWorld(true);
    this.box = new THREE.Box3();
    this.group.traverse(o => {
      if (!o.isMesh || o.isInstancedMesh || o.userData.ink) return;
      o.geometry.boundingBox ?? o.geometry.computeBoundingBox();
      this.box.union(o.geometry.boundingBox.clone().applyMatrix4(new THREE.Matrix4().copy(this.outer.matrixWorld).invert().multiply(o.matrixWorld)));
    });
    if (this.words) this.box.set(V(-0.13 * this.words.length, -0.35, -0.05), V(0.13 * this.words.length, 0.35, 0.05));
    if (this.box.isEmpty()) this.box.set(V(-0.05, -0.05, -0.05), V(0.05, 0.05, 0.05));
    this.extent?.forEach(p => this.box.expandByPoint(p));
    this.round = this.box.getSize(V()).length() / 2 / Math.sqrt(3) * 1.1;
  }
  discard() {
    [this.outer, ...(this.extras ?? [])].forEach(o => {
      o?.removeFromParent();
      o?.traverse(x => { x.geometry?.dispose(); if (x.material && x.material.side !== THREE.BackSide && x.material.colorWrite) { x.material.map?.dispose(); x.material.dispose(); } });
    });
  }
  // What the parts use to draw themselves.
  n(name, usual) { return numbers(this.p[name])[0] ?? usual; }
  color(usual) { return color(this.p.color ?? this.p.colour, usual); }
  solid(geometry, usual) {
    const mesh = solid(geometry, this.color(usual), { ghost: yes(this.p.ghost) || yes(this.p.transparent), ink: 0.035 / Math.max(1, this.n('size', 1)) ** 0.8 });
    this.solids.push(mesh.material);
    return mesh;
  }
  rope(mesh) { this.grow = mesh.userData.grow; this.group.add(mesh); }
  v(name, usual, read) {
    const goal = read ? (read(this.p[name]) ? 1 : 0) : this.n(name, usual), now = this.values[name];
    return (this.values[name] = now === undefined ? goal : now + (goal - now) * Math.min(1, this.dt * 4));
  }
  ends(a, b) { return this.world.ends(this, a, b); }
  run() { return this.world.run(this); }

  tick(dt, time) {
    this.dt = dt;
    this.time = time;
    this.age += dt;
    this.grown = this.leaving ? Math.max(0, 1 - this.age / 0.3) : Math.min(1, this.grown + dt / (this.grow ? 0.9 : 0.55));
    if (!this.rides && !this.absolute) {
      if (this.follows) this.place = this.world.goal(this.follows) ?? this.place;
      this.outer.position.lerp(this.place, Math.min(1, dt * 4.5));
    }
    this.update?.(dt);
    if (this.grow) this.grow(ease(this.grown));
    const pop = this.absolute || this.grow ? (this.leaving ? Math.max(0.001, this.grown) : 1) : Math.max(0.001, spring(this.grown));
    const beat = this.p.pulse && !/no|off|^0/i.test(this.p.pulse) ? 1 + 0.07 * Math.sin(time * 5) : 1;
    this.outer.scale.setScalar(pop * beat * (this.absolute ? 1 : Math.max(0.05, this.v('size', 1))));
    this.solids.forEach(m => { m.emissiveIntensity = Math.min(2, this.v('glow', 0)) * 0.45; });
    if (this.kind !== 'gear' && (this.p.spin || this.usualSpin)) {
      const usual = yes(this.p.spin) ? 0.25 : this.usualSpin;
      this.turn += dt * (yes(this.p.spin) && !numbers(this.p.spin).length ? usual : Math.max(-1.2, Math.min(1.2, this.v('spin', usual)))) * TAU;
      const axis = (/[xyz]/i.exec(this.p.axis ?? '')?.[0] ?? this.spinAxis).toLowerCase();
      this.group.rotation[axis] = this.turn;
    }
  }
}
const TAU = Math.PI * 2;

class World {
  constructor() {
    this.root = new THREE.Group();
    this.things = new Map();
    this.leaving = [];
    this.waiting = [];
  }
  /// A real object came in, or couldn't be had: the app wants to know.
  arrived(thing) { tell({ model: thing.p.of ?? thing.id, credit: thing.credit ?? '', id: thing.libraryID ?? '' }); }
  missing(thing) { tell({ missing: thing.p.of ?? thing.id }); this.remove(thing.id); }
  find(name) {
    if (!name) return null;
    const id = String(name).toLowerCase().trim().split('.')[0];
    if (this.things.has(id)) return this.things.get(id);
    const all = [...this.things.values()];
    if (numbers(id).length && !/[a-z]/.test(id)) return null;
    return all.find(t => t.p.label?.toLowerCase() === id) ?? all.find(t => t.kind === id || t.said === id) ?? null;
  }
  /// Everything that goes by a name: two wires both called "loop" are one loop.
  findAll(name) {
    const one = this.find(name);
    return one ? [...this.things.values()].filter(t => t === one || t.name === one.name) : [];
  }
  goal(thing) { return thing ? (thing.rides ? thing.outer.position : thing.place).clone() : null; }

  /// "1,2", "1,2,0", "above lamp", "lamp".
  spot(text, self) {
    if (!text) return null;
    const words = String(text).toLowerCase().split(/[\s,:]+/), other = words.map(w => this.find(w)).find(t => t && t !== self);
    if (other) {
      const way = { above: V(0, 1), over: V(0, 1), top: V(0, 1), below: V(0, -1), under: V(0, -1), bottom: V(0, -1), left: V(-1), right: V(1), front: V(0, 0, 1), behind: V(0, 0, -1) }[words.find(w => /above|over|top|below|under|bottom|left|right|front|behind/.test(w))];
      const base = this.goal(other).add(other.absolute ? other.box.getCenter(V()) : V());
      if (!way) return base;
      const size = other.box.getSize(V());
      return base.add(way.multiplyScalar(Math.abs(way.dot(size)) / 2 + 0.9));
    }
    const n = numbers(text);
    return n.length ? V(n[0], n[1] ?? 0, n[2] ?? 0).clampLength(0, 60) : null;
  }
  /// Nobody said where: to the right of what's there.
  freeSpot() {
    if (!this.things.size) return V();
    let right = -Infinity;
    this.things.forEach(t => { if (!t.absolute && t.place) right = Math.max(right, t.place.x + t.box.max.x * t.n('size', 1)); });
    return right === -Infinity ? V() : V(right + 1.2);
  }
  /// Where the things it's drawn between are now, to notice when they've moved.
  refs(thing) {
    return REFERS.flatMap(k => thing.p[k] ? list(thing.p[k]) : []).map(id => this.find(id)).filter(t => t && t !== thing)
      .map(t => t.outer.position.toArray().map(x => +x.toFixed(2)));
  }
  end(text, other) {
    const target = this.find(text);
    if (!target) { const n = numbers(text); return n.length ? { p: V(n[0], n[1] ?? 0, n[2] ?? 0) } : null; }
    return { target, name: String(text).toLowerCase().trim().split('.')[1] };
  }
  middle(t) { return t.absolute && t.path ? t.path.getPointAt(0.5).clone() : (t.rides ? t.outer.position : t.moving ?? t.place).clone().add(t.center ?? V()); }

  ends(thing, a, b) {
    const p = thing.p, start = this.end(p.from), stop = this.end(p.to ?? p.toward), way = numbers(p.dir ?? p.direction);
    const named = /up|down|left|right|velocity|toward|away/i.exec(p.dir ?? p.direction ?? '')?.[0].toLowerCase();
    const middle = e => e.target ? (e.name && e.target.anchors[e.name] ? this.anchor(e.target, e.name) : this.middle(e.target)) : e.p;
    let from = start ? middle(start) : this.spot(p.at, thing) ?? null, to = stop ? middle(stop) : null;
    const length = thing.n('length', 1.4);
    if (!to && from) {
      const go = way.length >= 2 ? V(way[0], way[1], way[2] ?? 0) : named === 'velocity' ? (start?.target?.velocity ?? V(1)).clone().multiplyScalar(length)
        : { up: V(0, length), down: V(0, -length), left: V(-length), right: V(length) }[named] ?? b.clone().sub(a);
      to = from.clone().add(go);
      if (start?.target) from.addScaledVector(go.clone().normalize(), start.target.round * start.target.n('size', 1));
      if (start?.target) to.addScaledVector(go.clone().normalize(), start.target.round * start.target.n('size', 1));
      return [from, to];
    }
    if (!from && to) from = to.clone().sub(b.clone().sub(a));
    if (!from) return [a, b];
    // Between things: from the edge of one to the edge of the other.
    const line = to.clone().sub(from), far = line.length(), unit = line.clone().normalize();
    const back = e => e?.target && !e.name && !e.target.absolute ? Math.min(far * 0.4, e.target.round * e.target.n('size', 1) + 0.1) : 0;
    const f = from.clone().addScaledVector(unit, back(start)), g = to.clone().addScaledVector(unit, -back(stop));
    if (p.toward && !p.to) { const reach = Math.min(length, f.distanceTo(g)); g.copy(f).addScaledVector(unit, reach); }
    return [f, g];
  }
  anchor(t, name) { return t.anchors[name].clone().multiplyScalar(t.n('size', 1)).applyEuler(t.outer.rotation).add(t.moving ?? t.place); }

  /// A wire's way: out of one connector, around the corner, into the other.
  run(thing) {
    const p = thing.p, a = this.end(p.from) ?? { p: V(-1) }, b = this.end(p.to) ?? { p: V(1) };
    thing.chosen ??= {};
    const middle = e => e.target ? this.middle(e.target) : e.p;
    const connect = (e, key, other) => {
      if (!e.target) return { p: e.p };
      const t = e.target, names = Object.keys(t.anchors);
      let name = [e.name, { positive: 'plus', negative: 'minus', '+': 'plus', '-': 'minus', in: 'left', out: 'right' }[e.name], thing.chosen[key]].find(n => n && t.anchors[n]);
      if (!name && t.out) {
        const free = names.filter(n => t.out[n] && !t.used.has(n)), pick = free.length ? free : names.filter(n => t.out[n]);
        name = t.kind === 'battery' ? pick[0] : pick.sort((x, y) => this.anchor(t, x).distanceTo(other) - this.anchor(t, y).distanceTo(other))[0];
      }
      if (name) {
        thing.chosen[key] = name;
        t.used.add(name);
        return { p: this.anchor(t, name), d: t.out?.[name]?.clone().applyEuler(t.outer.rotation) };
      }
      const c = this.middle(t), way = other.clone().sub(c).normalize();
      return { p: c.addScaledVector(way, t.round * t.n('size', 1) * 0.95) };
    };
    let s, e;
    if (b.target?.kind === 'battery') { e = connect(b, 'to', middle(a)); s = connect(a, 'from', e.p); } else { s = connect(a, 'from', middle(b)); e = connect(b, 'to', s.p); }
    const via = numbers(p.via), between = [];
    for (let i = 0; i + 1 < via.length; i += 2) between.push(V(via[i], via[i + 1]));
    if (between.length) return bend([s.p, ...between, e.p]);
    const out = 0.55, flat = d => d && Math.abs(d.x) > 0.9;
    if (flat(s.d) && flat(e.d)) {
      if (s.d.x * e.d.x > 0) {
        const x = s.d.x > 0 ? Math.max(s.p.x, e.p.x) + out : Math.min(s.p.x, e.p.x) - out;
        return bend([s.p, V(x, s.p.y, s.p.z), V(x, e.p.y, e.p.z), e.p]);
      }
      if ((e.p.x - s.p.x) * s.d.x > 0.3) {
        const x = (s.p.x + e.p.x) / 2;
        return bend(Math.abs(s.p.y - e.p.y) < 0.05 ? [s.p, e.p] : [s.p, V(x, s.p.y, s.p.z), V(x, e.p.y, e.p.z), e.p]);
      }
      const y = Math.abs(s.p.y - e.p.y) < 0.8 ? Math.min(s.p.y, e.p.y) - 1.2 : (s.p.y + e.p.y) / 2;
      return bend([s.p, V(s.p.x + s.d.x * out, s.p.y), V(s.p.x + s.d.x * out, y), V(e.p.x + e.d.x * out, y), V(e.p.x + e.d.x * out, e.p.y), e.p]);
    }
    if (s.d || e.d) {
      const from = s.d ? s.p.clone().addScaledVector(s.d, out) : s.p, to = e.d ? e.p.clone().addScaledVector(e.d, out) : e.p;
      const corner = flat(s.d) || (e.d && !flat(e.d)) ? V(to.x, from.y, from.z) : V(from.x, to.y, from.z);
      return bend([s.p, from, corner, to, e.p]);
    }
    return bend([s.p, e.p]);
  }

  do(said, instant) {
    if (said.verb === 'CLEAR') { this.cleared?.(); this.waiting = []; this.circuit = null; [...this.things.keys()].forEach(id => this.remove(id, instant)); return true; }
    if (said.verb === 'ADD' && said.kind === 'circuit') {
      // The parts in order; the wires between them, once around, are drawn here, so none can be too many.
      const ids = [...new Set(list(said.props.parts ?? said.props.through ?? said.props.along ?? ''))];
      if (ids.length < 2) return false;
      if (ids.some(id => !this.find(id))) { this.waiting.push(said); return true; }
      this.circuit = null;
      // Wires that were there first between the same parts: the circuit takes their place.
      const own = ids.map(id => this.find(id)), old = [...this.things.values()].filter(t => t.kind === 'wire' && [t.p.from, t.p.to].every(id => own.includes(this.find(id))));
      old.forEach(t => this.remove(t.id, true));
      this.things.forEach(t => { if (t.kind === 'flow' && !t.p.from && !list(t.p.along ?? t.p.path).some(id => this.find(id)?.path && !own.includes(this.find(id)))) t.lost = true; });
      ids.forEach((id, i) => this.do({ ...said, kind: 'wire', said: 'wire', named: true, props: { from: id, to: ids[(i + 1) % ids.length], ...(said.props.color ? { color: said.props.color } : {}) } }, instant));
      this.circuit = { id: [...this.things.values()].filter(t => t.kind === 'wire').at(-1).name ?? said.id, parts: ids.map(id => this.find(id).id) };
      this.things.forEach(t => { if (t.lost) { t.lost = false; t.p.along = this.circuit.id; delete t.p.path; t.build(); } });
      return true;
    }
    if (said.verb === 'ADD') {
      const p = said.props, before = this.things.get(said.id);
      // "ADD ring earth", "ADD orbit earth": more about something that's there.
      if (before?.kind === 'planet' && said.named && said.kind === 'ring') return this.do({ verb: 'SET', id: said.id, props: { ring: 'yes' } }, instant);
      if (before && said.named && said.said === 'orbit') return this.do({ verb: 'SET', id: said.id, props: p }, instant);
      // "ADD switch open=no", with a switch already there: that one.
      const alike = [...this.things.values()].filter(t => t.said === said.said);
      if (!said.named && !p.at && !p.label && !LINES.has(said.kind) && alike.length === 1 && Object.keys(p).length) return this.do({ verb: 'SET', id: alike[0].id, props: p }, instant);
      // The circuit has its wires already: the same ones again would short it, and what flows through them flows around it.
      if (this.circuit && said.kind === 'wire' && [p.from, p.to].every(id => this.circuit.parts.includes(this.find(id)?.id))) return true;
      if (this.circuit && said.kind === 'flow' && !p.from) {
        const known = list(p.along ?? p.path).filter(id => { const t = this.find(id); return t?.path && !this.circuit.parts.includes(t.id); });
        if (!known.length) { p.along = this.circuit.id; delete p.path; }
      }
      // Tied to something that isn't there yet: it comes when that does.
      const missing = REFERS.flatMap(k => p[k] ? list(p[k]) : []).filter(id => /[a-z]/i.test(id) && !this.find(id));
      if (missing.length && ['wire', 'flow', 'arrow', 'field', 'line'].includes(said.kind)) { this.waiting.push(said); return true; }
      // The same name again: the same thing drawn anew, or one more of its kind.
      let again = before;
      if (before && (before.kind !== said.kind || LINES.has(said.kind) || (p.at && p.at !== before.p.at))) {
        said.name = before.name;
        for (let i = 2; this.things.has(said.id); i++) said.id = `${said.name}${i}`;
        again = null;
      }
      if (said.kind === 'bars') again = [...this.things.values()].find(t => t.kind === 'bars') ?? null;
      if (again && again.id !== said.id) this.things.delete(again.id);
      const thing = new Thing(this, said);
      again?.discard();
      if (instant || again) thing.grown = 1;
      this.things.set(said.id, thing);
      if (thing.nudge) { this.reveal(thing); this.settle(thing); }
      if (thing.kind === 'wire') this.tidyLoop(instant);
      const late = this.waiting;
      this.waiting = [];
      late.forEach(w => this.do(w, instant));
      return true;
    }
    const thing = this.find(said.id);
    if (!thing) return false;
    if (said.verb === 'SET' && !said.one) {
      const all = this.findAll(said.id);
      if (all.length > 1 && all.every(t => t.kind === thing.kind)) { all.forEach(t => this.do({ ...said, id: t.id, one: true, props: { ...said.props } }, instant)); return true; }
    }
    if (said.verb === 'REMOVE') { this.remove(thing.id, instant); return true; }
    if (said.verb === 'SWAP') { if (!thing.swap) return false; thing.swap(...said.places); return true; }
    if (said.verb === 'SET') {
      const live = Object.keys(said.props).every(k => LIVE.has(k) || LIVE_TOO[thing.kind]?.includes(k)) && !(thing.kind === 'flow' && said.props.size);
      const spin = thing.kind === 'gear' && said.props.spin ? { speed: said.props.spin } : {};
      if (thing.arrange && said.props.values) {
        const to = numbers(said.props.values), now = thing.values_();
        if (to.length === now.length && String([...to].sort()) === String([...now].sort())) { thing.arrange(to); thing.p.values = said.props.values; delete said.props.values; if (!Object.keys(said.props).length) return true; }
      }
      Object.assign(thing.p, said.props, spin);
      if (said.props.at && !thing.absolute) {
        thing.place = this.spot(said.props.at, thing) ?? thing.place;
        if (instant) thing.outer.position.copy(thing.place);
      }
      if (instant) thing.values = {};
      if (!live || (said.props.at && thing.absolute) || said.props.rotate) thing.build();
      return true;
    }
    return false;
  }
  /// One loop through four parts or more: the wires go around the outside in the order the parts sit there, and the ones at
  /// the sides stand up. In a series circuit the order changes nothing.
  tidyLoop() {
    const wires = [...this.things.values()].filter(t => t.kind === 'wire' && !t.p.via), links = new Map();
    for (const w of wires) {
      const ends = [this.find(w.p.from), this.find(w.p.to)];
      if (ends.some(e => !e || !TWO_ENDS.has(e.kind)) || ends[0] === ends[1]) return;
      ends.forEach((e, i) => links.set(e, [...(links.get(e) ?? []), ends[1 - i]]));
    }
    const parts = [...links.keys()];
    if (parts.length < 4 || wires.length !== parts.length || ![...links.values()].every(l => l.length === 2) || !parts.some(p => p.kind === 'battery')) return;
    const seen = new Set();
    for (let at = parts[0]; at && !seen.has(at);) { seen.add(at); at = links.get(at).find(x => !seen.has(x)); }
    if (seen.size !== parts.length) return;
    const middle = parts.reduce((s, p) => s.add(p.place), V()).divideScalar(parts.length), angle = p => Math.atan2(p.place.y - middle.y, p.place.x - middle.x);
    parts.sort((a, b) => angle(a) - angle(b));
    const start = parts.findIndex(p => p.kind === 'battery'), order = [...parts.slice(start), ...parts.slice(0, start)];
    // Each part's two ends: the one before it around the loop, and the one after (counterclockwise, from plus).
    const ends = new Map(order.map(p => {
      const off = p.place.clone().sub(middle), side = Math.abs(off.x) > Math.abs(off.y) * 1.2 && p.kind !== 'battery';
      if (side && !p.p.rotate) { p.p.rotate = p.kind === 'bulb' ? (off.x > 0 ? '-90' : '90') : '90'; p.build(); }
      if (p.kind === 'battery') return [p, off.y <= 0 ? ['minus', 'plus'] : ['plus', 'minus']];
      if (side) return [p, p.kind === 'bulb' ? ['right', 'left'] : off.x > 0 ? ['left', 'right'] : ['right', 'left']];
      return [p, off.y > 0 ? ['right', 'left'] : ['left', 'right']];
    }));
    order.forEach(p => p.used.clear());
    wires.forEach((w, i) => {
      const a = order[i], b = order[(i + 1) % order.length];
      Object.assign(w.p, { from: `${a.id}.${ends.get(a)[1]}`, to: `${b.id}.${ends.get(b)[0]}` });
      w.chosen = {};
      w.build();
    });
    this.things.forEach(t => { if (t.kind === 'flow') t.build(); });
  }
  /// Something put inside a solid thing: the outer one turns see-through.
  reveal(thing) {
    // On the very same spot as a ball or a box, but too big for it: it's meant to be inside.
    const around = FITS.has(thing.kind) && [...this.things.values()].find(o => o !== thing && ['ball', 'box'].includes(o.kind) && !o.rides && o.place?.distanceTo(thing.place) < 0.1);
    if (around) {
      const a = this.bounds(thing).getSize(V()), b = this.bounds(around).getSize(V()), fit = 0.75 * Math.min(b.x / a.x, b.y / a.y);
      if (fit < 0.75) { thing.p.size = String((parseFloat(thing.p.size) || 1) * Math.max(0.2, fit)); thing.build(); }
    }
    const mine = this.bounds(thing), size = mine.getSize(V()).length();
    for (const o of this.things.values()) {
      if (o === thing || !['ball', 'box', 'tube', 'planet'].includes(o.kind) || o.rides) continue;
      const box = this.bounds(o);
      if (!box.containsPoint(mine.getCenter(V())) || box.getSize(V()).length() < size * 1.5) continue;
      const flat = V(1, 1, 0), a = mine.getSize(V()).multiply(flat), b = box.getSize(V()).multiply(flat);
      if (a.x > b.x || a.y > b.y) continue;
      if (!yes(o.p.ghost)) { o.p.ghost = 'yes'; o.build(); }
      return true;
    }
    return false;
  }
  /// Two things of a size on the same spot hide each other: the new one steps up.
  settle(thing) {
    const hollow = t => yes(t.p.ghost) && ['ball', 'box', 'tube', 'planet', 'cloud'].includes(t.kind);
    if (hollow(thing) || thing.words || INSIDE.has(thing.kind)) return;
    for (let tries = 0; tries < 4; tries++) {
      const mine = this.bounds(thing), size = mine.getSize(V()), other = [...this.things.values()].find(o => {
        if (o === thing || o.absolute || o.rides || o.words || hollow(o) || INSIDE.has(o.kind) || !o.place) return false;
        const box = this.bounds(o), theirs = box.getSize(V()), shared = box.clone().intersect(mine);
        if (shared.isEmpty()) return false;
        const s = shared.getSize(V()), a = size.x * size.y, b = theirs.x * theirs.y;
        // Alike and half hidden, or small and lost in front of something solid.
        return s.x * s.y > 0.45 * Math.min(a, b) && (Math.min(a, b) > 0.2 * Math.max(a, b) || (s.x * s.y > 0.8 * a && !thing.p.at.split(',')[2]));
      });
      if (!other) return;
      const box = this.bounds(other), up = thing.place.y >= box.getCenter(V()).y - 0.01;
      // Where the thing hangs in its own box: a cone's or a bulb's middle isn't its center.
      const off = mine.getCenter(V()).sub(thing.place);
      if ([...this.things.values()].some(o => hollow(o) && this.bounds(o).containsPoint(thing.place))) thing.place = V(box.max.x + size.x / 2 + 0.25 - off.x, thing.place.y, thing.place.z);
      else thing.place = V(thing.place.x, (up ? box.max.y + size.y / 2 + 0.35 : box.min.y - size.y / 2 - 0.35) - off.y, thing.place.z);
      thing.outer.position.copy(thing.place);
    }
  }
  remove(id, instant) {
    const thing = this.things.get(id);
    this.things.delete(id);
    Object.entries(thing.chosen ?? {}).forEach(([key, name]) => this.find(thing.p[key])?.used.delete(name));
    if (instant) return thing.discard();
    Object.assign(thing, { leaving: true, age: 0 });
    this.leaving.push(thing);
  }
  tick(dt, time) {
    for (const t of this.things.values()) {
      // Something it hangs on has moved: draw it again, where that is now.
      if (t.absolute || t.kind === 'field') {
        const now = JSON.stringify(this.refs(t));
        if (now !== t.ref) { this.moved(t); t.build(); }
      }
      t.tick(dt, time);
    }
    this.leaving = this.leaving.filter(t => { t.tick(dt, time); if (t.grown <= 0) t.discard(); return t.grown > 0; });
  }
  moved(t) { REFERS.forEach(k => { const o = t.p[k] && this.find(t.p[k]); if (o && !o.rides && !o.absolute) o.moving = o.outer.position.clone(); }); queueMicrotask(() => this.things.forEach(o => { o.moving = null; })); }
  bounds(thing) {
    if (thing.reach) { const c = this.goal(this.find(thing.p.orbit ?? thing.p.around ?? thing.p.orbits) ?? thing), r = thing.reach * 0.86; return new THREE.Box3(c.clone().sub(V(r, 0.6, r)), c.clone().add(V(r, 0.6, r))); }
    const b = thing.box.clone(), s = thing.absolute ? 1 : thing.n('size', 1);
    b.min.multiplyScalar(s); b.max.multiplyScalar(s);
    return thing.absolute ? b : b.translate(thing.rides ? thing.outer.position : thing.place);
  }
}

import { bentPath as bend } from './parts.js';

// The view.

const holder = document.getElementById('stage'), labels = document.getElementById('labels');
const renderer = new THREE.WebGLRenderer({ antialias: true, alpha: true, preserveDrawingBuffer: false });
renderer.localClippingEnabled = true;  // for looking inside a real model
renderer.setPixelRatio(Math.min(2, devicePixelRatio));
holder.appendChild(renderer.domElement);
prepare(renderer);
const scene = new THREE.Scene(), camera = new THREE.PerspectiveCamera(30, 1, 0.1, 300), world = new World(), pins = new Pins(world, camera, renderer, way => turnTo(way));
scene.add(world.root, new THREE.HemisphereLight(0xffffff, 0xd8d2c0, 1.7));
const sun = new THREE.DirectionalLight(0xffffff, 1.7);
sun.position.set(-3, 6, 8);
scene.add(sun);

const view = { az: 0.3, el: 0.24, zoom: 1, on: null, mine: false, target: V(), distance: 12, nowAz: 0.3, nowEl: 0.24, ready: false };
let paused = false, pace = 1, time = 0, last = performance.now(), title = '', picked = null, pickedUntil = 0;
const tell = message => window.webkit?.messageHandlers?.stage?.postMessage(message);

const corners = (b, into) => { for (let i = 0; i < 8; i++) into.push(V(i & 1 ? b.max.x : b.min.x, i & 2 ? b.max.y : b.min.y, i & 4 ? b.max.z : b.min.z)); };

function aim(dt) {
  const box = new THREE.Box3(), focus = view.on && world.find(view.on);
  if (focus) box.union(world.bounds(focus)).expandByScalar(0.9); else world.things.forEach(t => { if (t.pieces?.isApart) t.pieces.corners().forEach(p => box.expandByPoint(p.add(world.goal(t)))); else box.union(world.bounds(t)); });
  const spots = [];
  if (!focus) world.things.forEach(t => {
    if (t.pieces?.isApart) t.pieces.corners().forEach(p => spots.push(p.add(world.goal(t)))); else if (t.round_) { const c = world.goal(world.find(t.p.orbit ?? t.p.around ?? t.p.orbits) ?? t); t.round_.forEach(p => spots.push(p.clone().add(c))); } else corners(world.bounds(t), spots);
  });
  if (box.isEmpty()) box.set(V(-2, -1.5, -1), V(2, 1.5, 1));
  const k = view.ready ? Math.min(1, dt * 3) : 1;
  const sway = view.mine ? 0 : Math.sin(time * 0.35) * 0.09;
  view.nowAz += (view.az - view.nowAz) * Math.min(1, dt * (view.mine ? 14 : 3));
  view.nowEl += (view.el - view.nowEl) * Math.min(1, dt * (view.mine ? 14 : 3));
  const az = view.nowAz + sway, el = view.nowEl, way = V(Math.sin(az) * Math.cos(el), Math.sin(el), Math.cos(az) * Math.cos(el));
  const right = V(Math.cos(az), 0, -Math.sin(az)), up = way.clone().cross(right), center = box.getCenter(V());
  const tall = Math.tan(camera.fov * Math.PI / 360), wide = tall * camera.aspect;
  let far = 3;
  if (!spots.length) corners(box, spots);
  for (const s of spots) {
    const c = s.sub(center);
    far = Math.max(far, c.dot(way) + (Math.abs(c.dot(up)) + 0.45) / tall / 0.9, c.dot(way) + (Math.abs(c.dot(right)) + 0.3) / wide / 0.9);
  }
  view.target.lerp(center, k);
  view.distance += (far * view.zoom - view.distance) * k;
  view.ready = world.things.size > 0;
  camera.position.copy(view.target).addScaledVector(way, view.distance);
  camera.lookAt(view.target);
}

// Labels sit just above their things and step aside for each other.
const tags = new Map();
function tag(key, text, kind) {
  let t = tags.get(key);
  if (!t) { t = { el: document.createElement('div'), shift: 0 }; tags.set(key, t); labels.appendChild(t.el); }
  if (t.text !== text) { t.el.textContent = text; t.text = text; t.w = 0; }
  const name = `on${kind === 'words' ? ' words' : ''}${kind === 'picked' ? ' picked' : ''}`;
  if (t.el.className !== name) { t.el.className = name; t.w = 0; }
  if (!t.w) { t.w = t.el.offsetWidth; t.h = t.el.offsetHeight; }
  t.seen = true;
  return t;
}
const project = p => { const q = p.project(camera); return { x: (q.x + 1) / 2 * innerWidth, y: (1 - q.y) / 2 * innerHeight }; };
const credit = document.getElementById('credit');
function write() {
  tags.forEach(t => { t.seen = false; });
  const thanks = [...world.things.values()].map(t => t.credit).filter(Boolean).join(' · ');
  if (credit.textContent !== thanks) credit.textContent = thanks;
  const wanted = [];
  world.things.forEach(t => {
    if (t.words) wanted.push([tag(t.id, t.words, 'words'), project(t.outer.position.clone()), true]);
    else if (t.p.label && !/^(none|no)$/i.test(t.p.label)) {
      let spot, beside = false;
      if (t.extent) {
        spot = project(V((t.extent[0].x + t.extent[1].x) / 2, t.box.max.y, t.box.max.z));
      } else if (t.absolute && t.path) {
        const mid = t.path.getPointAt(t.kind === 'flow' ? 0.3 : 0.5).clone();
        spot = project((t.pathParent ?? t.group).localToWorld(mid));
        spot.y -= 8;
        if (t.kind === 'arrow' || t.kind === 'line') {
          // Beside it, not over it.
          const a = project(t.path.getPointAt(0).clone()), b = project(t.path.getPointAt(1).clone());
          if (Math.abs(b.y - a.y) > Math.abs(b.x - a.x)) { spot.x += 8; spot.y += 8; beside = true; }
        }
      } else {
        const top = V((t.box.min.x + t.box.max.x) / 2, t.box.max.y, (t.box.min.z + t.box.max.z) / 2).multiplyScalar(t.n('size', 1));
        spot = project(t.outer.position.clone().add(top));
        spot.y -= 5;
      }
      wanted.push([tag(t.id, t.p.label, picked === t.id && performance.now() < pickedUntil ? 'picked' : ''), spot, beside ? null : false]);
    }
    // While somebody finds out what the pieces are called.
    if (pins.isCounting) t.pieces?.units.forEach((u, i) => wanted.push([tag(`count/${i}`, String(i + 1), 'picked'), project(t.group.localToWorld(u.at.clone().add(u.node.position))), false]));
    else if (t.kind === 'model') pins.shown(t).forEach(p => {
      const s = project(p.where), side = s.x < middleOf(t).x ? 'left' : 'right';
      wanted.push([tag(`pin/${p.label}`, p.label, p === pins.last ? 'picked' : ''), { x: s.x + (side === 'left' ? -34 : 34), y: s.y - 20 }, side, s]);
    });
    t.names.forEach(([text, p, center], i) => wanted.push([tag(`${t.id}/${i}`, text), project(t.group.localToWorld(p.clone())), center === false ? null : false]));
  });
  const placed = [], leads = [];
  // Big words keep their place; labels step aside for them.
  wanted.sort((a, b) => (b[2] === true) - (a[2] === true));
  wanted.forEach(([t, s, middle, dot]) => {
    const x = Math.min(innerWidth - t.w - 4, Math.max(4, middle === 'left' ? s.x - t.w : middle === 'right' ? s.x : middle === null ? s.x + 4 : s.x - t.w / 2)), y = middle || middle === null ? s.y - t.h / 2 : s.y - t.h;
    const free = d => { const top = Math.min(innerHeight - t.h - 4, Math.max(4, y + d)); return placed.every(([a, b, w, h]) => x + t.w + 2 < a || a + w + 2 < x || top + t.h + 2 < b || b + h + 2 < top) ? top : null; };
    let top = free(t.shift);
    if (top === null || (t.shift && Math.random() < 0.03)) {
      t.shift = middle === true ? 0 : [0, -t.h, t.h, -2 * t.h, 2 * t.h, -3 * t.h, 3 * t.h, 4 * t.h].find(d => free(d) !== null) ?? 0;
      top = free(t.shift) ?? Math.max(4, y);
    }
    placed.push([x, top, t.w, t.h]);
    t.el.style.transform = `translate(${x.toFixed(1)}px,${top.toFixed(1)}px)`;
    if (dot) leads.push([dot, { x: Math.min(x + t.w, Math.max(x, dot.x)), y: top + t.h / 2 }]);
  });
  drawLeads(leads);
  tags.forEach((t, key) => { if (!t.seen) { t.el.remove(); tags.delete(key); } });
}

// From a label to its spot on the model: a line, and a dot at the spot.
const SVG = 'http://www.w3.org/2000/svg', sheet = labels.parentNode.insertBefore(document.createElementNS(SVG, 'svg'), labels);
sheet.id = 'leads';
function drawLeads(leads) {
  while (sheet.childNodes.length > leads.length * 2) sheet.lastChild.remove();
  while (sheet.childNodes.length < leads.length * 2) { sheet.append(document.createElementNS(SVG, 'line'), document.createElementNS(SVG, 'circle')); }
  leads.forEach(([a, b], i) => {
    const set = (el, all) => Object.entries(all).forEach(([k, v]) => el.setAttribute(k, v.toFixed(1)));
    set(sheet.childNodes[i * 2], { x1: a.x, y1: a.y, x2: b.x, y2: b.y });
    set(sheet.childNodes[i * 2 + 1], { cx: a.x, cy: a.y, r: 4 });
  });
}
const middleOf = t => project(t.outer.position.clone());

function size() {
  renderer.setSize(innerWidth, innerHeight);
  camera.aspect = innerWidth / Math.max(1, innerHeight);
  camera.updateProjectionMatrix();
}
addEventListener('resize', size);
size();

function frame(now) {
  const dt = Math.min(0.05, (now - last) / 1000);
  last = now;
  step(dt);
  requestAnimationFrame(frame);
}
function step(dt) {
  const go = paused ? 0 : dt * pace;
  time += go;
  if (go || !view.ready) world.tick(go, time);
  aim(dt);
  world.things.forEach(t => t.pieces?.aimCut(cutWay, t.outer.position));
  camera.updateMatrixWorld();
  write();
  renderer.render(scene, camera);
}
requestAnimationFrame(frame);

// Turn it with the mouse, come closer with the wheel, click a part to ask about it.
let down = null;
const hitAt = e => {
  const ray = new THREE.Raycaster();
  ray.setFromCamera(new THREE.Vector2(e.clientX / innerWidth * 2 - 1, 1 - e.clientY / innerHeight * 2), camera);
  world.root.traverse(o => { if (o.isInstancedMesh) o.boundingSphere = null; });
  for (const hit of ray.intersectObjects([world.root], true)) {
    if (hit.object.isSprite) continue;
    for (let o = hit.object; o; o = o.parent) if (o.userData.thing) return { thing: o.userData.thing, hit };
  }
  return null;
};
const over = e => hitAt(e)?.thing;
addEventListener('pointerdown', e => { down = { x: e.clientX, y: e.clientY, az: view.nowAz, el: view.nowEl, moved: false }; });
addEventListener('pointermove', e => {
  if (!down) { document.body.classList.toggle('over', !!over(e)); return; }
  const dx = e.clientX - down.x, dy = e.clientY - down.y;
  if (!down.moved && Math.hypot(dx, dy) < 4) return;
  down.moved = view.mine = true;
  document.body.classList.add('turning');
  view.az = down.az - dx * 0.008;
  view.el = Math.min(1.5, Math.max(-1.2, down.el + dy * 0.008));
});
addEventListener('pointerup', e => {
  document.body.classList.remove('turning');
  if (down && !down.moved) {
    const found = hitAt(e), thing = found?.thing;
    if (thing?.kind === 'model') tell({ picked: thing.id, label: pins.nameOf(thing, found.hit) ?? '', x: Math.round(e.clientX / innerWidth * 1000), y: Math.round(e.clientY / innerHeight * 1000) });
    else if (thing) { picked = thing.id; pickedUntil = performance.now() + 4000; tell({ picked: thing.id, label: thing.p.label ?? thing.p.text ?? thing.said, kind: thing.said }); }
  }
  down = null;
});
addEventListener('dblclick', () => Object.assign(view, { mine: false, zoom: 1, on: null }));
addEventListener('wheel', e => { e.preventDefault(); view.zoom = Math.min(2.5, Math.max(0.35, view.zoom * Math.exp(e.deltaY * 0.002))); }, { passive: false });
addEventListener('contextmenu', e => e.preventDefault());

/// Turns the model a little when this direction is hard to see, but never far from the side they're looking at: that's its best one.
let side = 0.3;
function turnTo(way) {
  const to = Math.atan2(way.x, way.z), off = Math.atan2(Math.sin(to - side), Math.cos(to - side));
  if (!view.mine) view.az = side + Math.sign(off) * Math.min(0.5, Math.max(0, Math.abs(off) - 0.9));
}

function look(where) {
  view.mine = false;
  const angles = { front: [0, 0.05], top: [0.001, 1.45], side: [1.4, 0.15], back: [Math.PI, 0.2], all: [0.3, 0.24] }[where];
  if (angles) { [view.az, view.el] = angles; side = view.az; view.on = null; if (where === 'top' && !['rides', 'reach'].some(k => [...world.things.values()].some(t => t[k]))) view.el = 0.6; if (where === 'all') tilt(); return true; }
  if (!world.find(where)) return false;
  view.on = where;
  return true;
}
/// Taking the real model apart, piece by piece, and looking inside. The cut always faces whoever looks.
const cutWay = V(0, 0, 1);
const toward = az => V(Math.sin(az), 0, Math.cos(az));
function face(az, el) { if (!view.mine) [view.az, view.el] = [az, el]; side = az; }
function takeApart(said, instant) {
  const model = pins.model();
  if (!model?.split) return false;
  const pieces = model.split(), seen = V(Math.sin(APART.az) * Math.cos(APART.el), Math.sin(APART.el), Math.cos(APART.az) * Math.cos(APART.el));
  if (said.verb === 'TOGETHER') { pieces.move(pieces.units, 0, instant); pieces.open(false, false, instant); pins.clear(); face(0.3, 0.24); return true; }
  if (said.verb === 'OPEN' || said.verb === 'GLASS') {
    const isEmpty = !pieces.hidden(renderer).size;
    pieces.move(pieces.units, 0, instant);
    pins.clear();
    // Empty: cut from the side, so that half of its face stays.
    if (isEmpty) face(1.15, 0.16); else face(0.3, 0.24);
    cutWay.copy(toward(isEmpty ? Math.PI / 2 : side));
    pieces.open(true, said.verb === 'GLASS', instant);
    return true;
  }
  if (!pieces.canPart) return false;
  pieces.open(false, false, instant);
  face(APART.az, APART.el);
  if (said.verb === 'APART') { pins.clear(); pieces.apart(instant); return true; }
  const units = pieces.find(said.label);
  if (!units.length) return false;
  pieces.slide(units, instant);
  pins.out(model, said.label, units, seen);
  return true;
}

/// Orbits are seen from above, everything else nearly from the front.
function tilt() { if ([...world.things.values()].some(t => t.rides)) view.el = 0.5; }

window.stage = {
  /// Runs script lines; returns how many couldn't be used.
  run(lines, instant = false) {
    let bad = 0;
    for (const line of lines) {
      const said = parse(line);
      let ok = false;
      try {
        if (said?.verb === 'TITLE') { title = said.text; ok = true; }
        else if (said?.verb === 'LOOK') ok = look(said.id);
        else if (said?.verb === 'POINT') ok = pins.point(said, line);
        else if (['OUT', 'APART', 'TOGETHER', 'OPEN', 'GLASS'].includes(said?.verb)) ok = takeApart(said, instant);
        else if (said) { ok = world.do(said, instant); if (said.verb === 'ADD' && said.kind === 'planet' && !view.mine) tilt(); }
      } catch (error) { console.error(line, error); }
      if (!ok) bad++;
    }
    return bad;
  },
  /// Where real objects come from: off, library or handmade.
  source(name) { setSource(name); },
  /// The real model stands still and whole for a picture; spots seen in that picture can be pointed at from then on. Returns the
  /// names of its parts, if whoever made it gave them any.
  eye() {
    const model = pins.model();
    if (!model) return [];
    if (model.grown < 1) { model.grown = 1; step(0.001); }
    pins.remember();
    return pins.parts(model);
  },
  /// Names for the parts that were found in that picture: [{ label, box: [left, top, right, bottom] }], 0 to 1.
  name(found) { return pins.name(found); },
  /// How the real model comes apart: how many pieces, the names it has for them, and how many of them can't be seen from outside.
  pieces() {
    const model = pins.model(), pieces = model?.split?.();
    if (!pieces) return null;
    return { count: pieces.units.length, names: pieces.isNamed ? pieces.names : [], hidden: Math.max(pieces.hidden(renderer).size, pieces.innerNames.length), inner: pieces.innerNames, isOpen: pieces.isNamed && isOpenAlready(model.p.of) };
  },
  /// Numbers on the pieces, from 1, for whoever finds out what they're called.
  number(on) {
    const model = pins.model();
    if (on && model?.pieces) model.pieces.units.forEach(u => { u.at ??= model.pieces.spot(u, V(Math.sin(APART.az), 0.24, Math.cos(APART.az)).normalize()); });
    pins.isCounting = !!on && !!model?.pieces;
  },
  /// What the numbers stand for: { 1: 'Faceplate' }. Returns the names there are now.
  called(names) { return pins.model()?.pieces?.name(names) ?? []; },
  clear() { world.do({ verb: 'CLEAR' }, true); pins.clear(); Object.assign(view, { on: null, mine: false, zoom: 1, az: 0.3, el: 0.24, ready: false }); side = 0.3; picked = null; },
  pause(on) { paused = !!on; },
  pace(x) { pace = Math.min(3, Math.max(0.1, Number(x) || 1)); },
  dark(on) {
    if (theme.dark === !!on) return;
    theme.dark = !!on;
    document.documentElement.classList.toggle('dark', theme.dark);
    world.things.forEach(t => t.build());
  },
  /// What's on the stage now, as script: what a follow-up question starts from.
  describe() {
    return [...world.things.values()].map(t => `ADD ${t.said} ${t.id} ` + Object.entries(t.p).map(([k, v]) => `${k}=${v}`).join(' ')).concat([...pins.all.values()].map(p => `POINT ${p.label}`)).join('\n');
  },
  count: () => world.things.size,
  /// Seen from this many degrees further around.
  turn(degrees) { view.az += (Number(degrees) || 0) * Math.PI / 180; },
  /// For checks: time passes at once.
  skip(seconds) { for (let i = 0; i < seconds * 30; i++) step(1 / 30); },
};
document.fonts.load('24px Bangers').finally(() => { document.fonts.load('700 13px "Comic Neue"'); tell({ ready: true }); window.stageReady = true; });
