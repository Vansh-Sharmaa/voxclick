// The kit: what a lesson is built from. Each part draws itself around its own center and can move, glow and change while it's shown.
import * as THREE from './three.module.min.js';
import { numbers, color, yes, list } from './script.js';
import * as models from './model.js';
import { Pieces } from './pieces.js';

const V = (x = 0, y = 0, z = 0) => new THREE.Vector3(x, y, z);
const TAU = Math.PI * 2;

export const theme = { dark: false };
export const palette = () => ({
  yellow: 0xFFE14D, red: 0xEF3E36, cyan: 0x2EC4E6, magenta: 0xFF5FA2, green: 0x3DDC84, white: 0xFFFFFF,
  grey: theme.dark ? 0x8C8779 : 0xB9B3A4,  // ink and paper, mixed
  ink: theme.dark ? 0xFFF6E0 : 0x111111, line: theme.dark ? 0x1D1C1A : 0x111111,
});

const steps = new THREE.DataTexture(new Uint8Array([150, 215, 255]), 3, 1, THREE.RedFormat);
steps.minFilter = steps.magFilter = THREE.NearestFilter;
steps.needsUpdate = true;

function toon(name, { ghost = false, glow = 0 } = {}) {
  const c = new THREE.Color(palette()[name] ?? palette().white);
  return new THREE.MeshToonMaterial({ color: c, gradientMap: steps, emissive: c.clone(), emissiveIntensity: glow * 0.5,
    transparent: ghost, opacity: ghost ? 0.28 : 1, depthWrite: !ghost, side: ghost ? THREE.DoubleSide : THREE.FrontSide });
}

// The ink outline: the same shape again, pushed out along its normals and seen from the inside.
const inkMaterials = {};
const maskMaterial = new THREE.MeshBasicMaterial({ colorWrite: false, transparent: true, side: THREE.DoubleSide });
function inkMaterial(width, late = false, name = 'line') {
  const key = `${width}${theme.dark}${late}${name}`;
  if (inkMaterials[key]) return inkMaterials[key];
  const m = new THREE.MeshBasicMaterial({ color: palette()[name], side: THREE.BackSide, transparent: late });
  m.onBeforeCompile = s => {
    s.vertexShader = s.vertexShader.replace('#include <common>', '#include <common>\nattribute vec3 inkNormal;')
      .replace('#include <begin_vertex>', `vec3 transformed = position + inkNormal * ${width.toFixed(4)};`);
  };
  m.customProgramCacheKey = () => `ink${width}`;
  return (inkMaterials[key] = m);
}

function withInkNormals(g) {
  if (g.attributes.inkNormal) return g;
  if (!g.attributes.normal) g.computeVertexNormals();
  const p = g.attributes.position, n = g.attributes.normal, sums = new Map();
  const key = i => `${p.getX(i).toFixed(3)},${p.getY(i).toFixed(3)},${p.getZ(i).toFixed(3)}`;
  for (let i = 0; i < p.count; i++) {
    const s = sums.get(key(i)) ?? V(), one = V(n.getX(i), n.getY(i), n.getZ(i));
    sums.set(key(i), s.add(one));
  }
  const out = new Float32Array(p.count * 3);
  for (let i = 0; i < p.count; i++) { const s = sums.get(key(i)).clone().normalize(); s.toArray(out, i * 3); }
  g.setAttribute('inkNormal', new THREE.BufferAttribute(out, 3));
  return g;
}

function solid(geometry, name, { ghost = false, glow = 0, ink = 0.035 } = {}) {
  const mesh = new THREE.Mesh(geometry, toon(name, { ghost, glow }));
  if (ink) {
    const outline = new THREE.Mesh(withInkNormals(geometry), inkMaterial(ink, ghost));
    outline.userData.ink = true;
    mesh.add(outline);
    if (ghost) {
      // See-through, but the outline only around it: what's inside first, then its shape for the ink to stop at, then its color.
      const mask = new THREE.Mesh(geometry, maskMaterial);
      mask.userData.ink = true;
      mesh.add(mask);
      [mask.renderOrder, outline.renderOrder, mesh.renderOrder] = [1, 2, 3];
    }
  }
  return mesh;
}

const at = (object, x = 0, y = 0, z = 0) => { object.position.set(x, y, z); return object; };
const turned = (object, x = 0, y = 0, z = 0) => { object.rotation.set(x, y, z); return object; };

/// Letters in the scene, like N and S on a magnet: they turn with it.
function letters(text, size = 0.5, name = 'ink') {
  const c = document.createElement('canvas'), x = c.getContext('2d');
  const font = '400 96px Bangers, "Comic Neue", sans-serif';
  x.font = font;
  c.width = Math.ceil(x.measureText(text).width) + 40;
  c.height = 130;
  x.font = font;
  x.textAlign = 'center';
  x.textBaseline = 'middle';
  x.fillStyle = '#' + new THREE.Color(palette()[name]).getHexString();
  x.fillText(text, c.width / 2, 70);
  const map = new THREE.CanvasTexture(c);
  map.colorSpace = THREE.SRGBColorSpace;
  const s = new THREE.Sprite(new THREE.SpriteMaterial({ map, transparent: true, depthTest: false }));
  s.scale.set(size * c.width / c.height, size, 1);
  s.renderOrder = 5;
  s.userData.flat = true;
  return s;
}

/// A path as a thick drawn line. `grow` draws it in.
function rope(curve, name, radius = 0.05, ink = 0.022, closed = false) {
  const points = Math.min(400, Math.max(24, Math.round(curve.getLength() * 14)));
  const mesh = solid(new THREE.TubeGeometry(curve, points, radius, 8, closed), name, { ink });
  mesh.userData.grow = amount => {
    const g = mesh.geometry, count = Math.floor(g.index.count * Math.min(1, amount) / 48) * 48;
    g.setDrawRange(0, amount >= 1 ? Infinity : count);
  };
  return mesh;
}

/// Straight runs with rounded corners, the way wires are drawn.
function bentPath(points, radius = 0.3) {
  const path = new THREE.CurvePath();
  let last = points[0];
  for (let i = 1; i < points.length; i++) {
    const p = points[i], next = points[i + 1];
    if (!next) { if (last.distanceTo(p) > 0.001) path.add(new THREE.LineCurve3(last, p)); break; }
    const r = Math.min(radius, last.distanceTo(p) / 2, p.distanceTo(next) / 2);
    const a = p.clone().add(last.clone().sub(p).setLength(r)), b = p.clone().add(next.clone().sub(p).setLength(r));
    if (last.distanceTo(a) > 0.001) path.add(new THREE.LineCurve3(last, a));
    if (r > 0.001) path.add(new THREE.QuadraticBezierCurve3(a, p, b));
    last = b;
  }
  return path;
}

/// Many small things at once, each with its ink: electrons, air, light.
class Swarm {
  constructor(count, geometry, name, group, glow = 0) {
    this.fill = new THREE.InstancedMesh(geometry, toon(name, { glow }), count);
    this.edge = new THREE.InstancedMesh(withInkNormals(geometry), inkMaterial(0.022), count);
    this.fill.frustumCulled = this.edge.frustumCulled = false;
    this.matrix = new THREE.Matrix4();
    this.count = count;
    group.add(this.fill, this.edge);
  }
  put(i, position, scale = 1, turn = new THREE.Quaternion()) {
    this.matrix.compose(position, turn, V(scale, scale, scale));
    this.fill.setMatrixAt(i, this.matrix);
    this.edge.setMatrixAt(i, this.matrix);
  }
  done() { this.fill.instanceMatrix.needsUpdate = this.edge.instanceMatrix.needsUpdate = true; }
}

