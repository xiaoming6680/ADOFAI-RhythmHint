// 手序编辑器的界面层：在假页面里跑界面层（app-*.js、app.js）原文（tests/app-harness.cjs），复现 2026-11-19 评审找到的交互问题。
// 草稿的问题在 app-draft.test.cjs，按钮、面板、音乐的接线在 app-wiring.test.cjs。
// 运行：node --test src/RhythmHint.Editor/tests/
const { test } = require('node:test');
const assert = require('node:assert/strict');
const { boot, fakeDir, fakeIndexedDb, named, DRAFT, session, lanesOf, otherLevel, recentOf, editSingle, T, hasToast } = require('./app-harness.cjs');

const draftOf = (h, s) => JSON.parse(h.storage.get(DRAFT + s.id));

/** 第 3 个和最后一个音符是自动补齐的会话。 */
function autoSession() {
  const s = session();
  s.fromAuto = s.fromAuto.map((_, i) => (i === 3 || i === s.fromAuto.length - 1 ? 1 : 0));
  return s;
}

test('N goes on to the next place to review and wraps around', () => {
  // 复现：跳过去时画面停在音符前 0.6 秒，下一次从画面时间往后找还是它，按 N 永远停在第一处
  const h = boot({ session: autoSession() });
  h.frames(2);
  const last = h.t.state.doc.notes.length - 1;
  const seen = [];
  for (let k = 0; k < 3; k++) { h.key('n'); h.frames(60); seen.push([...h.t.state.selection]); }
  assert.deepEqual(seen, [[3], [last], [3]]);
});

test('the review marks go away once a note is changed or confirmed, and stay away', async () => {
  const s = autoSession(), storage = new Map();
  let h = boot({ session: s, storage });
  h.frames(2);
  const doc = h.t.state.doc;
  assert.equal(h.el('docCheck').textContent, T(h, 'doc.check', 2));
  editSingle(h, doc.notes[3]);
  assert.equal(h.el('docCheck').textContent, T(h, 'doc.check', 1), 'changed');
  const last = doc.notes.at(-1);
  h.select(last.id);
  h.key(doc.keyLabels[lanesOf(last)[0]].toLowerCase()); // 按它现在的键：看过了
  assert.ok(h.el('docCheck').hidden, 'confirmed');
  assert.equal(last.auto, false);
  await h.wait(700);
  assert.deepEqual(draftOf(h, s).confirmed, [[last.tile, last.lastTile]]);

  h = boot({ session: s, storage });
  h.frames(2);
  assert.ok(h.el('docCheck').hidden, 'still confirmed after reopening');
});

test('save asks for the file name, validates it and only applies a confirmed change', async () => {
  const s = session(), dir = fakeDir('Fingerings');
  const h = boot({ session: s, idb: fakeIndexedDb(new Map([['fingerings', dir]])), picks: [] });
  h.frames(2);
  const doc = h.t.state.doc, original = doc.fileName, input = h.el('modalName');
  h.el('saveBtn').click();
  await h.until(() => !h.el('modal').hidden, 'file name');
  assert.equal(input.value, original.replace(/\.json$/i, ''));
  for (const value of [' ', '..', 'COM1', '../test', 'x\\y', 'a'.repeat(251)]) {
    input.value = value;
    input.dispatch('input', { target: input });
    h.key('Enter', { target: input });
    assert.ok(h.el('modalOk').disabled && !h.el('modalNameError').hidden);
    assert.equal(dir.files.size, 0);
  }
  h.key('Escape', { target: input });
  await h.wait(10);
  assert.equal(doc.fileName, original);
  assert.equal(dir.files.size, 0);
  h.key('s', { ctrlKey: true });
  await h.until(() => !h.el('modal').hidden, 'reopened');
  input.value = ' 第二版.JSON ';
  input.dispatch('input', { target: input });
  assert.equal(input.value, '第二版');
  assert.ok(!h.el('modalSuffix').hidden);
  h.key('Enter', { target: input, isComposing: true });
  assert.equal(dir.files.size, 0);
  h.key('Enter', { target: input });
  await h.until(() => dir.files.has('第二版.json'), 'named save');
  assert.equal(doc.fileName, '第二版.json');
  assert.equal(h.el('fName').value, '第二版');
});

