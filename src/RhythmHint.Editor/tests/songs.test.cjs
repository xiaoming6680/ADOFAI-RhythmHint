const { test } = require('node:test');
const assert = require('node:assert/strict');
const S = require('../songs.js');
const M = require('../model.js');
const { boot, session, recentOf, otherLevel, editSingle, allLanes, T, fakeFile, fakeDir, fakeIndexedDb } = require('./app-harness.cjs');

const id = '0123456789abcdef0123456789abcdef';
const chart = session().id;
const catalog = data => ({ format: S.FORMAT, ...data });
const entry = (props = {}) => ({ id, keys: 4, song: 'Sample Song', charts: [chart],
  fileName: 'Sample.json', path: 'C:\\Game\\Fingerings\\Sample.json', time: 1200, ...props });
const recent = s => M.parseRecent(recentOf(s));

test('groups by chart across keys, never by title, and searches artist, file paths and key count', () => {
  const current = session();
  const other = otherLevel('10-abcdef', 5);
  other.fingering.song = current.fingering.song;
  const rows = S.collect({ session: current, recent: [...recent(other), ...recent(current)],
    catalogs: [catalog({ files: [entry({ keys: 6, artist: 'Some Artist' })] })] });
  assert.equal(rows.length, 3);
  assert.equal(S.groups(rows).length, 2);
  assert.equal(S.groups(rows, 'GAME/fingerings SOMe').length, 1);
  assert.equal(S.groups(rows, 'sample', '6', 'saved')[0].rows[0].id, id);
  assert.equal(S.groups(rows, '', '8').length, 0);
  assert.equal(S.groups(rows, 'sample', '', 'session').length, 2);
  assert.equal(S.groups(rows, '', '', 'local').length, 0);
});

test('ignores malformed names and unrelated catalogs, including previews without an actual native editor record', () => {
  const previews = recentOf(session());
  Object.assign(previews.items[0], { offline: true, levelPath: 'D:/x.adofai' });
  const archive = catalog({ previews, links: [{ chart, levelPath: 'D:/y.adofai' }], files: [entry({ id: '../data' }), null] });
  const bad = [{ id: '1-a', session: '../1-a.js' }, { id: 'folder', session: 'folder.js' }];
  assert.deepEqual(S.collect({ recent: bad, catalogs: [archive, { files: [entry()] }] }), []);
  const rows = S.collect({ catalogs: [archive, catalog({ levels: [{ levelPath: 'D:\\X.adofai', time: 7 }, { levelPath: 'Z.adofai' }] })] });
  assert.equal(rows.length, 2);
  assert.equal(rows[0].item.offline, true);
  assert.equal(rows[0].item.restored, true);
  assert.equal(rows[1].item, undefined);
  assert.equal(M.librarySessions(null, archive).length, 0);
});

test('archived native levels survive the recent list rolling over, without duplicating live entries', () => {
  const previews = recentOf(session());
  const levelPath = 'D:\\Levels\\Old.adofai';
  Object.assign(previews.items[0], { levelPath, offline: true });
  const archive = catalog({ levels: [{ levelPath, song: 'Old', time: 7 }], previews });
  const live = catalog({ levels: [{ levelPath: 'D:/Levels/old.adofai', song: 'New', time: 9 }] });
  const entry = S.collect({ catalogs: [live, archive] });
  assert.equal(entry.length, 1);
  assert.equal(entry[0].title, 'New');
  assert.equal(entry[0].item.offline, true);
  const previous = S.collect({ catalogs: [catalog({ levels: [] }), archive] });
  assert.equal(previous.length, 1);
  assert.equal(previous[0].title, 'Old');
  assert.equal(previous[0].item.id, entry[0].item.id);
  assert.equal(S.recordId(previous[0]), S.recordId(entry[0]));
});

test('keeps real, inferred and unknown paths distinct, including multiple matching old charts', () => {
  const a = 'C:\\Levels\\Test.adofai', b = 'C:\\Other\\Test.adofai';
  const links = [{ chart, levelPath: a, matched: true }, { chart, levelPath: b, matched: true }];
  const build = links => S.collect({ recent: recent(session()), catalogs: [catalog({ links })] })[0];
  const row = build(links);
  assert.deepEqual(row.matches, [a, b]);
  assert.equal(row.levelPath, '');
  assert.equal(build([{ chart, levelPath: a }]).levelPath, a);
  assert.equal(build([{ chart, levelPath: a }, { chart, levelPath: b }]).levelPath, '');
  const saved = S.collect({ catalogs: [catalog({ files: [entry()], details: [{ id, path: entry().path, draftId: 'file-A', time: 1100 }] })] });
  assert.equal(saved[0].draftId, '');
});

