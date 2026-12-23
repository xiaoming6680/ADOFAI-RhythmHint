// 谱面画布每帧画了什么：画布打桩只计数，不真的画。
const { test } = require('node:test');
const assert = require('node:assert/strict');

globalThis.window = globalThis;
globalThis.FingeringModel = require('../model.js');
globalThis.devicePixelRatio = 1;

/** 假的 2D 画布：每种调用记个数。 */
function fakeContext(counts) {
  return new Proxy({}, {
    get(target, key) {
      if (key in target) return target[key];
      if (key === 'createLinearGradient' || key === 'createRadialGradient') return () => ({ addColorStop() {} });
      if (key === 'createPattern') return () => ({ pattern: true });
      if (key === 'measureText') return () => ({ width: 40 });
      return () => { counts[key] = (counts[key] || 0) + 1; };
    },
    set(target, key, value) { target[key] = value; return true; },
  });
}
function fakeCanvas(w, h, counts) {
  const g = fakeContext(counts);
  return { getContext: () => g, getBoundingClientRect: () => ({ width: w, height: h, left: 0, top: 0 }), width: 0, height: 0 };
}
// 背景点阵的小图块画在离屏画布上
globalThis.document = { createElement: () => fakeCanvas(22, 22, {}) };
require('../view.js');

/** 长谱：perSec 个音符每秒，两种参考排法都和当前手序不一样。 */
function makeDoc(count, perSec) {
  const notes = [], regular = new Map(), alternate = new Map();
  for (let i = 0; i < count; i++) {
    const lanes = [[i % 4, 0]];
    notes.push({ id: i, time: i / perSec, tile: i + 1, lastTile: i + 1, lanes, orig: lanes.map(l => l.slice()), auto: false });
    regular.set(i + 1, { lastTile: i + 1, lanes: [[(i + 1) % 4, 0]] });
    alternate.set(i + 1, { lastTile: i + 1, lanes: [[(i + 2) % 4, 0]] });
  }
  const beats = [];
  for (let t = 0, k = 0; t < count / perSec; t += 0.3, k++) beats.push({ time: t, measure: k % 4 === 0 });
  return { keys: 4, keyLabels: ['D', 'F', 'J', 'K'], notes, refs: { accentRegular: regular, alternate }, beats, tempo: [{ time: 0, bpm: 200 }] };
}

function stateAt(doc, time) {
  return {
    doc, time, pxPerSec: 240, show: { beats: true, wave: false, gaps: true, ghost: true, accentRegular: true, alternate: true },
    leftInset: 0, rightInset: 312, refScale: 0.5, round: false, preview: null, selection: new Set(), hover: null, anims: new Map(), now: 0,
    playing: true, loop: { a: null, b: null, on: false }, flash: [], press: [], labels: doc.keyLabels, t: k => k, waveform: null, audioOffset: 0, box: null,
  };
}

test('the playhead shows rounded milliseconds just like the transport', () => {
  const view = new globalThis.ChartView(fakeCanvas(1280, 720, {}));
  const state = stateAt(makeDoc(4, 1), 0);
  view.resize();
  view.setDoc(state.doc);
  view.layout(state);
  let drawn;
  view.g.fillText = text => { drawn = text; };
  for (const [time, expected] of [[5.8125, '0:05.813'], [59.9996, '1:00.000'], [-0.0003, '0:00.000'], [-0.126, '-0:00.126']]) {
    view.drawPlayhead({ time });
    assert.equal(drawn, expected);
  }
});

test('a narrow stage keeps every lane and the paged reference reachable', () => {
  for (const width of [268, 338, 456, 572]) {
    for (const keys of [4, 6, 8]) {
      const doc = makeDoc(12, 3);
      doc.keys = keys;
      const state = stateAt(doc, 0);
      state.rightInset = 0;
      state.show.wave = true;
      state.waveform = {};
      const view = new globalThis.ChartView(fakeCanvas(width, 440, {}));
      view.resize();
      view.setDoc(doc);
      const g = view.layout(state);
      assert.ok(g.lane >= 14);
      assert.ok(g.frame.x >= 0 && g.frame.x + g.frame.w <= width, width + 'px ' + keys + 'K');
      assert.equal(view.laneAt(g.main.x + g.main.w - 1), keys - 1);
      assert.ok(g.references.length > 0);
      assert.ok(g.references.length === 2 || (g.refPage && g.refPage.x < width));
    }
  }
});