for (const existing of [true, false]) {
  test('saving leaves a concurrent ' + (existing ? 'edit' : 'new file') + ' alone and keeps the pending changes', async () => {
    const dir = fakeDir('Fingerings'), getHandle = dir.getFileHandle;
    const h = boot({ session: session(), idb: fakeIndexedDb(new Map([['fingerings', dir]])), picks: [] });
    h.frames(2);
    const doc = h.t.state.doc, file = doc.fileName;
    if (existing) {
      h.el('saveBtn').click();
      await h.confirmName();
      await h.until(() => dir.files.has(file));
    }
    const concurrent = existing ? JSON.stringify({ ...JSON.parse(dir.files.get(file)), comment: 'another edit' }) : '{"another":1}';
    let aborted = 0;
    dir.getFileHandle = async (name, opts) => {
      const handle = await getHandle(name, opts);
      return { ...handle, async createWritable(options) {
        const writer = await handle.createWritable(options);
        return { ...writer, async write(text) {
          await writer.write(text);
          dir.files.set(name, concurrent);
        }, async abort() { aborted++; } };
      } };
    };
    editSingle(h, doc.notes[0]);
    h.el('saveBtn').click();
    await h.confirmName();
    assert.equal(dir.files.get(file), concurrent);
    assert.equal(aborted, 1);
    assert.ok(h.el('docDirty').classList.contains('on'));
    assert.ok(hasToast(h, 'save.failed', T(h, 'save.changed')));
    dir.getFileHandle = getHandle;
    h.el('saveBtn').click();
    await h.confirmName();
    assert.ok(!h.el('docDirty').classList.contains('on'));
    if (!existing) assert.equal(dir.files.get(file), concurrent);
  });
}

for (const failed of ['write', 'close']) {
  test('an aborted ' + failed + ' is reported and releases the writer for a retry', async () => {
    const dir = fakeDir('Fingerings'), getHandle = dir.getFileHandle;
    let aborted = 0;
    dir.getFileHandle = async (name, opts) => {
      const handle = await getHandle(name, opts);
      return { ...handle, createWritable: async () => ({
        write: async () => {}, close: async () => {},
        [failed]: async () => { throw named('AbortError', 'disk interrupted'); },
        abort: async () => { aborted++; throw named('InvalidStateError'); },
      }) };
    };
    const h = boot({ session: session(), idb: fakeIndexedDb(new Map([['fingerings', dir]])), picks: [] });
    h.frames(2);
    editSingle(h, h.t.state.doc.notes[0]);
    h.el('saveBtn').click();
    await h.confirmName();
    assert.ok(hasToast(h, 'save.failed', 'disk interrupted'));
    assert.equal(aborted, 1);
    assert.ok(h.el('docDirty').classList.contains('on'));
    assert.equal(dir.files.size, 0);
    dir.getFileHandle = getHandle;
    h.key('s', { ctrlKey: true });
    await h.confirmName();
    await h.until(() => dir.files.size === 1);
    assert.ok(!h.el('docDirty').classList.contains('on'));
  });
}

for (const failure of ['blocked', 'abort']) {
  test('a folder database ' + failure + ' still allows choosing a folder and saving', async () => {
    const dir = fakeDir('Fingerings');
    const idb = { open() {
      const req = {};
      setImmediate(() => {
        if (failure === 'blocked') return req.onblocked?.();
        req.result = { close() {}, transaction() {
          const tx = { objectStore: () => ({ get() {}, put() {} }), error: named('AbortError') };
          setImmediate(() => tx.onabort?.());
          return tx;
        } };
        req.onsuccess();
      });
      return req;
    } };
    const h = boot({ session: session(), idb, picks: [dir] });
    h.el('saveBtn').click();
    await h.confirmName();
    await h.until(() => dir.files.size === 1);
  });
}

test('cancelling the folder picker is silent and leaves the edit unsaved', async () => {
  const h = boot({ session: session(), idb: fakeIndexedDb(), picks: [] });
  h.frames(2);
  editSingle(h, h.t.state.doc.notes[0]);
  const count = h.toasts.length;
  h.el('saveBtn').click();
  await h.confirmName();
  assert.equal(h.toasts.length, count);
  assert.ok(h.el('docDirty').classList.contains('on'));
});