test('drafts keep separate versions, use the original keyboard and never become fake sessions', () => {
  const drafts = [
    { key: chart, time: 40, saved: true },
    { key: chart + '-6k', time: 8 }, { key: 'gone', fileName: 'missing.json', keys: 8, time: 9 },
  ];
  const rows = S.collect({ recent: recent(session()), drafts });
  assert.equal(rows.length, 3);
  assert.equal(S.groups(rows, '', '4', 'draft')[0].rows[0].keys, 4);
  assert.equal(S.groups(rows, '', '6', 'draft')[0].rows[0].base.item.id, chart);
  assert.equal(S.groups(rows, 'missing')[0].rows[0].base, undefined);
  assert.equal(rows.find(row => row.type === 'session').unsaved, false);
});

test('browsing the library does not prune drafts, and a full list alone never discards unsaved edits', () => {
  const storage = new Map(), prefix = 'rhythmhint.editor.draft.';
  for (let i = 0; i < 44; i++) storage.set(prefix + 'old' + i, JSON.stringify({
    lanes: [[1]], saved: i >= 36, time: i + 1, fileName: 'edit-' + i + '.json',
  }));
  const before = [...storage.entries()];
  boot({ storage, session: session(), hash: '#library' });
  for (const [key, raw] of before) assert.equal(storage.get(key), raw);
  boot({ storage, session: session() });
  for (const [key, raw] of before.slice(0, 36)) assert.equal(storage.get(key), raw);
});

test('library startup leaves current session untouched, opens archived sessions with original audio', async () => {
  const old = otherLevel('13-aa', 3);
  old.audio = { file: 'recent/expired.ogg', script: 'recent/expired.ogg.js' };
  old.originalAudio = 'file:///D:/Songs/music.ogg';
  const current = session();
  const metadata = catalog({ sessions: recentOf(old, current) });
  const h = boot({ session: current, hash: '#library', recent: recentOf(current), imports: metadata,
    sessions: { [old.id]: { data: old } } });
  const app = h.ctx.EditorApp;
  assert.equal(app.recent.length, 2);
  assert.equal(h.el('songsDialog').open, true);
  assert.ok(!app.state.doc);
  h.el('songSearch').value = old.id;
  h.el('songSearch').dispatch('input');
  h.el('songOpen').click();
  await h.until(() => !h.el('songsDialog').open, 'archived session');
  assert.equal(app.state.doc.sessionId, old.id);
  assert.equal(app.state.doc.audio.file, old.originalAudio);
});

test('a recorded offline preview restores its original audio, timing and track without loading an expired script', async () => {
  const s = session(), previews = recentOf(s);
  s.audio = { file: 'recent/old.ogg', script: 'recent/old.ogg.js', offset: -0.126 };
  Object.assign(previews.items[0], { levelPath: s.levelPath, offline: true });
  const h = boot({ hash: '#library', catalog: catalog({ levels: [{ levelPath: s.levelPath }] }),
    imports: catalog({ previews }), sessions: { [s.id]: { data: s } } });
  assert.equal(h.el('songOpenText').textContent, T(h, 'songs.openPreview'));
  h.el('songOpen').click();
  await h.until(() => !h.el('songsDialog').open);
  const doc = h.t.state.doc;
  assert.equal(doc.audio.file, s.originalAudio);
  assert.equal(doc.audio.script, '');
  assert.equal(doc.audio.offset, -0.126);
  assert.equal(doc.path.length, s.path.length);
  assert.equal(doc.beats.length, s.beats.length);
});