const arrowTo = (from, to, name, radius = 0.06) => {
  const g = new THREE.Group(), way = to.clone().sub(from), length = Math.max(way.length(), 0.05), head = Math.min(0.42, length * 0.45);
  g.add(at(solid(new THREE.CylinderGeometry(radius, radius, length - head, 12), name, { ink: 0.025 }), 0, (length - head) / 2));
  g.add(at(solid(new THREE.ConeGeometry(radius * 3, head, 18), name, { ink: 0.025 }), 0, length - head / 2));
  g.position.copy(from);
  g.quaternion.setFromUnitVectors(V(0, 1, 0), way.normalize());
  return g;
};

// Every part gets `t`, the thing it draws for: t.p (what the script said), t.v(name, usual) (a number that eases to new
// values), t.group, and t.world to find other things. It returns { path, anchors, update } as it needs.

export const parts = {
  model(t) {
    const name = t.p.of ?? t.p.name ?? t.p.label ?? t.id.replace(/_/g, ' ');
    const hear = t.hears = what => {
      if (!t.outer.parent || t.hears !== hear) return;
      if (what === 'missing') return t.world.missing?.(t);
      t.grown = 0;
      t.build();
    };
    const made = models.get(name, hear);
    if (made) {
      t.group.add(made.object);
      t.credit = made.credit;
      t.libraryID = made.id;
      t.parts = made.parts;
      t.moves = !!made.mixer;
      // Taken apart or cut open the last time: whole again. Only a model somebody wants to see that way is split at all.
      made.pieces?.reset();
      t.pieces = made.pieces ?? null;
      t.split = () => (t.pieces = made.pieces ??= new Pieces(made.object));
      // Said every time, also when it was here before and nobody had to wait.
      queueMicrotask(() => t.outer.parent && t.world.arrived?.(t));
      // The camera comes as close as its shape allows.
      if (made.points) t.round_ = made.points.map(p => p.clone().multiplyScalar(t.n('size', 1)));
      return { update: dt => { if (t.pieces) t.pieces.tick(dt); else made.mixer?.update(dt); } };
    }
    // On its way: a see-through ball that breathes.
    const ball = solid(new THREE.SphereGeometry(models.TALL / 2.6, 32, 20), 'grey', { ghost: true });
    t.group.add(ball);
    return { update: () => ball.scale.setScalar(1 + 0.05 * Math.sin(t.time * 4)) };
  },
  ball(t) {
    const g = new THREE.SphereGeometry(0.5, 32, 20), wide = Math.min(3, Math.max(0.3, t.n('stretch', 1)));
    if (wide !== 1) g.scale(wide, 1 / Math.sqrt(wide), 1 / Math.sqrt(wide));
    // A black ball is black in the dark too, with a light edge: a black hole can't be white.
    const ball = t.solid(g, 'cyan'), black = t.color('cyan') === 'ink' && theme.dark;
    if (black) {
      [ball.material.color, ball.material.emissive].forEach(c => c.set(palette().line));
      ball.children.filter(c => c.userData.ink && c.material !== maskMaterial).forEach(c => { c.material = inkMaterial(0.02, false, 'ink'); });
    }
    t.group.add(ball);
  },
  box(t) {
    const [w = 1, h = w, d = Math.min(w, h)] = numbers(t.p.size3 ?? t.p.dims ?? [t.p.width ?? 1, t.p.height ?? t.p.width ?? 1, t.p.depth ?? ''].join(','));
    t.group.add(t.solid(new THREE.BoxGeometry(w, h, d), 'cyan'));
    return { anchors: { left: V(-w / 2), right: V(w / 2), top: V(0, h / 2), bottom: V(0, -h / 2) } };
  },
  tube(t) {
    const length = t.n('length', t.n('height', 2)), r = t.n('radius', 0.3), upright = /y|up|vert/i.test(t.p.axis ?? '') || (t.p.height && !t.p.axis);
    const mesh = t.solid(new THREE.CylinderGeometry(r, r, length, 28), 'grey');
    if (/z/i.test(t.p.axis ?? '')) mesh.rotation.x = Math.PI / 2; else if (!upright) mesh.rotation.z = Math.PI / 2;
    t.group.add(mesh);
    const end = upright ? V(0, length / 2) : /z/i.test(t.p.axis ?? '') ? V(0, 0, length / 2) : V(length / 2);
    return { path: new THREE.LineCurve3(end.clone().negate(), end), anchors: { left: V(-length / 2), right: V(length / 2) } };
  },
  cone(t) { t.group.add(t.solid(new THREE.ConeGeometry(0.5, 1, 28), 'yellow')); },
  ring(t) {
    const r = t.n('radius', 0.7), mesh = t.solid(new THREE.TorusGeometry(r, t.n('thickness', 0.12), 14, 48), 'magenta');
    t.group.add(mesh);
    return { path: new THREE.CatmullRomCurve3(Array.from({ length: 48 }, (_, i) => V(Math.cos(i / 48 * TAU) * r, Math.sin(i / 48 * TAU) * r)), true) };
  },
  plate(t) {
    const w = t.n('width', 3), d = t.n('depth', t.n('height', w)), upright = t.said === 'screen' || t.said === 'wall';
    t.group.add(t.solid(upright ? new THREE.BoxGeometry(0.12, d, w) : new THREE.BoxGeometry(w, 0.12, d), 'white'));
  },
  cloud(t) {
    for (const [x, y, z, r] of [[-0.6, 0, 0, 0.42], [0, 0.18, 0.05, 0.58], [0.6, 0, 0, 0.45], [0.15, -0.08, 0.3, 0.42]]) {
      t.group.add(at(t.solid(new THREE.SphereGeometry(r, 24, 16), 'white'), x, y, z));
    }
  },
  eye(t) {
    const ball = t.solid(new THREE.SphereGeometry(0.6, 32, 20), 'white');
    ball.add(turned(at(solid(new THREE.CylinderGeometry(0.28, 0.28, 0.06, 28), 'cyan', { ink: 0.02 }), -0.55), 0, 0, Math.PI / 2));
    ball.add(turned(at(solid(new THREE.CylinderGeometry(0.13, 0.13, 0.08, 20), 'ink', { ink: 0 }), -0.57), 0, 0, Math.PI / 2));
    t.group.add(ball);
  },
  person(t) {
    t.group.add(at(t.solid(new THREE.SphereGeometry(0.38, 28, 18), 'yellow'), 0, 0.62));
    t.group.add(at(t.solid(new THREE.CapsuleGeometry(0.34, 0.45, 8, 24), 'cyan'), 0, -0.2));
  },

  device(t) {
    const small = /phone/.test(t.said), w = small ? 0.7 : 1.5, h = small ? 1.3 : 1;
    if (t.said === 'router' || t.said === 'server') {
      t.group.add(t.solid(new THREE.BoxGeometry(1.3, 0.4, 0.8), 'grey'));
      [-0.45, 0.45].forEach(x => t.group.add(at(solid(new THREE.CylinderGeometry(0.05, 0.05, 0.8, 10), 'ink', { ink: 0.012 }), x, 0.55, -0.25)));
      [-0.3, 0, 0.3].forEach((x, i) => t.group.add(at(solid(new THREE.SphereGeometry(0.06, 12, 8), ['green', 'yellow', 'green'][i], { ink: 0.012 }), x, 0, 0.42)));
      return;
    }
    t.group.add(at(t.solid(new THREE.BoxGeometry(w, h, 0.12), 'grey'), 0, 0.1));
    t.group.add(at(solid(new THREE.BoxGeometry(w - 0.16, h - 0.2, 0.05), 'cyan', { ink: 0.01 }), 0, 0.1, 0.06));
    if (!small) t.group.add(at(solid(new THREE.BoxGeometry(1.6, 0.08, 0.7), 'grey'), 0, -0.46, 0.2));
  },
  house(t) {
    t.group.add(at(t.solid(new THREE.BoxGeometry(1.3, 0.9, 1), 'white'), 0, -0.2));
    t.group.add(turned(at(solid(new THREE.ConeGeometry(1.05, 0.7, 4), 'red'), 0, 0.6), 0, Math.PI / 4));
    t.group.add(at(solid(new THREE.BoxGeometry(0.3, 0.5, 0.05), 'yellow', { ink: 0.015 }), 0, -0.4, 0.51));
  },
  tree(t) {
    t.group.add(at(solid(new THREE.CylinderGeometry(0.12, 0.16, 0.9, 14), 'grey'), 0, -0.6));
    [[0, 0.35, 0, 0.6], [-0.38, 0.05, 0.1, 0.4], [0.38, 0.05, 0.1, 0.4]].forEach(([x, y, z, r]) => t.group.add(at(t.solid(new THREE.SphereGeometry(r, 24, 16), 'green'), x, y, z)));
  },
  airplane(t) {
    // Flies to the left, seen from the side.
    const body = turned(t.solid(new THREE.CapsuleGeometry(0.26, 1.7, 10, 28), 'white'), 0, 0, Math.PI / 2);
    const wing = solid(new THREE.BoxGeometry(0.55, 0.07, 3), 'cyan', { ink: 0.025 });
    t.group.add(body, at(wing, 0, -0.02));
    t.group.add(at(solid(new THREE.BoxGeometry(0.35, 0.06, 1), 'cyan', { ink: 0.02 }), 1, 0.08), at(solid(new THREE.BoxGeometry(0.35, 0.5, 0.07), 'red', { ink: 0.02 }), 1.02, 0.4));
    [-0.75, 0.75].forEach(z => t.group.add(turned(at(solid(new THREE.CylinderGeometry(0.13, 0.13, 0.42, 18), 'grey', { ink: 0.02 }), -0.1, -0.2, z), 0, 0, Math.PI / 2)));
    t.group.add(at(solid(new THREE.BoxGeometry(0.16, 0.12, 0.36), 'cyan', { ink: 0.01 }), -0.9, 0.14));
    return { anchors: { left: V(-1.1), right: V(1.1) } };
  },
  rocket(t) {
    t.group.add(t.solid(new THREE.CylinderGeometry(0.3, 0.3, 1.2, 28), 'white'));
    t.group.add(at(solid(new THREE.ConeGeometry(0.3, 0.55, 28), 'red'), 0, 0.87));
    [0, 1, 2, 3].forEach(i => { const a = i * Math.PI / 2 + 0.6; t.group.add(turned(at(solid(new THREE.BoxGeometry(0.34, 0.4, 0.06), 'red', { ink: 0.02 }), Math.cos(a) * 0.4, -0.5, -Math.sin(a) * 0.4), 0, a)); });
    t.group.add(at(solid(new THREE.SphereGeometry(0.12, 18, 12), 'cyan', { ink: 0.02 }), 0, 0.2, 0.26));
    const flame = solid(new THREE.ConeGeometry(0.22, 0.9, 20), 'yellow', { glow: 0.8, ink: 0.02 });
    t.group.add(turned(at(flame, 0, -1.05), Math.PI));
    return { anchors: { bottom: V(0, -1.4), top: V(0, 1.15) }, update() { const f = Math.max(0, t.v('thrust', 1)); flame.visible = f > 0.05; flame.scale.y = Math.min(2, f) * (1 + Math.sin(t.time * 30) * 0.08); flame.position.y = -0.6 - 0.45 * flame.scale.y; } };
  },
  /// One cylinder, cut open: the piston, its rod, and the crank it turns.
  engine(t) {
    const r = 0.45, rod = 1.5, crank = new THREE.Group();
    t.group.add(at(solid(new THREE.BoxGeometry(1.3, 1.9, 1), 'grey', { ghost: true }), 0, 1.15));
    const fire = solid(new THREE.SphereGeometry(0.32, 20, 14), 'yellow', { glow: 1, ink: 0.02 });
    t.group.add(at(fire, 0, 1.75));
    const piston = t.solid(new THREE.CylinderGeometry(0.55, 0.55, 0.45, 32), 'cyan'), bar = solid(new THREE.CylinderGeometry(0.08, 0.08, rod, 12), 'white', { ink: 0.02 });
    crank.add(turned(solid(new THREE.CylinderGeometry(0.7, 0.7, 0.2, 36), 'red'), Math.PI / 2), turned(at(solid(new THREE.CylinderGeometry(0.1, 0.1, 0.3, 14), 'ink', { ink: 0 }), 0, r, 0.1), Math.PI / 2));
    crank.position.y = -1.1;
    t.group.add(piston, bar, crank);
    t.names.push(['Piston', V(0.6, 0.9), false], ['Crankshaft', V(0.75, -1.1), false]);
    return { anchors: { top: V(0, 2.1), left: V(-0.65, 1.7), right: V(0.65, 1.7), shaft: V(0, -1.1, 0.2) }, update(dt) {
      t.angle += dt * Math.min(3, t.v('speed', 1)) * 3;
      const x = -Math.sin(t.angle) * r, y = -1.1 + Math.cos(t.angle) * r, top = y + Math.sqrt(rod * rod - x * x);
      crank.rotation.z = t.angle;
      piston.position.y = top;
      bar.position.set(x / 2, (y + top) / 2, 0.12);
      bar.rotation.z = Math.atan2(x, top - y);
      // It fires every other time around, just past the top.
      const turn = ((t.angle / TAU) % 2 + 2) % 2;
      const flash = Math.max(0, 1 - turn * 3.2) * (yes(t.p.fire ?? 'yes') ? 1 : 0);
      fire.visible = flash > 0.03;
      fire.scale.setScalar(0.4 + flash * 1.1);
    } };
  },

  text(t) { return { words: t.p.text ?? t.p.label ?? '' }; },

  arrow(t) {
    const [from, to] = t.ends(V(0, 0, 0), V(1.5, 0, 0));
    t.group.add(arrowTo(from, to, t.color('red'), t.n('thickness', 0.06)));
    return { path: new THREE.LineCurve3(from, to), absolute: true };
  },
  line(t) {
    // "0,0;1,2;3,1", or the same with spaces, or with a third number for depth.
    const groups = String(t.p.points ?? '').split(/[;\s]+/).map(numbers).filter(g => g.length > 1), flat = numbers(t.p.points);
    const points = groups.length > 1 ? groups.map(g => V(g[0], g[1], g[2] ?? 0)) : [];
    if (!points.length) for (let i = 0; i + 1 < flat.length; i += 2) points.push(V(flat[i], flat[i + 1]));
    const curve = points.length > 2 ? new THREE.CatmullRomCurve3(points) : new THREE.LineCurve3(...(points.length === 2 ? points : t.ends(V(-1), V(1))));
    t.rope(rope(curve, t.color('ink'), t.n('thickness', 0.035), 0.012));
    return { path: curve, absolute: true };
  },

  battery(t) {
    const body = new THREE.Group();
    body.add(turned(at(t.solid(new THREE.CylinderGeometry(0.42, 0.42, 1.1, 32), 'ink'), -0.25), 0, 0, Math.PI / 2));
    body.add(turned(at(solid(new THREE.CylinderGeometry(0.42, 0.42, 0.5, 32), 'yellow'), 0.55), 0, 0, Math.PI / 2));
    body.add(turned(at(solid(new THREE.CylinderGeometry(0.15, 0.15, 0.18, 20), 'grey'), 0.89), 0, 0, Math.PI / 2));
    body.add(at(letters('+', 0.55, 'line'), 0.55, 0, 0.45), at(letters('–', 0.55, theme.dark ? 'line' : 'white'), -0.45, 0, 0.45));
    t.group.add(body);
    return { anchors: { plus: V(0.98), minus: V(-0.8) }, out: { plus: V(1), minus: V(-1) } };
  },
  bulb(t) {
    const glass = solid(new THREE.SphereGeometry(0.52, 32, 22), t.color('yellow'), { ink: 0.03 });
    glass.position.y = 0.35;
    const rays = new THREE.Group();
    for (let i = 0; i < 8; i++) {
      const a = i / 8 * TAU, ray = solid(new THREE.CapsuleGeometry(0.035, 0.2, 4, 8), 'yellow', { ink: 0.018 });
      at(ray, Math.cos(a) * 0.82, Math.sin(a) * 0.82).rotation.z = a - Math.PI / 2;
      rays.add(ray);
    }
    rays.position.y = 0.35;
    t.group.add(glass, rays);
    t.group.add(at(solid(new THREE.CylinderGeometry(0.24, 0.2, 0.36, 24), 'grey', { ink: 0.03 }), 0, -0.3));
    return {
      anchors: { left: V(-0.22, -0.32), right: V(0.22, -0.32) }, out: { left: V(-1), right: V(1) },
      update() {
        const glow = Math.max(0, t.v('glow', 1));
        glass.material.emissiveIntensity = Math.min(glow, 2) * 0.35;
        glass.material.color.set(palette()[t.color('yellow')]).lerp(new THREE.Color(palette().grey), Math.max(0, 1 - glow) * 0.8);
        rays.visible = glow > 0.05;
        rays.children.forEach(r => r.scale.setScalar(Math.min(1.8, 0.4 + glow * 0.6)));
        rays.rotation.z = t.time * 0.3;
      },
    };
  },
  resistor(t) {
    t.group.add(turned(t.solid(new THREE.CapsuleGeometry(0.26, 0.8, 8, 24), 'yellow'), 0, 0, Math.PI / 2));
    [['red', -0.3], ['magenta', 0], ['cyan', 0.3]].forEach(([c, x]) =>
      t.group.add(turned(at(solid(new THREE.CylinderGeometry(0.275, 0.275, 0.11, 24), c, { ink: 0.012 }), x), 0, 0, Math.PI / 2)));
    return { anchors: { left: V(-0.66), right: V(0.66) }, out: { left: V(-1), right: V(1) }, path: new THREE.LineCurve3(V(-0.66), V(0.66)) };
  },
  switch(t) {
    t.group.add(at(solid(new THREE.BoxGeometry(1.5, 0.14, 0.6), 'white'), 0, -0.16));
    t.group.add(at(solid(new THREE.SphereGeometry(0.13, 20, 14), 'grey'), -0.55), at(solid(new THREE.SphereGeometry(0.13, 20, 14), 'grey'), 0.55));
    const arm = new THREE.Group();
    arm.position.x = -0.55;
    arm.add(at(t.solid(new THREE.BoxGeometry(1.15, 0.09, 0.16), 'red'), 0.55, 0.06));
    t.group.add(arm);
    return { anchors: { left: V(-0.68), right: V(0.68) }, out: { left: V(-1), right: V(1) }, path: new THREE.LineCurve3(V(-0.68), V(0.68)),
      update() { arm.rotation.z = t.v('open', 0, yes) * 0.7; } };
  },

  wire(t) {
    const run = t.run();
    t.rope(rope(run, t.color('ink'), t.n('thickness', 0.055), 0.018));
    return { path: run, absolute: true };
  },
  coil(t) {
    const turns = t.n('turns', 7), length = t.n('length', 2), r = t.n('radius', 0.5), points = [];
    for (let i = 0; i <= turns * 24; i++) {
      const a = i / 24 * TAU;
      points.push(V(-length / 2 + length * i / (turns * 24), Math.cos(a) * r, Math.sin(a) * r));
    }
    const curve = new THREE.CatmullRomCurve3(points);
    curve.arcLengthDivisions = 800;
    t.rope(rope(curve, t.color('yellow'), 0.06, 0.02));
    return { path: curve, anchors: { left: points[0], right: points.at(-1) }, out: { left: V(-1), right: V(1) } };
  },
  loop(t) {
    const w = t.n('width', 1.7), d = t.n('depth', 2), y = 0;
    const curve = bentPath([V(0.15, y, d / 2 + 0.5), V(0.15, y, d / 2), V(w / 2, y, d / 2), V(w / 2, y, -d / 2), V(-w / 2, y, -d / 2), V(-w / 2, y, d / 2), V(-0.15, y, d / 2), V(-0.15, y, d / 2 + 0.5)], 0.14);
    const body = new THREE.Group();
    const wire = rope(curve, t.color('yellow'), 0.085, 0.025);
    body.add(wire);
    t.grow = wire.userData.grow;
    [-1, 1].forEach(s => body.add(turned(at(solid(new THREE.CylinderGeometry(0.2, 0.2, 0.3, 20, 1, false, s > 0 ? 0.25 : Math.PI + 0.25, Math.PI - 0.5), 'grey', { ink: 0.02 }), 0, 0, d / 2 + 0.55), Math.PI / 2, 0, 0)));
    t.group.add(body);
    t.spinAxis = 'z';
    return { path: curve, anchors: { left: V(-0.2, 0, d / 2 + 0.55), right: V(0.2, 0, d / 2 + 0.55) } };
  },
  magnet(t) {
    const pole = (t.p.pole ?? '').toUpperCase()[0];
    if (pole === 'N' || pole === 'S') {
      const h = t.n('height', 1.8);
      t.group.add(t.solid(new THREE.BoxGeometry(0.8, h, t.n('depth', 1.8)), pole === 'N' ? 'red' : 'cyan'));
      t.group.add(at(letters(pole, 0.8, 'line'), 0, 0, 0));
      return { anchors: { left: V(-0.4), right: V(0.4) } };
    }
    t.group.add(at(solid(new THREE.BoxGeometry(1, 0.6, 0.6), 'red'), -0.5), at(solid(new THREE.BoxGeometry(1, 0.6, 0.6), 'cyan'), 0.5));
    t.group.add(at(letters('N', 0.55, 'line'), -0.5, 0, 0.32), at(letters('S', 0.55, 'line'), 0.5, 0, 0.32));
    return { anchors: { left: V(-1), right: V(1) } };
  },
  field(t) {
    const ropes = [], name = t.color('magenta'), count = Math.min(8, t.n('count', 5));
    const arrows = new Swarm(count * 3, new THREE.ConeGeometry(0.09, 0.24, 12), name, t.group), curves = [];
    if (t.p.from && t.p.to) {
      const [from, to] = t.ends(V(-1), V(1)), way = to.clone().sub(from), side = V(0, 1, 0);
      for (let i = 0; i < count; i++) {
        const shift = side.clone().multiplyScalar((i - (count - 1) / 2) * 1.5 / count);
        curves.push(new THREE.LineCurve3(from.clone().add(shift), from.clone().add(shift).add(way)));
      }
    } else {
      // Out of the N end (left), around, and back into the S end.
      const reach = t.n('radius', 1.1);
      for (let i = 0; i < count; i++) {
        const a = i / count * TAU + Math.PI / 2, up = V(0, Math.cos(a), Math.sin(a)), wide = reach * (1 + (i % 2) * 0.35);
        curves.push(new THREE.CatmullRomCurve3([V(-1, 0, 0), V(-1.35, 0, 0).addScaledVector(up, wide * 0.55), V(0, 0, 0).addScaledVector(up, wide), V(1.35, 0, 0).addScaledVector(up, wide * 0.55), V(1, 0, 0)]));
      }
    }
    curves.forEach(c => { const r = rope(c, name, 0.02, 0.008); ropes.push(r); t.group.add(r); });
    t.grow = amount => ropes.forEach(r => r.userData.grow(amount));
    if (!(t.p.from && t.p.to)) t.place = t.world.goal(t.world.find(t.p.around ?? t.p.of)) ?? t.place;
    return { absolute: !!(t.p.from && t.p.to), update(dt) {
      t.phase += dt * t.v('speed', 1) * 0.12;
      const strength = Math.max(0, t.v('strength', 1));
      curves.forEach((c, i) => [0, 1, 2].forEach(k => {
        const u = ((t.phase + k / 3) % 1 + 1) % 1;
        arrows.put(i * 3 + k, c.getPointAt(u), t.grown * Math.min(1.35, 0.6 + strength * 0.4), new THREE.Quaternion().setFromUnitVectors(V(0, 1, 0), c.getTangentAt(u)));
      }));
      arrows.done();
      ropes.forEach(r => { r.visible = strength > 0.05; });
    } };
  },

  flow(t) {
    const owners = list(t.p.along ?? t.p.path).flatMap(id => t.world.findAll(id)).filter(o => o?.path);
    let curves = owners.map(o => ({ curve: o.path, parent: o.group, owner: o }));
    if (!curves.length) { const [from, to] = t.ends(V(-1.5), V(1.5)); curves = [{ curve: new THREE.LineCurve3(from, to), parent: t.group }]; }
    const arrows = /arrow/i.test(t.p.shape ?? t.p.style ?? ''), name = t.color('yellow'), size = Math.min(2.5, t.n('size', 1));
    const total = curves.reduce((sum, c) => sum + c.curve.getLength(), 0), wanted = Math.min(120, t.n('count', Math.max(4, Math.round(total * 1.6))));
    const swarms = curves.map(({ curve, parent }) => {
      const holder = new THREE.Group();
      parent.add(holder);
      t.extras.push(holder);
      const length = curve.getLength(), count = Math.max(1, Math.round(wanted * length / total));
      return { curve, length, count, swarm: new Swarm(count, arrows ? new THREE.ConeGeometry(0.11 * size, 0.28 * size, 12) : new THREE.SphereGeometry(0.1 * size, 14, 10), name, holder, 0.5) };
    });
    return { absolute: true, path: curves[0].curve, pathParent: curves[0].parent, update(dt) {
      t.phase += dt * t.v('speed', 1) * 1.1 * (yes(t.p.reverse) ? -1 : 1);
      swarms.forEach(({ curve, length, count, swarm }) => {
        for (let i = 0; i < count; i++) {
          const u = (((t.phase / length + i / count) % 1) + 1) % 1, edge = Math.min(1, u * length / 0.12, (1 - u) * length / 0.12);
          const p = curve.getPointAt(u);
          swarm.put(i, p, t.grown * (curves.length > 1 || curve.closed ? 1 : Math.max(0.05, edge)),
            arrows ? new THREE.Quaternion().setFromUnitVectors(V(0, 1, 0), curve.getTangentAt(u).multiplyScalar(t.v('speed', 1) < 0 ? -1 : 1)) : undefined);
        }
        swarm.done();
      });
    } };
  },

  gear(t) {
    const teeth = Math.round(Math.min(60, Math.max(6, t.n('teeth', 16)))), pitch = teeth * 0.062, shape = new THREE.Shape(), tooth = TAU / teeth;
    t.teeth = teeth;
    t.pitch = pitch;
    for (let i = 0; i < teeth; i++) {
      const a = i * tooth, point = (r, part) => [Math.cos(a + tooth * part) * r, Math.sin(a + tooth * part) * r];
      if (i === 0) shape.moveTo(...point(pitch - 0.1, -0.3));
      else shape.lineTo(...point(pitch - 0.1, -0.3));
      shape.lineTo(...point(pitch + 0.09, -0.14));
      shape.lineTo(...point(pitch + 0.09, 0.14));
      shape.lineTo(...point(pitch - 0.1, 0.3));
    }
    shape.closePath();
    const hole = new THREE.Path();
    hole.absarc(0, 0, Math.min(0.2, pitch * 0.25), 0, TAU, true);
    shape.holes.push(hole);
    const g = new THREE.ExtrudeGeometry(shape, { depth: 0.3, bevelEnabled: false, curveSegments: 20 });
    g.translate(0, 0, -0.15);
    const wheel = t.solid(g, 'yellow');
    // A dot near the rim, so it's plain to see how fast it turns.
    wheel.add(turned(at(solid(new THREE.CylinderGeometry(0.08, 0.08, 0.06, 16), 'ink', { ink: 0 }), pitch * 0.68, 0, 0.16), Math.PI / 2));
    t.group.add(wheel);
    const driver = t.world.find(t.p.mesh ?? t.p.with ?? t.p.meshes);
    let offset = 0;
    if (driver?.teeth) {
      const side = { left: Math.PI, top: Math.PI / 2, up: Math.PI / 2, above: Math.PI / 2, bottom: -Math.PI / 2, down: -Math.PI / 2, below: -Math.PI / 2 }[(t.p.side ?? '').toLowerCase()] ?? 0;
      const base = t.world.goal(driver);
      t.place = base.clone().add(V(Math.cos(side), Math.sin(side)).multiplyScalar(driver.pitch + pitch));
      t.driver = driver;
      t.meshed = true;
      // Teeth of one in the gaps of the other.
      offset = side + Math.PI + tooth / 2 + side * driver.teeth / teeth;
    }
    return { update(dt) {
      if (t.driver) t.angle = -t.driver.angle * t.driver.teeth / teeth + offset;
      else t.angle += dt * Math.max(-3, Math.min(3, t.v('speed', 1))) * 0.9;
      wheel.rotation.z = t.angle;
    } };
  },

  planet(t) {
    const size = t.n('size', 1), body = t.solid(new THREE.SphereGeometry(0.42, 32, 20), t.said === 'sun' || t.said === 'star' ? 'yellow' : 'cyan');
    body.rotation.z = 0.3;
    t.group.add(body);
    if (yes(t.p.ring) || yes(t.p.rings)) {
      const ring = solid(new THREE.TorusGeometry(0.72, 0.07, 8, 48), 'yellow', { ink: 0.02 });
      ring.scale.z = 0.3;
      t.group.add(turned(ring, 1.25));
    }
    const around = t.world.find(t.p.orbit ?? t.p.around ?? t.p.orbits);
    if (!around || around === t) return {};
    const r = t.n('radius', t.n('distance', 2)), squash = Math.min(0.9, Math.max(0, t.n('ellipse', t.n('eccentricity', 0))));
    const b = r * Math.sqrt(1 - squash * squash), spot = a => V(Math.cos(a) * r - r * squash, 0, Math.sin(a) * b);
    t.reach = r * (1 + squash) + size * 0.5;
    t.round_ = Array.from({ length: 12 }, (_, i) => spot(i / 12 * TAU));
    const track = new THREE.CatmullRomCurve3(Array.from({ length: 64 }, (_, i) => spot(-i / 64 * TAU)), true);
    const trail = rope(track, 'grey', 0.018, 0.006, true);
    const holder = new THREE.Group();
    holder.add(trail);
    t.world.root.add(holder);
    t.extras.push(holder);
    let angle = numbers(t.p.start)[0] ?? t.world.things.size * 1.7;
    t.rides = true;
    return { update(dt) {
      // Kepler: quicker when it's closer.
      const away = Math.hypot(Math.cos(angle) * r - r * squash, Math.sin(angle) * b);
      angle -= dt * t.v('speed', 1) * 0.9 * (squash ? Math.min(5, (r / away) ** 2) : 1);
      const center = around.outer.position;
      holder.position.copy(center);
      t.outer.position.copy(center).add(spot(angle));
      t.velocity = spot(angle - 0.01).sub(spot(angle)).normalize();
    } };
  },

  wave(t) {
    const [from, to] = t.ends(V(-2.5), V(2.5)), way = to.clone().sub(from), length = way.length(), along = way.clone().normalize();
    const up = V(0, 1, 0).addScaledVector(along, -along.y).normalize(), side = along.clone().cross(up);
    const near = [...t.world.things.values()].some(o => o.said === 'speaker' || o.said === 'ear');
    const isSound = near || /sound|long|press|air/i.test(`${t.p.kind ?? ''} ${t.p.type ?? ''} ${t.said}`), rows = isSound ? 5 : 1, columns = isSound ? Math.round(length * 9) : Math.round(length * 14);
    const swarm = new Swarm(rows * columns, new THREE.SphereGeometry(isSound ? 0.055 : 0.07, 12, 8), t.color(isSound ? 'cyan' : 'magenta'), t.group);
    t.extent = [from.clone().addScaledVector(up, 0.7), to.clone().addScaledVector(up, -0.7)];
    return { absolute: true, path: new THREE.LineCurve3(from, to), update(dt) {
      t.phase += dt * t.v('speed', 1) * 3;
      const long = Math.max(0.2, t.v('length', 1.4)), high = t.v('height', 0.5), k = TAU / long;
      for (let c = 0; c < columns; c++) {
        const x = c / (columns - 1) * length;
        for (let r = 0; r < rows; r++) {
          const p = from.clone();
          if (isSound) {
            const jig = Math.sin(c * 12.9 + r * 78.2) * 0.06;
            p.addScaledVector(along, Math.min(length, Math.max(0, x + jig + Math.sin(k * x - t.phase) * Math.min(high, 1.2) * long * 0.22)))
              .addScaledVector(up, (r - 2) * 0.24 + jig).addScaledVector(side, Math.cos(c * 5.1 + r * 3.3) * 0.22);
          } else p.addScaledVector(along, x).addScaledVector(up, Math.sin(k * x - t.phase) * high);
          swarm.put(c * rows + r, p, t.grown);
        }
      }
      swarm.done();
    } };
  },
  speaker(t) {
    t.group.add(solid(new THREE.BoxGeometry(0.7, 1.7, 1.2), t.color('ink') === 'ink' ? 'grey' : t.color('grey')));
    const cones = [[0.35, -0.3, 0.42], [0.35, 0.5, 0.2]].map(([x, y, r]) => {
      const c = solid(new THREE.CylinderGeometry(r, r * 0.45, 0.2, 28), 'red', { ink: 0.025 });
      t.group.add(turned(at(c, x, y), 0, 0, -Math.PI / 2));
      return c;
    });
    return { anchors: { right: V(0.6, -0.3), left: V(-0.4) }, update() { cones.forEach(c => { c.position.x = 0.38 + Math.sin(t.time * 22) * 0.05 * t.v('loud', 1); }); } };
  },

  atom(t) {
    const protons = Math.min(20, t.n('protons', 2)), neutrons = Math.min(24, t.n('neutrons', protons)), electrons = Math.min(20, t.n('electrons', protons));
    const count = protons + neutrons, r = 0.16;
    for (let i = 0; i < count; i++) {
      const y = 1 - (i + 0.5) / count * 2, a = i * 2.4, s = Math.sqrt(1 - y * y), far = count > 1 ? r * Math.cbrt(count) * 0.95 : 0;
      t.group.add(at(solid(new THREE.SphereGeometry(r, 18, 12), (i * protons / count) % 1 < protons / count ? 'red' : 'grey', { ink: 0.018 }), Math.cos(a) * s * far, y * far, Math.sin(a) * s * far));
    }
    const shells = [];
    for (let left = electrons, n = 0; left > 0; n++) { const here = Math.min(left, n ? 8 : 2); shells.push({ here, r: 1 + n * 0.55, tilt: n * 0.9 + 0.5 }); left -= here; }
    const dots = shells.map(shell => {
      const plane = turned(new THREE.Group(), Math.PI / 2 - shell.tilt * 0.6, shell.tilt * 0.7);
      plane.add(solid(new THREE.TorusGeometry(shell.r, 0.012, 6, 64), 'grey', { ink: 0.006 }));
      t.group.add(plane);
      return Array.from({ length: shell.here }, () => { const e = solid(new THREE.SphereGeometry(0.1, 16, 12), 'cyan', { ink: 0.018 }); plane.add(e); return e; });
    });
    return { update(dt) {
      t.phase += dt * t.v('speed', 1) * 1.6;
      dots.forEach((shell, n) => shell.forEach((e, i) => { const a = t.phase / (1 + n * 0.5) + i / shell.length * TAU; e.position.set(Math.cos(a) * shells[n].r, Math.sin(a) * shells[n].r, 0); }));
    } };
  },
  molecule(t) {
    const name = (t.said === 'water' ? 'h2o' : t.p.formula ?? t.p.name ?? t.id).toLowerCase().replace(/[^a-z0-9]/g, '');
    const kinds = { h: ['white', 0.24], o: ['red', 0.4], c: ['ink', 0.4], n: ['cyan', 0.4], na: ['yellow', 0.45], cl: ['green', 0.5] };
    const known = {
      h2o: [['o', 0, 0, 0], ['h', -0.55, -0.42, 0], ['h', 0.55, -0.42, 0]], water: 'h2o', co2: [['c', 0, 0, 0], ['o', -0.85, 0, 0], ['o', 0.85, 0, 0]], carbondioxide: 'co2',
      o2: [['o', -0.36, 0, 0], ['o', 0.36, 0, 0]], oxygen: 'o2', n2: [['n', -0.36, 0, 0], ['n', 0.36, 0, 0]], h2: [['h', -0.24, 0, 0], ['h', 0.24, 0, 0]], hydrogen: 'h2',
      ch4: [['c', 0, 0, 0], ['h', 0, 0.6, 0], ['h', 0.56, -0.2, 0], ['h', -0.28, -0.2, 0.49], ['h', -0.28, -0.2, -0.49]], methane: 'ch4', nacl: [['na', -0.45, 0, 0], ['cl', 0.45, 0, 0]], salt: 'nacl',
      nh3: [['n', 0, 0.1, 0], ['h', 0.52, -0.2, 0], ['h', -0.26, -0.2, 0.45], ['h', -0.26, -0.2, -0.45]],
    };
    let atoms = known[name] ?? known.h2o;
    if (typeof atoms === 'string') atoms = known[atoms];
    const middle = V(atoms[0][1], atoms[0][2], atoms[0][3]);
    atoms.forEach(([kind, x, y, z], i) => {
      t.group.add(at(solid(new THREE.SphereGeometry(kinds[kind][1], 26, 18), kinds[kind][0], { ink: 0.028 }), x, y, z));
      if (i) t.group.add(rope(new THREE.LineCurve3(middle, V(x, y, z)), 'grey', 0.09, 0.02));
    });
  },
  helix(t) {
    const turns = t.n('turns', 2), height = t.n('height', 3.6), r = 0.75, count = Math.round(turns * 10), strands = [[], []];
    const colors = [['red', 'cyan'], ['cyan', 'red'], ['yellow', 'green'], ['green', 'yellow']];
    for (let i = 0; i <= turns * 20; i++) {
      const a = i / 20 * TAU, y = -height / 2 + height * i / (turns * 20);
      strands[0].push(V(Math.cos(a) * r, y, Math.sin(a) * r));
      strands[1].push(V(-Math.cos(a) * r, y, -Math.sin(a) * r));
    }
    const curves = strands.map(s => new THREE.CatmullRomCurve3(s)), ropes = curves.map((c, i) => rope(c, i ? 'ink' : t.color('magenta'), 0.1, 0.03));
    ropes.forEach(x => t.group.add(x));
    const rungs = [];
    for (let i = 0; i < count; i++) {
      const u = (i + 0.5) / count, a = curves[0].getPoint(u), b = curves[1].getPoint(u), mid = a.clone().lerp(b, 0.5), pair = colors[(i * 7 + (i >> 1)) % 4];
      const rung = new THREE.Group();
      rung.add(rope(new THREE.LineCurve3(a, mid), pair[0], 0.07, 0.02), rope(new THREE.LineCurve3(mid, b), pair[1], 0.07, 0.02));
      rungs.push([u, rung, a, b]);
      t.group.add(rung);
    }
    t.grow = amount => { ropes.forEach(x => x.userData.grow(amount)); rungs.forEach(([u, rung]) => { rung.visible = u < amount; }); };
    t.spinAxis = 'y';
    t.usualSpin = 0.08;
    return { path: curves[0] };
  },
  layers(t) {
    const items = list(t.p.items ?? 'N,P,N').slice(0, 8), names = list(t.p.colors ?? ''), across = !/y|vert|up/i.test(t.p.direction ?? t.p.axis ?? '');
    const usual = ['cyan', 'red', 'cyan', 'yellow', 'green', 'magenta'], anchors = {};
    const size = across ? t.n('width', Math.max(3, items.length * 1.1)) / items.length : t.n('height', Math.max(1.6, items.length * 0.55)) / items.length;
    items.forEach((item, i) => {
      const spot = (i - (items.length - 1) / 2) * size, short = item.length <= 3;
      const c = color(names[i], short && /^p/i.test(item) ? 'red' : short && /^n/i.test(item) ? 'cyan' : usual[i % 6]);
      const w = across ? size : t.n('width', 3), h = across ? t.n('height', 1.3) : size, d = t.n('depth', 1.3);
      const block = solid(new THREE.BoxGeometry(w, h, d), c, { ghost: yes(t.p.ghost) });
      t.group.add(across ? at(block, spot) : at(block, 0, spot));
      if (short && !/^\d+$/.test(item)) block.add(at(letters(item.toUpperCase(), 0.6, 'line'), 0, 0, d / 2 + 0.02));
      else if (!short) t.names.push([item, across ? V(spot, h / 2) : V(w / 2, spot), across]);
      anchors[i + 1] = across ? V(spot, h / 2) : V(-w / 2, spot);
      anchors[item.toLowerCase().replace(/\s+/g, '_')] ??= anchors[i + 1];
    });
    const end = size * items.length / 2, z = yes(t.p.ghost) ? 0 : t.n('depth', 1.3) / 2 + 0.1;
    Object.assign(anchors, across ? { left: V(-end), right: V(end), top: V(0, 0.65), bottom: V(0, -0.65) } : { top: V(0, end), bottom: V(0, -end) });
    return { anchors, out: { left: V(-1), right: V(1), top: V(0, 1), bottom: V(0, -1) },
      path: across ? new THREE.LineCurve3(V(-end, -0.35, z), V(end, -0.35, z)) : new THREE.LineCurve3(V(0, end, z), V(0, -end, z)) };
  },
  bars(t) {
    const values = numbers(t.p.values ?? '5,2,8,1,6').slice(0, 14), top = Math.max(...values.map(Math.abs), 0.001), gap = Math.min(0.8, 6 / values.length);
    t.bars = values.map((value, i) => {
      const h = Math.max(0.08, Math.abs(value) / top * 2.4), g = new THREE.Group(), bar = solid(new THREE.BoxGeometry(gap * 0.74, h, gap * 0.74), t.color('cyan'), { ink: 0.03 });
      g.add(at(bar, 0, h / 2), at(letters(String(value), 0.42, 'ink'), 0, h + 0.28));
      t.group.add(g);
      return { g, bar, value, x: (i - (values.length - 1) / 2) * gap, jump: 0 };
    });
    t.bars.forEach(b => { b.g.position.x = b.x; });
    /// The same numbers in another order: the columns walk there.
    t.arrange = to => {
      const left = [...t.bars], order = to.map(v => left.splice(left.findIndex(b => b.value === v), 1)[0]);
      order.forEach((b, i) => { b.jump = Math.sign(t.bars.indexOf(b) - i); });
      t.bars = order;
    };
    t.values_ = () => t.bars.map(b => b.value);
    t.swap = (a, b) => {
      if (!t.bars[a - 1] || !t.bars[b - 1] || a === b) return;
      [t.bars[a - 1], t.bars[b - 1]] = [t.bars[b - 1], t.bars[a - 1]];
      [t.bars[a - 1].jump, t.bars[b - 1].jump] = [1, -1];
    };
    return { center: V(0, 1.2), update(dt) {
      const lit = numbers(t.p.highlight), sorted = /^(all|yes|sorted)$/i.test(t.p.done ?? '') ? t.bars.map((_, i) => i + 1) : numbers(t.p.done);
      t.bars.forEach((b, i) => {
        const goal = (i - (t.bars.length - 1) / 2) * gap, off = goal - b.g.position.x;
        b.g.position.x += off * Math.min(1, dt * 5);
        b.g.position.z = b.jump * Math.min(1, Math.abs(off) * 1.6) * 0.9;
        if (Math.abs(off) < 0.01) b.jump = 0;
        b.bar.material.color.set(palette()[lit.includes(i + 1) ? 'yellow' : sorted.includes(i + 1) ? 'green' : t.color('cyan')]);
        b.bar.material.emissive.copy(b.bar.material.color);
      });
    } };
  },
  graph(t) {
    const w = t.n('width', 3.6), h = t.n('height', 2.2), given = numbers(t.p.points ?? t.p.values), shape = (t.p.shape ?? t.p.kind ?? t.p.function ?? t.p.y ?? 'line').toLowerCase();
    const f = /sin|wave|osc/.test(shape) ? x => 0.5 + 0.42 * Math.sin(x * TAU * 2) : /exp|grow/.test(shape) ? x => (Math.exp(3.5 * x) - 1) / (Math.exp(3.5) - 1) * 0.95
      : /decay|fall|inverse/.test(shape) ? x => 0.95 * Math.exp(-3.2 * x) : /bell|normal|gauss/.test(shape) ? x => 0.92 * Math.exp(-(((x - 0.5) / 0.16) ** 2) / 2)
        : /log|satur/.test(shape) ? x => 0.92 * Math.log(1 + 12 * x) / Math.log(13) : /parab|square|quad/.test(shape) ? x => 0.05 + 0.9 * x * x : x => 0.05 + 0.85 * x;
    const low = Math.min(0, ...given), high = Math.max(...given, low + 0.001);
    const points = given.length > 1 ? given.map((y, i) => V(-w / 2 + w * i / (given.length - 1), -h / 2 + h * 0.92 * (y - low) / (high - low)))
      : Array.from({ length: 49 }, (_, i) => V(-w / 2 + w * i / 48, -h / 2 + h * f(i / 48)));
    const curve = given.length > 1 ? new THREE.CatmullRomCurve3(points, false, 'catmullrom', 0.2) : new THREE.CatmullRomCurve3(points);
    t.group.add(arrowTo(V(-w / 2, -h / 2), V(w / 2 + 0.4, -h / 2), 'ink', 0.03), arrowTo(V(-w / 2, -h / 2), V(-w / 2, h / 2 + 0.4), 'ink', 0.03));
    t.rope(rope(curve, t.color('red'), 0.055, 0.02));
    if (t.p.xlabel ?? t.p.x) t.names.push([t.p.xlabel ?? t.p.x, V(w / 2 + 0.2, -h / 2 - 0.12), false]);
    if (t.p.ylabel ?? t.p.y_label) t.names.push([t.p.ylabel ?? t.p.y_label, V(-w / 2, h / 2 + 0.5), true]);
    const dot = solid(new THREE.SphereGeometry(0.13, 20, 14), 'yellow', { ink: 0.025 });
    t.group.add(dot);
    return { path: curve, update(dt) { t.phase = (t.phase + dt * 0.22 * t.v('speed', 1)) % 1; dot.position.copy(curve.getPointAt(Math.abs(t.phase))); } };
  },

  lens(t) {
    const hollow = /concave|div/i.test(`${t.p.kind ?? ''} ${t.p.shape ?? ''} ${t.p.type ?? ''}`), h = t.n('height', 2.6) / 2, thick = t.n('thickness', 0.36), side = [];
    for (let i = 0; i <= 16; i++) { const y = -h + 2 * h * i / 16, s = 1 - (y / h) ** 2; side.push([hollow ? thick * (1.1 - 0.8 * s) : 0.03 + thick * s, y]); }
    const shape = new THREE.Shape(side.map(([x, y]) => new THREE.Vector2(x, y)).concat([...side].reverse().map(([x, y]) => new THREE.Vector2(-x, y))));
    const g = new THREE.ExtrudeGeometry(shape, { depth: 1.1, bevelEnabled: false });
    g.translate(0, 0, -0.55);
    t.group.add(solid(g, t.color('cyan'), { ghost: true, ink: 0.03 }));
    t.hollow = hollow;
    return {};
  },
  rays(t) {
    const lens = t.world.find(t.p.through ?? t.p.lens ?? t.p.via) ?? [...t.world.things.values()].findLast(x => x.kind === 'lens'), count = Math.min(9, t.n('count', 5));
    const name = t.color('yellow'), curves = [];
    if (lens) {
      const c = t.world.goal(lens), f = t.n('focal', t.n('focus', 2.2)), spread = t.n('height', 1.7), start = c.x - t.n('distance', 2.8);
      for (let i = 0; i < count; i++) {
        const y = count > 1 ? (i / (count - 1) - 0.5) * spread : 0, bend = V(c.x, c.y + y, c.z), reach = lens.hollow ? 2.8 : f + 1.2;
        const slope = (lens.hollow ? 1 : -1) * y / f;
        curves.push(bentPath([V(start, c.y + y, c.z), bend, V(c.x + reach, c.y + y + slope * reach, c.z)], 0.02));
      }
      if (!lens.hollow) t.names.push([t.p.focuslabel ?? 'Focus', V(c.x + f, c.y - 0.25, c.z), false]);
    } else {
      const [from, to] = t.ends(V(-2), V(2));
      for (let i = 0; i < count; i++) { const s = V(0, count > 1 ? (i / (count - 1) - 0.5) * t.n('height', 1) : 0); curves.push(new THREE.LineCurve3(from.clone().add(s), to.clone().add(s))); }
    }
    const ropes = curves.map(c => rope(c, name, 0.035, 0.014));
    ropes.forEach(r => t.group.add(r));
    t.grow = amount => ropes.forEach(r => r.userData.grow(amount));
    const dots = new Swarm(count * 2, new THREE.SphereGeometry(0.075, 12, 8), 'white', t.group, 0.6);
    return { absolute: true, path: curves[count >> 1], update(dt) {
      t.phase += dt * t.v('speed', 1) * 0.45;
      curves.forEach((c, i) => [0, 1].forEach(k => dots.put(i * 2 + k, c.getPointAt(((t.phase + k / 2) % 1 + 1) % 1), t.grown)));
      dots.done();
    } };
  },

  pendulum(t) {
    const length = t.n('length', 2), arm = new THREE.Group();
    arm.position.y = length / 2;
    arm.add(at(solid(new THREE.CylinderGeometry(0.03, 0.03, length, 8), 'ink', { ink: 0 }), 0, -length / 2), at(t.solid(new THREE.SphereGeometry(0.32, 28, 18), 'red'), 0, -length));
    t.group.add(arm, at(solid(new THREE.BoxGeometry(1.1, 0.12, 0.5), 'grey'), 0, length / 2 + 0.06));
    return { update(dt) { t.phase += dt * t.v('speed', 1) * 3.1 / Math.sqrt(length); arm.rotation.z = Math.sin(t.phase) * t.v('swing', 35) * Math.PI / 180; } };
  },
  spring(t) {
    const points = Array.from({ length: 8 * 16 + 1 }, (_, i) => V(Math.cos(i / 16 * TAU) * 0.3, -i / 128, Math.sin(i / 16 * TAU) * 0.3));
    const wire = rope(new THREE.CatmullRomCurve3(points), t.color('ink'), 0.04, 0.012), weight = solid(new THREE.BoxGeometry(0.8, 0.6, 0.6), 'red');
    t.group.add(at(wire, 0, 1.2), weight, at(solid(new THREE.BoxGeometry(1.2, 0.12, 0.6), 'grey'), 0, 1.26));
    return { update(dt) { t.phase += dt * t.v('speed', 1) * 3; const s = t.v('length', 1.7) + Math.sin(t.phase) * t.v('height', 0.45); wire.scale.y = s; weight.position.y = 1.2 - s - 0.3; } };
  },
};

export { V, solid, letters, bentPath };