test('repeated saves replace the previous save notice without removing review actions', async () => {
  const dir = fakeDir('Fingerings');
  const h = boot({ session: session(), idb: fakeIndexedDb(new Map([['fingerings', dir]])), picks: [] });
  const review = h.toasts.find(t => t.buttons.length);
  for (let i = 0; i < 3; i++) {
    h.el('saveBtn').click();
    await h.confirmName();
  }
  assert.equal(h.toasts.filter(t => t.kind.includes('ok') && !t.el.inert).length, 1);
  assert.ok(review && !review.el.inert);
});

test('a download does not count as saved', async () => {
  // 复现：浏览器没有文件夹接口时下载文件就算保存了，玩家没放进去也显示已保存
  const s = session();
  const h = boot({ session: s });
  h.frames(2);
  editSingle(h, h.t.state.doc.notes[0]);
  h.key('s', { ctrlKey: true });
  await h.confirmName();
  assert.ok(hasToast(h, 'save.downloaded', h.t.state.doc.fileName, h.t.state.doc.saveFolder || '…/Mods/RhythmHint/Fingerings'));
  assert.ok(h.el('docDirty').classList.contains('on'), 'still unsaved');
  await h.wait(700);
  assert.equal(draftOf(h, s).saved, false);
});

test('the file name typed in the file panel is kept in the draft', async () => {
  const s = session(), storage = new Map();
  let h = boot({ session: s, storage });
  h.frames(2);
  const input = h.el('fName');
  input.value = 'My take';
  input.dispatch('change', { target: input });
  assert.equal(h.t.state.doc.fileName, 'My take.json');
  await h.wait(700);
  assert.equal(draftOf(h, s).fileName, 'My take.json');

  h = boot({ session: s, storage });
  h.frames(2);
  assert.equal(h.t.state.doc.fileName, 'My take.json', 'from history the save goes to the same file');
  assert.equal(h.el('fName').value, 'My take');
});

test('file names typed in the panel are cleaned', () => {
  const h = boot({ session: session() });
  h.frames(2);
  const input = h.el('fName');
  input.value = '练习.v2.JSON.json';
  input.dispatch('input', { target: input });
  assert.equal(input.value, '练习.v2');
  input.value = 'nul';
  input.dispatch('change', { target: input });
  assert.equal(h.t.state.doc.fileName, '_nul.json');
  input.value = 'a\u0001b';
  input.dispatch('change', { target: input });
  assert.equal(h.t.state.doc.fileName, 'ab.json');
});

test('a folder that is not Fingerings is never remembered or saved into', async () => {
  // 复现：选错文件夹时可以点「仍然保存」，而且记进 IndexedDB，以后一直存错地方
  const idb = fakeIndexedDb(), wrong = fakeDir('Downloads'), right = fakeDir('Fingerings');
  const h = boot({ session: session(), idb, picks: [wrong, right] });
  h.frames(2);
  editSingle(h, h.t.state.doc.notes[0]);
  h.key('s', { ctrlKey: true });
  await h.until(() => !h.el('modal').hidden, 'the first-time dialog');
  h.el('modalOk').click();
  await h.until(() => h.el('modalBody').textContent === T(h, 'save.wrongFolder', 'Downloads'), 'the wrong-folder dialog');
  assert.equal(h.el('modalOk').textContent, T(h, 'save.pickAgain'), 'no way to save into it anyway');
  assert.equal(idb.store.size, 0);
  h.el('modalOk').click();
  await h.until(() => right.files.size === 1, 'saving into Fingerings');
  assert.equal(wrong.files.size, 0);
  assert.equal([...idb.store.values()][0], right);
});

test('a remembered folder that is gone is forgotten and chosen again', async () => {
  const old = fakeDir('Fingerings'), fresh = fakeDir('Fingerings');
  old.gone = true;
  const idb = fakeIndexedDb(new Map([['fingerings', old]]));
  const h = boot({ session: session(), idb, picks: [fresh] });
  h.frames(2);
  h.key('s', { ctrlKey: true });
  await h.confirmName();
  await h.until(() => !h.el('modal').hidden, 'asking for the folder again');
  assert.equal(h.el('modalBody').textContent, T(h, 'save.folderLost'));
  h.el('modalOk').click();
  await h.until(() => fresh.files.size === 1, 'saving into the new folder');
  assert.equal(idb.store.get('fingerings'), fresh);
});

