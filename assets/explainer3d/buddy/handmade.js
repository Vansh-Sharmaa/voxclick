// Objects sculpted by hand, in code, for the "made by hand" choice of 3D models. Offline and instant.
import owl from './handmade/owl.js';
import heart from './handmade/heart.js';
import v8 from './handmade/v8.js';
import guitar from './handmade/guitar.js';
import eiffel from './handmade/eiffel.js';
import jet from './handmade/jet.js';
import trex from './handmade/trex.js';
import skull from './handmade/skull.js';
import toaster from './handmade/toaster.js';
import sewing from './handmade/sewing.js';
import microscope from './handmade/microscope.js';
import kabuto from './handmade/kabuto.js';
import virus from './handmade/virus.js';
import sneaker from './handmade/sneaker.js';
import watch from './handmade/watch.js';
import pelican from './handmade/pelican.js';

/// Each one: the names it goes by (lowercase, the usual one first), words that may stand beside a name without making it another thing
/// (`also`), whether its inside shows already (`open`), and a function that returns a THREE.Group. Any size: the stage fits it.
export const objects = [
  // Two designs of our own. Film props aren't here on purpose: ours would be the wrong thing for those names.
  { names: ['owl helmet', 'armoured helmet', 'armored helmet', 'scout helmet'], also: 'armoured armored scout steel', build: owl },
  { names: ['pelican freighter', 'star freighter', 'space freighter', 'cargo spaceship', 'freighter spaceship'], also: 'star space pelican cargo', build: pelican },
  { names: ['human heart', 'heart', 'heart anatomy'], also: 'anatomical anatomy muscle organ beating', build: heart },
  { names: ['v8 car engine', 'v8 engine', 'v8', 'v8 motor', 'car engine', 'v8 internal combustion engine'], also: 'car petrol gasoline automobile muscle', build: v8 },
  { names: ['electric guitar', 'guitar'], also: 'rock solid body', build: guitar },
  { names: ['eiffel tower', 'tour eiffel'], also: 'paris french france', build: eiffel },
  { names: ['jet engine', 'turbofan', 'turbofan engine', 'aircraft engine', 'airplane engine', 'plane engine', 'turbofan jet engine'], also: 'aircraft airplane plane cutaway', build: jet, open: true },
  { names: ['tyrannosaurus rex', 'tyrannosaurus', 't rex', 'trex', 'tyrannosaur'], also: 'dinosaur', build: trex },
  { names: ['human skull', 'skull', 'cranium'], also: 'anatomical anatomy bone head', build: skull },
  { names: ['toaster', 'bread toaster'], also: 'retro kitchen electric two slice', build: toaster },
  { names: ['sewing machine'], also: 'vintage antique old black', build: sewing },
  { names: ['microscope'], also: 'light optical compound laboratory lab binocular', build: microscope },
  { names: ['samurai helmet', 'kabuto', 'samurai mask'], also: 'japanese warrior armour armor', build: kabuto },
  { names: ['coronavirus', 'corona virus', 'covid', 'covid 19', 'covid virus', 'covid 19 virus', 'sars cov 2', 'coronavirus particle', 'coronavirus virion'], also: 'virus particle sars cov 2 covid 19', build: virus },
  { names: ['sneaker', 'running shoe', 'trainer shoe', 'sports shoe', 'tennis shoe', 'gym shoe'], also: 'running sports shoe blue', build: sneaker },
  { names: ['movement of a mechanical watch', 'mechanical watch movement', 'watch movement', 'movement of a watch', 'clockwork of a watch', 'mechanical watch', 'inside of a watch', 'watch mechanism'], also: 'mechanical swiss automatic wrist inner inside', build: watch, open: true },
];

// Words that say nothing about what the thing is.
const EMPTY = new Set('a an the of in my your some this that real realistic detailed 3d model picture view 3 d whole full complete typical classic modern la le'.split(' '));
/// A name as a sorted bag of plain words: no accents, no plurals, no "the", "samurai's" as "samurai".
function words(name) {
  const plain = String(name ?? '').normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase().replace(/[’']s\b/g, '').replace(/[^a-z0-9]+/g, ' ').replace(/\bv 8\b/g, 'v8').trim();
  return plain.split(' ').filter(w => w && !EMPTY.has(w)).map(w => w.length > 3 && /[^sui]s$/.test(w) ? w.slice(0, -1) : w);
}
const key = list => [...new Set(list)].sort().join(' ');

/// Finds an object by a loosely written name. Every word must fit: one that isn't known ("acoustic guitar", "heart of a whale") means
/// it's something else, and then there's nothing rather than a wrong thing.
export function find(name) {
  const said = words(name), asked = key(said);
  if (!asked) return null;
  for (const o of objects) if (o.names.some(n => key(words(n)) === asked)) return o;
  let best = null, most = 0;
  for (const o of objects) {
    const also = new Set(words(o.also));
    for (const n of o.names) {
      const own = [...new Set(words(n))];
      if (own.length > most && own.every(w => said.includes(w)) && said.every(w => own.includes(w) || also.has(w))) { best = o; most = own.length; }
    }
  }
  return best;
}

/// Made to be looked into: nothing has to be cut away.
export function isOpenAlready(name) { return !!find(name)?.open; }

export function handmade(name) {
  return find(name)?.build() ?? null;
}