test('reference columns skip notes that went past the judge line long ago', () => {
  const doc = makeDoc(6000, 30);
  // 参考排法里有一个长按：头在画面下面，尾巴还在画面里，要照常画
  doc.refs.accentRegular.set(3001, { lastTile: 3001, lanes: [[0, 6]] });
  const view = new globalThis.ChartView(fakeCanvas(1920, 1000, {}));
  view.resize();
  view.setDoc(doc);
  const state = stateAt(doc, 103);
  let hidden = 0, holds = 0;
  view.gameNote = function (x, lw, s, y, color) {
    if (y > this.geom.bottom + 30) hidden++; // 判定线下面、被裁掉看不见
    return globalThis.ChartView.prototype.gameNote.call(this, x, lw, s, y, color);
  };
  view.gameHold = function (...args) { holds++; return globalThis.ChartView.prototype.gameHold.apply(this, args); };
  view.draw(state);
  assert.equal(hidden, 1); // 只有那个长按的头
  assert.equal(holds, 1);
});

test('the background dots are one pattern fill, not thousands of tiny squares', () => {
  const counts = {};
  const view = new globalThis.ChartView(fakeCanvas(1920, 1000, counts));
  view.resize();
  view.drawDots(stateAt(makeDoc(10, 10), 12.345));
  assert.ok((counts.fillRect || 0) <= 1, String(counts.fillRect));
});

test('right-side reference pages expose every enabled file and keep the current lanes in place', () => {
  const doc = makeDoc(12, 10), state = stateAt(doc, 0);
  for (const id of ['steady', 'grouped', 'reviewed', 'workbench', 'file:A.json', 'file:B.json']) {
    doc.refs[id] = doc.refs.alternate;
    state.show[id] = true;
  }
  const view = new globalThis.ChartView(fakeCanvas(940, 800, {}));
  view.resize();
  view.setDoc(doc);
  const first = view.layout(state), seen = new Set();
  assert.ok(first.refPage.count < first.refPage.total);
  for (let start = 0; start < first.refPage.total; start += first.refPage.count) {
    state.refStart = start;
    const page = view.layout(state);
    assert.deepEqual(page.main, first.main);
    for (const col of page.references) { // 参考列都在当前手序右边
      assert.ok(col.x >= page.main.x + page.main.w);
      seen.add(col.id);
    }
  }
  assert.deepEqual(seen, new Set(Object.keys(doc.refs)));
  state.show['file:B.json'] = false;
  assert.ok(view.layout(state).references.every(col => col.id !== 'file:B.json'));
});

test('reference chords use the first of their own tiles in every key layout', () => {
  const doc = makeDoc(3, 5);
  doc.hits = doc.notes.map(n => ({ tile: n.tile, time: n.time }));
  doc.refs.groupedWide = new Map([[1, { lastTile: 2, lanes: [[2, 0], [3, 0]] }]]);
  const view = new globalThis.ChartView(fakeCanvas(1280, 800, {}));
  for (const keys of [4, 6, 8]) {
    doc.keys = keys;
    view.setDoc(doc);
    const chord = view.referenceTracks.get('groupedWide').rows[0];
    assert.equal(chord.time, doc.hits[0].time);
    assert.equal(chord.lastTile, doc.hits[1].tile);
  }
});

test('a reference can show a separate tap on a tile grouped into a chord in the current order', () => {
  const doc = makeDoc(3, 5);
  doc.hits = doc.notes.map(n => ({ tile: n.tile, time: n.time }));
  doc.notes.splice(1, 1);
  doc.notes[0].lastTile = 2;
  doc.notes[0].lanes = [[0, 0], [1, 0]];
  const view = new globalThis.ChartView(fakeCanvas(1280, 800, {}));
  view.resize();
  view.setDoc(doc);
  const state = stateAt(doc, 0), geo = view.layout(state), draws = [];
  view.gameNote = (_x, _w, _s, y) => draws.push(y);
  view.drawReference(geo.references.find(c => c.id === 'alternate'), 'alternate', state, 0, 1);
  assert.deepEqual(draws, doc.hits.map(h => view.yAt(h.time, state)));
});

test('switching key counts eases the lane width instead of jumping', () => {
  // 2026-12-13 用户：编辑器切换 4K、6K、8K 加过渡动画
  const four = makeDoc(40, 10), six = { ...makeDoc(40, 10), keys: 6, keyLabels: ['S', 'D', 'F', 'J', 'K', 'L'] };
  const view = new globalThis.ChartView(fakeCanvas(1600, 900, {}));
  view.resize();
  view.setDoc(four);
  const state = stateAt(four, 0);
  const before = view.layout(state).main.w;
  view.setDoc(six);
  state.doc = six;
  state.now = 1000;
  assert.ok(Math.abs(view.layout(state).main.w - before) < 1e-6, 'the first frame keeps the old width');
  state.now = 1160;
  const middle = view.layout(state);
  state.now = 1400;
  const after = view.layout(state);
  assert.ok(middle.main.w > before && middle.main.w < after.main.w, `${before} < ${middle.main.w} < ${after.main.w}`);
  assert.equal(after.lane, Math.floor(after.lane), 'it settles on the normal whole-pixel lane width');
  assert.equal(view.keySwitch, null);
});