test('a remembered folder whose permission was refused is forgotten and chosen again', async () => {
  const old = fakeDir('Fingerings', { permission: 'denied' }), fresh = fakeDir('Fingerings');
  const idb = fakeIndexedDb(new Map([['fingerings', old]]));
  const h = boot({ session: session(), idb, picks: [fresh] });
  h.frames(2);
  h.key('s', { ctrlKey: true });
  await h.confirmName();
  await h.until(() => !h.el('modal').hidden, 'asking for the folder');
  assert.ok(!idb.store.has('fingerings'), 'forgotten');
  h.el('modalOk').click();
  await h.until(() => fresh.files.size === 1, 'saving into the new folder');
  assert.equal(idb.store.get('fingerings'), fresh);
  assert.equal(old.files.size, 0);
});

test('the save location can be changed from the file panel', async () => {
  const old = fakeDir('Fingerings'), other = fakeDir('Fingerings');
  const idb = fakeIndexedDb(new Map([['fingerings', old]]));
  const h = boot({ session: session(), idb, picks: [other] });
  h.frames(2);
  h.el('changeFolder').click();
  await h.until(() => idb.store.get('fingerings') === other, 'remembering the new folder');
  assert.ok(hasToast(h, 'save.folderSet', 'Fingerings'));
  h.el('changeFolder').click(); // 这次在选文件夹时取消：原来的照旧
  await h.wait(20);
  assert.equal(idb.store.get('fingerings'), other);
});

test('opening another level resets the unsaved mark, loop and play button', async () => {
  const a = session(), b = otherLevel('16-abcdef', 0.5);
  const h = boot({ session: a, recent: recentOf(b, a), sessions: { [b.id]: { data: b } } });
  h.frames(2);
  const author = h.el('fAuthor');
  author.dispatch('input', { target: { value: 'Me' } });
  h.key('['); h.t.state.time += 1; h.key(']');
  assert.ok(h.el('loopBtn').classList.contains('on'));
  h.el('playBtn').click();
  assert.match(h.el('playBtn').innerHTML, /i-pause/);
  h.clickHistory(0);
  await h.until(() => h.t.state.doc.meta.song === b.fingering.song, 'the other level');
  assert.equal(h.t.metaDirty, false);
  assert.ok(!h.el('docDirty').classList.contains('on'));
  assert.ok(!h.el('loopBtn').classList.contains('on'));
  assert.match(h.el('playBtn').innerHTML, /i-play/);
  assert.equal(h.t.state.timeTarget, null);
});

test('lane keys that are also shortcuts are pointed out', () => {
  const s = session();
  s.keyLabels = ['Z', 'X', 'N', 'M'];
  const h = boot({ session: s });
  h.frames(2);
  assert.ok(hasToast(h, 'keys.clash', 'N M'));
  assert.equal(h.el('keysClash').hidden, false);
  assert.equal(h.el('keysClash').textContent, T(h, 'keys.clash', 'N M'));

  // 录键时设成快捷键也提示；按着 Ctrl 的组合不录
  const plain = boot({ session: session() });
  plain.frames(2);
  assert.ok(plain.el('keysClash').hidden);
  plain.t.capture(0);
  plain.key('z', { ctrlKey: true });
  assert.deepEqual(Array.from(plain.t.state.labels), ['D', 'F', 'J', 'K'], 'Ctrl+Z is not recorded');
  plain.key('m');
  assert.deepEqual(Array.from(plain.t.state.labels), ['M', 'F', 'J', 'K']);
  assert.ok(hasToast(plain, 'keys.clash', 'M'));
});

test('holding a lane key must not overwrite the notes after automatic advance', () => {
  const h = boot({ session: autoSession() });
  h.frames(2);
  const { state } = h.t, { notes, keyLabels } = state.doc;
  const key = keyLabels[0].toLowerCase();
  h.select(0);
  h.key(key);
  assert.deepEqual([...state.selection], [1]);
  const next = notes.slice(1).map(lanesOf);
  for (let i = 0; i < 5; i++) h.key(key, { repeat: true });
  assert.deepEqual([...state.selection], [1]);
  assert.deepEqual(notes.slice(1).map(lanesOf), next);
  assert.equal(notes[3].auto, true);
  h.keyUp(key);
  h.key(key);
  assert.deepEqual([...state.selection], [2]);
});

