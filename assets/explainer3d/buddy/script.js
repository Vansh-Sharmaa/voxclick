// Reads the stage script: one line per thing. Plain data comes out, nothing is ever run. A line it can't read is dropped
// on its own, so one slip by the model costs one part, not the lesson.
//
//   ADD battery b at=0,-1.5 label=Battery      SET b size=1.5      REMOVE b
//   LOOK b | LOOK all | LOOK top               SWAP bars 1 3       CLEAR      TITLE How a motor works
//   APART | OUT Faceplate | TOGETHER            the real model's pieces slide out, all or one, and back
//   OPEN | GLASS                               its front half is cut away, or its outside turns to glass; TOGETHER ends that, too
//   POINT 430,520 Faceplate                    a spot on the real model, as seen in the picture of it (0 to 1000), and its name

const KINDS = ['ball', 'box', 'tube', 'cone', 'ring', 'plate', 'arrow', 'line', 'text', 'battery', 'bulb', 'wire', 'flow', 'resistor',
  'switch', 'coil', 'loop', 'magnet', 'field', 'gear', 'planet', 'wave', 'speaker', 'atom', 'molecule', 'helix', 'layers', 'bars', 'graph',
  'lens', 'rays', 'pendulum', 'spring', 'cloud', 'eye', 'person', 'engine', 'rocket', 'device', 'house', 'tree', 'airplane', 'circuit', 'model'];

const ALIASES = {
  sphere: 'ball', circle: 'ball', dot: 'ball', sun: 'planet', star: 'planet', moon: 'planet', earth: 'planet', electron: 'ball', proton: 'ball',
  particle: 'ball', nucleus: 'ball', cell: 'ball', drop: 'ball', cube: 'box', block: 'box', rect: 'box', wall: 'box', cylinder: 'tube', rod: 'tube',
  pipe: 'tube', shaft: 'tube', axle: 'tube', torus: 'ring', disc: 'plate', disk: 'plate', plane: 'airplane', aeroplane: 'airplane', aircraft: 'airplane', jet: 'airplane', wing: 'airplane', layer: 'layers', ground: 'plate', screen: 'plate',
  vector: 'arrow', force: 'arrow', path: 'line', label: 'text', formula: 'text', equation: 'text', cell_battery: 'battery', lamp: 'bulb',
  light: 'bulb', lightbulb: 'bulb', cable: 'wire', current: 'flow', electrons: 'flow', particles: 'flow', stream: 'flow', solenoid: 'coil',
  rotor: 'loop', dna: 'helix', array: 'bars', chart: 'graph', plot: 'graph', beam: 'rays', ray: 'rays', head: 'person', ear: 'person',
  phone: 'device', smartphone: 'device', computer: 'device', laptop: 'device', router: 'device', server: 'device', monitor: 'device', tv: 'device',
  rope: 'line', string: 'line', cord: 'line', pulley: 'ring', wheel: 'ring', tire: 'ring', microphone: 'tube', mic: 'tube', oven: 'box', container: 'box', weight: 'box', tank: 'box', room: 'box',
  bird: 'airplane', engine_block: 'engine', capacitor: 'layers', led: 'bulb', table: 'plate', floor: 'plate', street: 'plate', glass: 'lens', sea: 'box', ocean: 'box', ice: 'box',
  building: 'house', home: 'house', plant: 'tree', piston: 'engine', cylinder_engine: 'engine', spaceship: 'rocket', antenna: 'cone',
  water: 'molecule', transistor: 'layers', stack: 'layers', sound: 'wave', cog: 'gear', soundwave: 'wave',
};

const COLORS = {
  yellow: 'yellow', gold: 'yellow', orange: 'yellow', brown: 'yellow', red: 'red', crimson: 'red', cyan: 'cyan', blue: 'cyan', teal: 'cyan', lightblue: 'cyan',
  magenta: 'magenta', pink: 'magenta', purple: 'magenta', violet: 'magenta', green: 'green', lime: 'green', white: 'white', silver: 'grey',
  gray: 'grey', grey: 'grey', black: 'ink', ink: 'ink', dark: 'ink',
};