test('notes can run upward like the game: the judge line near the top and the future below it', () => {
  // 游戏的下落面板可以改成从下往上（上落式）：编辑器的音符方向选与游戏一致或从下往上时整个上下翻过来
  const doc = makeDoc(100, 4);
  const view = new globalThis.ChartView(fakeCanvas(1920, 1000, {}));
  view.resize();
  view.setDoc(doc);
  const down = stateAt(doc, 10);
  view.draw(down);
  const before = view.geom;
  assert.equal(before.dir, 1);
  assert.ok(view.yAt(11, down) < before.playY, 'top to bottom: the future is above the judge line');

  const state = Object.assign(stateAt(doc, 10), { upward: true });
  view.draw(state);
  const geo = view.geom;
  assert.equal(geo.dir, -1);
  assert.ok(geo.playY < view.h / 2 && geo.playY > geo.noteTop, 'the receptors sit just under the column titles');
  assert.ok(view.yAt(11, state) > geo.playY, 'the future is below the judge line');
  assert.ok(view.yAt(9, state) < geo.playY, 'the past is above it');
  for (const t of [8.5, 10, 12.25]) assert.ok(Math.abs(view.timeAt(view.yAt(t, state), state) - t) < 1e-9, String(t));
  assert.equal(geo.bottom, before.bottom, 'the panel keeps its size');
  assert.ok(Math.abs((geo.bottom - geo.playY) - (before.playY - before.noteTop)) < 1e-9, 'the same stretch of the future is in view');
  const lane = k => geo.main.lanesX + (k + 0.5) * geo.lane;
  assert.equal(view.hit(lane(0), geo.playY + 240, state).note.id, 44, 'the note at 11 s is one second below the judge line');
  const empty = view.hit(lane(3), geo.playY + 264, state);
  assert.equal(empty.kind, 'empty');
  assert.ok(Math.abs(empty.time - 11.1) < 1e-9);
});

test('drawn upward: holds trail below the head, key names sit above the receptors, the side columns keep their labels', () => {
  const doc = makeDoc(100, 4);
  doc.notes[44].lanes = [[0, 0.5]]; // 11 秒处的长按
  const view = new globalThis.ChartView(fakeCanvas(1920, 1000, {}));
  view.resize();
  view.setDoc(doc);
  const run = upward => {
    const state = Object.assign(stateAt(doc, 10), { upward, playing: false }), texts = [], holds = [];
    view.g.fillText = (text, x, y) => texts.push({ text, x, y });
    view.gameHold = function (x, lw, s, y, y1, color) {
      if (x >= this.geom.main.x && x < this.geom.main.x + this.geom.main.w) holds.push([y, y1]);
      return globalThis.ChartView.prototype.gameHold.call(this, x, lw, s, y, y1, color);
    };
    view.draw(state);
    const geo = view.geom, at = x => texts.filter(t => t.x === x).length;
    return { state, geo, holds, keys: texts.filter(t => doc.keyLabels.includes(t.text)), ruler: at(geo.ruler.x + geo.ruler.w - 10), gaps: at(geo.gaps.x + 12) };
  };
  const down = run(false), up = run(true);
  assert.equal(down.holds.length, 1);
  assert.ok(down.holds[0][1] < down.holds[0][0], 'top to bottom: the tail is above the head');
  assert.equal(up.holds.length, 1);
  assert.ok(up.holds[0][1] > up.holds[0][0], 'bottom to top: the tail is below the head');
  assert.equal(down.keys.length, 4);
  assert.ok(down.keys.every(k => k.y > down.geo.playY));
  assert.equal(up.keys.length, 4);
  assert.ok(up.keys.every(k => k.y < up.geo.playY && k.y > up.geo.noteTop - 6), 'key names above the receptors, below the titles');
  assert.ok(up.ruler >= 4 && Math.abs(up.ruler - down.ruler) <= 2, `bar numbers ${down.ruler} / ${up.ruler}`);
  assert.ok(up.gaps > 5 && Math.abs(up.gaps - down.gaps) <= 2, `gap labels ${down.gaps} / ${up.gaps}`);

  // 框选：框住判定线下面 5 到 245 像素，就是之后 0.02 到 1.02 秒
  const box = { x0: up.geo.main.x, x1: up.geo.main.x + up.geo.main.w, y0: up.geo.playY + 245, y1: up.geo.playY + 5 };
  assert.deepEqual(view.notesInBox(box, up.state), [41, 42, 43, 44]);
});