test('one press mirrors once but holding a navigation arrow still moves the selection', () => {
  const h = boot({ session: session() });
  h.frames(2);
  h.select(0);
  const note = h.t.state.doc.notes[0], before = lanesOf(note);
  h.key('m');
  const mirrored = lanesOf(note);
  assert.notDeepEqual(mirrored, before);
  h.key('m', { repeat: true });
  assert.deepEqual(lanesOf(note), mirrored);
  h.keyUp('m');
  h.key('ArrowUp');
  h.key('ArrowUp', { repeat: true });
  assert.deepEqual([...h.t.state.selection], [2]);
});

test('game key names like Keypad4 and LeftShift work as lane keys', () => {
  const s = session();
  s.keyLabels = ['Keypad4', 'LeftShift', 'J', 'Alpha1'];
  const h = boot({ session: s });
  h.frames(2);
  const doc = h.t.state.doc;
  h.select(doc.notes[0].id);
  h.key('4', { code: 'Numpad4' });
  assert.deepEqual(lanesOf(doc.notes[0]), [0]);
  h.select(doc.notes[1].id);
  const before = lanesOf(doc.notes[1]);
  h.key('4', { code: 'Digit4' }); // 主键盘的 4 不是 Keypad4
  assert.deepEqual(lanesOf(doc.notes[1]), before);
  h.key('1', { code: 'Digit1' });
  assert.deepEqual(lanesOf(doc.notes[1]), [3]);

  // Shift 单独按下松开才算轨道键；按着 Shift 按别的键、点音符加选都不算
  h.select(doc.notes[3].id);
  h.key('Shift', { code: 'ShiftLeft', shiftKey: true });
  h.key('Z', { code: 'KeyZ', shiftKey: true });
  h.keyUp('Shift', { code: 'ShiftLeft' });
  assert.deepEqual(lanesOf(doc.notes[3]), [2], 'Shift was part of a combination');
  h.select(doc.notes[5].id);
  h.key('Shift', { code: 'ShiftLeft', shiftKey: true });
  h.key('Shift', { code: 'ShiftLeft', shiftKey: true, repeat: true });
  h.keyUp('Shift', { code: 'ShiftLeft' });
  assert.deepEqual(lanesOf(doc.notes[5]), [1]);
  assert.equal(h.el('keymap').innerHTML.includes('Num4'), true, 'shown the way the game shows it');
});

test('Ctrl+S in a text box saves instead of opening the browser\'s save page dialog', async () => {
  const h = boot({ session: session() });
  h.frames(2);
  const box = h.el('fAuthor');
  box.focus();
  const e = h.key('s', { ctrlKey: true, target: box });
  await h.confirmName();
  assert.ok(e.prevented);
  assert.ok(hasToast(h, 'save.downloaded', h.t.state.doc.fileName, h.t.state.doc.saveFolder || '…/Mods/RhythmHint/Fingerings'));
});

test('clicking two levels quickly opens the one clicked last', async () => {
  const a = session(), x = otherLevel('16-111111', 0.5), y = otherLevel('16-222222', 1);
  const h = boot({ session: a, recent: recentOf(x, y, a), sessions: { [x.id]: { data: x, delay: 60 }, [y.id]: { data: y, delay: 5 } } });
  h.frames(2);
  h.clickHistory(0); // X（慢）
  h.clickHistory(1); // Y（快），最后点的
  await h.wait(120);
  assert.equal(h.t.state.doc.meta.song, y.fingering.song);
});