test('opening a file immediately after an edit keeps the first song in drafts', async () => {
  const s = session(), h = boot({ session: s });
  const doc = h.t.state.doc;
  editSingle(h, doc.notes[0]);
  const edited = allLanes(doc);
  h.openFile('next.json', JSON.stringify(otherLevel('10-aa', 2).fingering));
  await h.until(() => h.t.state.doc.fileName === 'next.json');
  h.el('songsBtn').click();
  h.el('songSource').value = 'draft';
  h.el('songSource').dispatch('change');
  assert.equal(h.el('songList').querySelectorAll('[data-song]').length, 1);
  h.el('songOpen').click();
  await h.until(() => !h.el('songsDialog').open);
  assert.equal(h.t.state.doc.sessionId, s.id);
  assert.deepEqual(allLanes(h.t.state.doc), edited);
});

test('opening the library invalidates a pending file read, and dropping multiple files leaves active edits intact', async () => {
  const s = session(), h = boot({ session: s });
  const doc = h.t.state.doc;
  editSingle(h, doc.notes[0]);
  let done;
  const slow = { size: 123, name: 'slow.json', text: () => new Promise(resolve => { done = resolve; }) };
  h.el('openInput').dispatch('change', { target: { files: [slow], value: '' } });
  const text = JSON.stringify(otherLevel('10-aa', 2).fingering);
  h.fire('drop', { preventDefault() {}, dataTransfer: { files: [fakeFile('new.json', text), fakeFile('bad.json', 'wrong')] } });
  done(text);
  await h.until(() => h.el('songNotice').textContent);
  assert.equal(h.el('songsDialog').open, true);
  assert.equal(h.t.state.doc, doc);
  assert.ok(h.t.state.history.dirty);
  assert.ok(h.el('songNotice').textContent.includes(T(h, 'songs.importResult', 1, 1)));
});

test('an unsaved edit still blocks switching after a failed autosave until storage works or the user agrees', () => {
  const h = boot({ session: session(), quota: 600 });
  const doc = h.t.state.doc;
  editSingle(h, doc.notes[0]);
  assert.equal(h.ctx.EditorApp.writeDraft(), false);
  h.ctx.confirm = () => false;
  h.el('songsBtn').click();
  assert.ok(!h.el('songsDialog').open);
  assert.equal(h.t.state.doc, doc);
  assert.equal(h.t.state.history.dirty, true);
  h.setQuota(Infinity);
  h.el('songsBtn').click();
  assert.equal(h.el('songsDialog').open, true);
  assert.deepEqual(JSON.parse(h.storage.get(doc.draftKey)).lanes, allLanes(doc));
});

test('native session copies reopen like independent hand files with path, tempo, track and their own drafts', async () => {
  const s = session();
  const saved = entry({ native: true, levelPath: s.levelPath, path: '' });
  const config = { catalog: catalog({ files: [saved] }), chartFiles: { [id]: JSON.stringify(s) }, hash: '#library' };
  const h = boot(config);
  assert.equal(h.el('songPaths').querySelector('code').textContent, s.levelPath);
  h.el('songOpen').click();
  await h.until(() => !h.el('songsDialog').open);
  const doc = h.t.state.doc;
  assert.equal(doc.keys, 4);
  assert.ok(!doc.fromGame);
  assert.equal(doc.path.length, s.path.length);
  assert.equal(doc.beats.length, s.beats.length);
  assert.ok(doc.draftKey.endsWith(M.fileDraftId(doc)));
  editSingle(h, doc.notes[0]);
  h.el('songsBtn').click();
  const edited = allLanes(doc);
  const h2 = boot({ ...config, storage: h.storage });
  h2.el('songSource').value = 'draft';
  h2.el('songSource').dispatch('change');
  assert.equal(h2.el('songOpen').disabled, false);
  h2.el('songOpen').click();
  await h2.until(() => !h2.el('songsDialog').open);
  assert.deepEqual(allLanes(h2.t.state.doc), edited);
});

test('in-game repairs keep their warning and save separately, including from an existing numbered copy', async () => {
  const s = session(), dir = fakeDir('Fingerings');
  const saved = entry({ native: true, levelPath: s.levelPath, fileName: s.fileName, path: '' });
  const original = JSON.stringify(s.fingering), second = M.numberedFileName(s.fileName, 2);
  dir.files.set(s.fileName, original);
  dir.files.set(second, original);
  const h = boot({ hash: '#library', catalog: catalog({ files: [saved] }), chartFiles: { [id]: JSON.stringify(s) },
    idb: fakeIndexedDb(new Map([['fingerings', dir]])), picks: [] });
  h.el('songOpen').click();
  await h.until(() => !h.el('songsDialog').open);
  const doc = h.t.state.doc;
  assert.equal(M.repairInfo(doc)?.matched, 15);
  assert.equal(doc.notes.at(-1).auto, true);
  h.el('saveBtn').click();
  await h.confirmName();
  await h.until(() => dir.files.has(M.numberedFileName(s.fileName, 3)));
  assert.equal(dir.files.get(s.fileName), original);
  assert.equal(dir.files.get(second), original);
  assert.equal(M.repairInfo(doc), null);
});