const clean = text => text.trim().replace(/^["'“”‘’(]+|["'“”‘’),;]+$/g, '').trim();

export function color(value, otherwise) {
  if (!value) return otherwise;
  return COLORS[clean(value).toLowerCase().replace(/^(light|dark|bright)[\s_-]?/, '')] ?? otherwise;
}

export function numbers(value) {
  return (String(value ?? '').match(/-?\d*\.?\d+(?:e-?\d+)?/gi) ?? []).map(Number).filter(Number.isFinite);
}

export function yes(value) { return /^(yes|true|on|1|open)$/i.test(clean(String(value ?? ''))); }

export function list(value) { return String(value ?? '').split(/[,|]/).map(clean).filter(Boolean); }

export function parse(line) {
  const text = String(line).trim().replace(/^[-*•\s[]+/, '').replace(/\]\s*$/, '').slice(0, 500);
  const verb = /^(ADD|SET|REMOVE|LOOK|SWAP|CLEAR|TITLE|POINT|OUT|APART|TOGETHER|OPEN|GLASS)\b/.exec(text)?.[1];
  if (!verb) return null;
  const rest = text.slice(verb.length).trim();
  if (['CLEAR', 'APART', 'TOGETHER', 'OPEN', 'GLASS'].includes(verb)) return { verb };
  if (verb === 'OUT') { const label = clean(rest).slice(0, 40); return label ? { verb, label } : null; }
  if (verb === 'TITLE') return rest ? { verb, text: clean(rest).slice(0, 60) } : null;
  if (verb === 'POINT') {
    const spot = /[[(]?\s*(?:at\s*=\s*)?(?:x\s*=\s*)?\b(\d{1,4})\s*(?:,|\s)\s*(?:y\s*=\s*)?(\d{1,4})\b\s*[\])]?/.exec(rest);
    const label = clean((spot ? rest.replace(spot[0], ' ') : rest).replace(/\b(?:label|name|at)\s*=/g, ' ').replace(/\s+/g, ' ').replace(/^[\s,:–-]+/, '')).slice(0, 32);
    if (!label) return null;
    const inside = spot && spot[1] <= 1000 && spot[2] <= 1000;
    return { verb, label: label[0].toUpperCase() + label.slice(1), at: inside ? [spot[1] / 1000, spot[2] / 1000] : null };
  }

  // key=value pairs; a value goes on to the next key, so labels need no quotes.
  const starts = [];
  const key = /(^|\s)([a-zA-Z_]+)\s*=\s*/g;
  let quoted = [];
  for (const m of rest.matchAll(/"[^"]*"/g)) quoted.push([m.index, m.index + m[0].length]);
  for (let m; (m = key.exec(rest));) {
    if (quoted.some(([a, b]) => m.index >= a && m.index < b)) continue;
    starts.push({ name: m[2].toLowerCase(), from: m.index, value: m.index + m[0].length });
  }
  const props = {};
  starts.forEach((s, i) => { props[s.name] = clean(rest.slice(s.value, starts[i + 1]?.from ?? rest.length)); });
  const words = rest.slice(0, starts[0]?.from ?? rest.length).split(/[\s,]+/).map(clean).filter(Boolean).map(w => w.toLowerCase());

  if (verb === 'ADD') {
    if (!words.length) return null;
    const said = words[0];
    // "id=sw1", or "ADD magnet south=S": the id and the pole in an odd place.
    if (props.id && words.length === 1) words.push(props.id.toLowerCase().split(/\s/)[0]);
    delete props.id;
    if (said === 'magnet' && !props.pole) {
      const end = ['north', 'south'].find(k => props[k] !== undefined);
      if (end) { props.pole = end[0].toUpperCase(); if (words.length === 1) words.push(end); delete props[end]; }
    }
    let kind = KINDS.includes(said) ? said : ALIASES[said];
    // A thing nobody drew yet still shows up, as something fitting.
    if (!kind) kind = props.along ? 'flow' : props.from ? 'arrow' : props.orbit || props.orbits ? 'planet' : 'ball';
    if (!KINDS.includes(said) && !ALIASES[said] && !props.label) props.label = said.replace(/_/g, ' ').replace(/^./, c => c.toUpperCase());
    if (props.opacity && numbers(props.opacity)[0] < 0.9) props.ghost ??= 'yes';
    if (said === 'sun' || said === 'star') { props.glow ??= '1'; props.color ??= 'yellow'; }
    if (kind === 'ball' && (props.orbit || props.orbits)) kind = 'planet';
    return { verb, kind, said, id: words[1] ?? said, named: words.length > 1, props };
  }
  if (!words.length) return null;
  if (verb === 'SWAP') {
    const places = words.slice(1).map(Number).filter(Number.isInteger);
    // Places count from 1; a zero means it counted from 0.
    const shift = places.includes(0) ? 1 : 0;
    return places.length >= 2 ? { verb, id: words[0], places: places.slice(0, 2).map(p => p + shift) } : null;
  }
  if (verb === 'LOOK') return { verb, id: words[words.length - 1] };
  if (verb === 'SET') return Object.keys(props).length ? { verb, id: words[words.length - 1], props } : null;
  return { verb, id: words[words.length - 1] };
}