test('another tab editing the same level stops this tab from overwriting its draft', async () => {
  const s = session(), storage = new Map();
  const h = boot({ session: s, storage });
  h.frames(2);
  const doc = h.t.state.doc;
  // 另一个标签页改了第一个音符、写了草稿
  const other = boot({ session: s, storage: new Map() });
  other.frames(2);
  editSingle(other, other.t.state.doc.notes[0]);
  await other.wait(700);
  const theirs = other.storage.get(DRAFT + s.id);
  storage.set(DRAFT + s.id, theirs);
  h.fire('storage', { key: DRAFT + s.id, newValue: theirs, oldValue: null });
  const warning = h.toasts.find(x => x.text === T(h, 'draft.otherTab'));
  assert.ok(warning);

  editSingle(h, doc.notes[1]);
  await h.wait(700);
  assert.equal(storage.get(DRAFT + s.id), theirs, 'this tab does not overwrite it');

  warning.buttons[0].click(); // 载入另一页的进度
  assert.deepEqual(lanesOf(h.t.state.doc.notes[0]), lanesOf(other.t.state.doc.notes[0]));
  assert.deepEqual(lanesOf(h.t.state.doc.notes[1]), lanesOf(other.t.state.doc.notes[1]));
});

test('a full browser storage is reported once', async () => {
  // 复现：localStorage 写满时空 catch 吞掉，界面还说已自动保留
  const s = session();
  const h = boot({ session: s, quota: 600 });
  h.frames(2);
  editSingle(h, h.t.state.doc.notes[0]);
  await h.wait(700);
  editSingle(h, h.t.state.doc.notes[1]);
  await h.wait(700);
  assert.equal(h.toasts.filter(x => x.text === T(h, 'draft.storageFull')).length, 1);
});

test('only the latest drafts are kept, saved ones go first', () => {
  const storage = new Map();
  for (let i = 0; i < 40; i++) storage.set(DRAFT + 'old' + i, JSON.stringify({ signature: 'x', lanes: [], saved: i % 2 === 0, changed: 1, time: i }));
  storage.set('rhythmhint.editor.prefs', JSON.stringify({ wayBackTold: true }));
  const h = boot({ session: session(), storage });
  h.frames(2);
  const drafts = [...storage.keys()].filter(k => k.startsWith(DRAFT));
  assert.equal(drafts.length, 30);
  assert.ok([...Array(20).keys()].every(i => storage.has(DRAFT + 'old' + (2 * i + 1))), 'every unsaved draft is kept');
  assert.ok(storage.has('rhythmhint.editor.prefs'));
});

test('files over 20 MB are not opened, and read errors are shown', async () => {
  const h = boot({});
  let read = false;
  const big = { name: 'huge.json', size: 21 * 1024 * 1024, text: async () => { read = true; return '{}'; } };
  h.el('openInput').dispatch('change', { target: { files: [big], value: '' } });
  await h.wait(10);
  assert.equal(read, false);
  assert.ok(hasToast(h, 'toast.tooBig', 'huge.json', 20));

  const broken = { name: 'gone.json', size: 10, text: async () => { throw named('NotReadableError', 'gone'); } };
  h.el('openInput').dispatch('change', { target: { files: [broken], value: '' } });
  await h.wait(10);
  assert.ok(hasToast(h, 'toast.openFailed', 'gone'));
});

/** 在谱面画布上按下（坐标是画布里的像素），移动、松开在整个窗口上收。 */
function mouse(h, type, x = 0, y = 0) {
  const init = { clientX: x, clientY: y, button: 0, shiftKey: false, ctrlKey: false };
  if (type === 'mousedown') h.el('chart').dispatch('mousedown', init);
  else h.fire(type, init);
}

test('losing focus cancels an in-flight drag and its preview without moving a note', () => {
  const h = boot({ session: session() });
  const { state, view } = h.ctx.EditorApp;
  const note = state.doc.notes.find(n => n.lanes.length === 1), original = lanesOf(note);
  state.time = note.time;
  h.frames(2);
  const g = view.geom, y = view.yAt(note.time, state), at = lane => g.main.lanesX + (lane + 0.5) * g.lane;
  mouse(h, 'mousedown', at(original[0]), y);
  mouse(h, 'mousemove', at(original[0] ^ 1), y);
  assert.ok(state.preview);
  h.fire('blur');
  assert.equal(state.preview, null);
  mouse(h, 'mouseup');
  assert.deepEqual(lanesOf(note), original);
  mouse(h, 'mousedown', g.main.x + g.main.w + 4, y - 10);
  assert.ok(state.box);
  h.key('Escape');
  assert.equal(state.box, null);
});