test('normal files and finished in-game copies never inherit a repair flag from another session', async () => {
  const live = session(), s = session();
  live.saveStartIn = 'documents';
  s.fromAuto = [];
  const saved = entry({ native: true, levelPath: s.levelPath, fileName: s.fileName, path: '' });
  const h = boot({ session: live, hash: '#library', catalog: catalog({ files: [saved] }), chartFiles: { [id]: JSON.stringify(s) } });
  h.el('songSource').value = 'native';
  h.el('songSource').dispatch('change');
  h.el('songOpen').click();
  await h.until(() => !h.el('songsDialog').open);
  assert.equal(h.t.state.doc.saveStartIn, 'documents');
  assert.equal(M.repairInfo(h.t.state.doc), null);
  assert.equal(h.t.state.doc.usedFile, '');
  await h.ctx.EditorApp.openFromText(JSON.stringify(s.fingering), s.fileName);
  assert.equal(M.repairInfo(h.t.state.doc), null);
  assert.equal(h.t.state.doc.usedFile, '');
});

test('typing the source name after saving a repaired copy keeps the unmodified original', async () => {
  const s = session(), dir = fakeDir('Fingerings');
  const original = JSON.stringify(s.fingering), second = M.numberedFileName(s.fileName, 2);
  dir.files.set(s.fileName, original);
  const h = boot({ session: s, idb: fakeIndexedDb(new Map([['fingerings', dir]])), picks: [] });
  const doc = h.t.state.doc;
  assert.ok(M.repairInfo(doc));
  h.el('saveBtn').click();
  await h.confirmName();
  assert.equal(doc.fileName, second);
  doc.meta.comment = 'more edits';
  h.el('saveBtn').click();
  await h.until(() => !h.el('modal').hidden);
  h.el('modalName').value = s.fileName;
  await h.confirmName();
  assert.equal(doc.fileName, second);
  assert.equal(dir.files.get(s.fileName), original);
  assert.equal(JSON.parse(dir.files.get(second)).comment, 'more edits');
});

test('missing scripts and mismatched session IDs keep active edits and display an error', async () => {
  const s = session();
  const h = boot({ session: s, catalog: catalog({ files: [entry()] }) });
  const active = h.t.state.doc;
  assert.ok(active);
  h.el('songsBtn').click();
  h.el('songSource').value = 'saved';
  h.el('songSource').dispatch('change');
  h.el('songOpen').click();
  await h.until(() => h.el('songNotice').textContent);
  assert.equal(h.el('songsDialog').open, true);
  assert.equal(h.t.state.doc, active);
  const old = otherLevel('10-aa', 2);
  const broken = boot({ session: s, hash: '#library', recent: recentOf(old), sessions: { [old.id]: { data: s } } });
  broken.el('songOpen').click();
  await broken.until(() => broken.el('songNotice').textContent);
  assert.ok(!broken.t.state.doc);
});

test('explicit batch import validates files and works in memory when storage is unavailable', async () => {
  const h = boot({ hash: '#library' });
  assert.equal(h.el('songEmpty').hidden, false);
  const text = JSON.stringify(session().fingering);
  h.el('songFiles').dispatch('change', { target: { files: [fakeFile('ok.json', text), fakeFile('bad.json', 'wrong')], value: '' } });
  await h.until(() => h.el('songNotice').textContent);
  assert.ok(h.el('songNotice').textContent.includes(T(h, 'songs.importResult', 1, 1)));
  assert.equal(h.el('songList').querySelectorAll('[data-song]').length, 1);
  h.el('songOpen').click();
  await h.until(() => !h.el('songsDialog').open);
  assert.equal(h.t.state.doc.fileName, 'ok.json');
});