test('a missed mouseup or focus change stops the overview and a held spacebar', () => {
  const h = boot({ session: session() });
  h.frames(2);
  const { state } = h.ctx.EditorApp;
  const start = () => h.el('minimap').dispatch('mousedown', { button: 0, clientX: 120 });
  start();
  const t = state.time;
  h.fire('mousemove', { clientX: 300, buttons: 0 });
  assert.equal(state.time, t);
  start();
  h.fire('blur');
  mouse(h, 'mousemove', 450, 80);
  assert.equal(state.time, t);
  let plays = 0;
  h.ctx.EditorApp.togglePlay = () => { plays++; };
  h.key(' ');
  h.fire('blur');
  h.keyUp(' ');
  assert.equal(plays, 0);
  h.key(' ');
  h.keyUp(' ');
  assert.equal(plays, 1);
});

test('key capture cannot rebind a key after the drawer closes or the page loses focus', () => {
  const h = boot({ session: session() });
  h.frames(2);
  const { shownLabels } = h.ctx.EditorApp, initial = [...shownLabels()];
  h.railButton('keys').click();
  h.t.capture(1);
  h.railButton('file').click();
  h.key('x');
  assert.deepEqual([...shownLabels()], initial);
  h.railButton('keys').click();
  h.t.capture(2);
  h.fire('blur');
  h.key('q');
  assert.deepEqual([...shownLabels()], initial);
});

test('time labels carry rounded milliseconds into minutes', () => {
  const { fmt } = boot({ session: session() }).ctx.EditorApp;
  assert.equal(fmt(59.9996), '1:00.000');
  assert.equal(fmt(59.9994), '0:59.999');
  assert.equal(fmt(-119.9998), '-2:00.000');
  assert.equal(fmt(-0.0003), '0:00.000');
});

test('arrow keys and next review still work with 200000 notes selected', () => {
  const h = boot({ session: session() });
  h.frames(2);
  const { state } = h.ctx.EditorApp;
  const template = state.doc.notes[0];
  state.doc.notes = Array.from({ length: 200000 }, (_, id) => ({ ...template, id, time: id / 10, auto: id === 50 }));
  for (const [key, expected] of [['ArrowUp', 199999], ['ArrowDown', 0], ['n', 50]]) {
    h.key('a', { ctrlKey: true });
    assert.equal(state.selection.size, 200000);
    h.key(key);
    assert.deepEqual([...state.selection], [expected]);
  }
});

test('an unavailable or denied clipboard gives a manual copy option', async () => {
  for (const clipboard of [undefined, { writeText: async () => { throw new Error('denied'); } }]) {
    const h = boot({ session: session() });
    h.ctx.navigator.clipboard = clipboard;
    await h.ctx.EditorApp.copy('Folder <1>');
    assert.ok(hasToast(h, 'file.copyFailed', 'Folder <1>'));
  }
});

test('a box-selected chord is dragged as a whole, a key of an unselected chord on its own', () => {
  // 复现（2026-11-20 用户截图）：框选一个双押再拖，只挪了拖住的那个键
  const h = boot({ session: session() });
  h.frames(2);
  const { state, view } = h.ctx.EditorApp;
  const id = state.doc.notes.find(n => String(lanesOf(n)) === '2,3').id;
  const lanesNow = () => lanesOf(state.doc.notes[id]);
  state.time = state.doc.notes[id].time;
  h.frames(1);
  const g = view.geom, y = view.yAt(state.time, state), at = lane => g.main.lanesX + (lane + 0.5) * g.lane;
  const drag = (from, to) => { mouse(h, 'mousedown', at(from), y); mouse(h, 'mousemove', at(to), y); mouse(h, 'mouseup'); };

  // 从谱面右边的空白处往左框到 J 轨道
  mouse(h, 'mousedown', g.main.x + g.main.w + 4, y - 10);
  mouse(h, 'mousemove', at(2), y + 10);
  mouse(h, 'mouseup');
  assert.deepEqual([...state.selection], [id]);
  drag(2, 1);
  assert.deepEqual(lanesNow(), [1, 2], 'the whole chord moves one lane left');

  state.selection = new Set();
  drag(1, 0);
  assert.deepEqual(lanesNow(), [0, 2], 'pressing on an unselected chord drags only that key');
});
