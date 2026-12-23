/* 网页曲库。游戏导出的会话仍由 app-draft 载入，普通手序仍走 app-open 的校验、草稿和保存逻辑。 */
(function (App) {
  'use strict';
  const { M, $, esc, state, readJson, errorText } = App;
  const S = window.RhythmSongs, dialog = $('songsDialog');
  const sources = { session: 'songs.session', local: 'songs.local', saved: 'songs.saved',
    native: 'songs.native', draft: 'songs.draft', level: 'songs.native' };
  const cache = new Map();
  const recordIds = new WeakMap();
  const bindingKey = id => 'rhythmhint.editor.catalog.' + id;
  let entries = [], groups = [], selected = '', version = '', busy = false, opening = 0;
  const sourceName = row => state.t(row.item?.offline ? 'songs.offline' : sources[row.type]);
  const when = ms => ms ? new Date(ms).toLocaleString(state.t.language, { year: 'numeric', month: '2-digit',
    day: '2-digit', hour: '2-digit', minute: '2-digit', hour12: false }) : '';
  function notice(message) {
    $('songNotice').textContent = message;
    $('songNotice').hidden = !message;
  }

  // 只把用户明确打开过的手序存入当前浏览器。文件正文和目录分开，浏览曲库无需反复读整张谱。
  function storage(write, run) {
    return new Promise((resolve, reject) => {
      const req = indexedDB.open('rhythmhint-song-library', 1);
      req.onupgradeneeded = () => {
        req.result.createObjectStore('list');
        req.result.createObjectStore('text');
      };
      req.onerror = () => reject(req.error);
      req.onsuccess = () => {
        const db = req.result;
        try {
          const tx = db.transaction(['list', 'text'], write ? 'readwrite' : 'readonly');
          const result = run(tx.objectStore('list'), tx.objectStore('text'));
          tx.oncomplete = () => resolve(result?.result);
          tx.onabort = () => reject(tx.error);
        } catch (e) { reject(e); }
        finally { db.close(); }
      };
    });
  }
  const canStore = () => typeof indexedDB !== 'undefined' && typeof IDBKeyRange !== 'undefined';
  async function rememberSong(text, name, path = '', saved = false) {
    const d = M.fromFileText(text, []);
    const draftId = M.fileDraftId(d);
    const id = (saved ? 'save.' + d.signature + '.' + d.keys : draftId) + '.' + M.hashText(path || name);
    const info = { id, draftId, fileName: name, path, time: Date.now(), keys: d.keys, notes: d.notes.length,
      song: d.meta.song, artist: d.meta.artist, charter: d.meta.charter, charts: d.meta.charts };
    // 隐私模式/磁盘已满仍能在本页重开，提示持久化失败，绝不影响正常保存。
    cache.set(id, { info, text });
    try {
      if (!canStore()) return false;
      await storage(true, (list, files) => { list.put(info, id); files.put(text, id); });
      if (cache.get(id)?.info === info) cache.delete(id);
      return true;
    } catch (e) {
      console.warn('RhythmHint: cannot store a local library copy', e);
      return false;
    }
  }
  function recordSong(...args) {
    rememberSong(...args).then(ok => {
      if (!ok && canStore()) App.toast(state.t('songs.temporary'), 'warn');
    }).catch(e => console.warn('RhythmHint: cannot index the file', e));
  }
  function drafts() {
    const result = [];
    try {
      for (let i = 0; i < localStorage.length; i++) {
        const key = localStorage.key(i);
        if (!key?.startsWith(App.DRAFT_PREFIX)) continue;
        const d = readJson(key);
        if (!Array.isArray(d?.lanes)) continue;
        result.push({ key: key.slice(App.DRAFT_PREFIX.length), saved: d.saved === true, time: d.time,
          fileName: d.fileName, notes: d.lanes.length, keys: d.keys });
      }
    } catch { /* 浏览器禁止本地存储时仍显示 Mod 写出的曲库。 */ }
    return result;
  }

  function directory() {
    try {
      const url = new URL(document.baseURI || location.href);
      if (url.protocol !== 'file:') return '';
      return decodeURIComponent(url.pathname).replace(/^\/([A-Za-z]:)/, '$1').replace(/[^/]*$/, '');
    } catch { return ''; }
  }
  async function refresh() {
    const stamp = ++opening;
    let local = [];
    if (canStore()) {
      try { local = await storage(false, list => list.getAll()); }
      catch { notice(state.t('songs.temporary')); }
    }
    if (!dialog.open || stamp !== opening) return;
    const files = new Map(local.map(row => [row.id, row]));
    for (const [id, value] of cache) files.set(id, value.info);
    const catalog = window.RHYTHMHINT_LIBRARY;
    const details = (Array.isArray(catalog?.files) ? catalog.files : [])
      .filter(file => S.fileId(file?.id)).map(file => readJson(bindingKey(file.id))).filter(Boolean);
    entries = S.collect({ recent: App.recent, session: App.session,
      catalogs: [catalog, window.RHYTHMHINT_IMPORTS, { format: S.FORMAT, details }], local: [...files.values()],
      drafts: drafts(), directory: directory() });
    for (const row of entries) {
      if (/^[a-z]:\//i.test(row.cache)) row.cache = row.cache.replace(/\//g, '\\');
    }
    renderSongs();
  }

  function renderSongs() {
    if (!dialog.open) return;
    groups = S.groups(entries, $('songSearch').value, $('songKeys').value, $('songSource').value);
    if (!groups.some(group => group.id === selected)) selected = groups[0]?.id || '';
    const count = groups.reduce((sum, group) => sum + group.rows.length, 0);
    $('songCount').textContent = state.t('songs.count', groups.length, count);
    $('songList').innerHTML = groups.map((group, i) => {
      const keys = [...new Set(group.rows.map(row => row.keys).filter(Boolean))].sort((a, b) => a - b);
      const extra = group.rows.some(row => row.unsaved) ? '<i class="song-draft" title="' + esc(state.t('top.unsaved')) + '"></i>' : '';
      const sub = group.artist || group.rows[0].levelPath || sourceName(group.rows[0]);
      return '<button type="button" class="song-row" data-song="' + i + '" aria-pressed="' + (group.id === selected) + '">'
        + '<span class="song-row-title"><b>' + esc(group.title) + '</b>' + extra + '</span>'
        + '<span class="song-badges">' + keys.map(k => '<small>' + k + 'K</small>').join('') + '</span>'
        + '<span class="song-row-sub">' + esc(sub) + '</span><time>' + esc(when(group.time)) + '</time></button>';
    }).join('');
    const empty = !groups.length;
    $('songEmpty').hidden = !empty;
    $('songEmpty').textContent = state.t(entries.length ? 'songs.noResult' : 'songs.empty');
    $('songList').hidden = $('songDetails').hidden = empty;
    showDetails();
  }

  const selectedGroup = () => groups.find(group => group.id === selected);
  const selectedRow = () => selectedGroup()?.rows.find(row => row.uid === version);
  function canOpen(row) {
    return row && (row.type !== 'level' || !!row.item) && (row.type !== 'draft' || !!row.base);
  }
  function showDetails() {
    const group = selectedGroup();
    if (!group) { $('songOpen').disabled = true; return; }
    const row = selectedRow() || group.rows.find(canOpen) || group.rows[0];
    version = row.uid;
    $('songTitle').textContent = row.title;
    $('songArtist').textContent = [row.artist, row.charter].filter(Boolean).join('  ·  ');
    $('songDate').textContent = when(row.time);
    $('songKicker').textContent = [row.keys && row.keys + 'K', sourceName(row),
      row.notes && state.t('songs.notes', row.notes)].filter(Boolean).join('   /   ');
    $('songVersions').innerHTML = group.rows.map((r, i) => {
      const title = [r.note, r.fileName, when(r.time)].filter(Boolean).join(' · ');
      const duplicate = group.rows.some(x => x !== r && x.type === r.type && x.fileName === r.fileName && x.keys === r.keys && x.note === r.note);
      const label = duplicate && r.time ? when(r.time) + ' · ' + (r.note || r.fileName) : r.note || r.fileName || when(r.time);
      return '<button data-edition="' + i + '" title="' + esc(title) + '" aria-pressed="' + (r.uid === version) + '">'
        + '<b>' + (r.keys ? r.keys + 'K · ' : '') + esc(sourceName(r)) + (r.unsaved ? ' *' : '') + '</b>'
        + '<span>' + esc(label) + '</span></button>';
    }).join('');
    const locations = [];
    if (row.levelPath) locations.push([/[\\/]/.test(row.levelPath) ? 'songs.levelPath' : 'songs.builtin', row.levelPath]);
    if (row.path) locations.push([/^(?:[a-z]:[\\/]|[\\/])/i.test(row.path) ? 'songs.filePath' : 'songs.relative', row.path]);
    else if (row.fileName && row.type !== 'session') locations.push(['songs.fileName', row.fileName]);
    for (const path of row.matches || []) locations.push(['songs.matched', path]);
    if (row.cache && (!row.path || row.type === 'session')) locations.push(['songs.cache', row.cache]);
    $('songPaths').innerHTML = locations.map(([label, path]) => '<div class="song-location"><div class="song-section">' + esc(state.t(label))
      + '</div><code dir="auto">' + esc(path) + '</code><button class="icon-btn small" data-copy-path title="' + esc(state.t('songs.copy'))
      + '" aria-label="' + esc(state.t('songs.copy')) + '"><svg><use href="#i-copy"/></svg></button></div>').join('');
    $('songHint').textContent = !canOpen(row) ? state.t(row.type === 'draft' ? 'songs.onlyDraft' : 'songs.onlyLevel')
      : row.item?.offline ? state.t('songs.generated')
      : row.companion?.offline ? state.t('songs.previewTrack')
      : row.type === 'local' && !row.levelPath ? state.t('songs.browserPath')
      : !row.levelPath && !row.matches?.length ? state.t('songs.unknown') : '';
    $('songOpenText').textContent = state.t(row.item?.offline && !row.draft ? 'songs.openPreview' : 'songs.open');
    $('songOpen').disabled = busy || !canOpen(row);
  }

  // 仅信任索引中的固定格式哈希。手序文本继续用与手动导入相同的 JSON 校验。
  function loadText(row) {
    if (row.type === 'local') {
      const current = cache.get(row.id);
      return current ? Promise.resolve(current.text) : storage(false, (_, files) => files.get(row.id));
    }
    if (!S.fileId(row.id)) throw new Error(state.t('history.missing'));
    return new Promise((resolve, reject) => {
      const table = window.RHYTHMHINT_CHARTS ||= Object.create(null);
      const tag = document.createElement('script');
      tag.src = 'catalog/' + row.id + '.js?v=' + Date.now();
      tag.onload = tag.onerror = () => {
        tag.remove();
        const text = table[row.id];
        delete table[row.id];
        if (typeof text === 'string') resolve(text);
        else reject(new Error(state.t('history.missing')));
      };
      document.head.appendChild(tag);
    });
  }
  function close() {
    opening++;
    window.EditorDropdown.close(false);
    if (typeof dialog.close === 'function') dialog.close();
    else dialog.open = false;
    if (window.location?.hash === '#library') {
      try { window.history?.replaceState(null, '', window.location.href.split('#')[0]); } catch { /* file: 可能禁止替换地址。 */ }
    }
  }
  function locked(on) {
    busy = on;
    $('songOpen').disabled = on || !canOpen(selectedRow());
    $('songImport').disabled = on;
    $('songsClose').disabled = on;
  }
  // 先核对载入的会话与索引，再替换当前文档。
  async function openSource(source, keys, seq) {
    const id = S.recordId(source);
    if (source.item) {
      const s = source.item.id === App.session?.id && !source.item.offline ? App.session : await App.loadRecent(source.item);
      if (seq !== App.openSeq) return;
      if (!M.sessionVariants(s).some(v => v.keys === keys)) throw new Error(state.t('songs.onlyDraft'));
      const doc = App.openSession(s, keys);
      if (id) recordIds.set(doc, id);
      return doc;
    }
    const text = await loadText(source);
    if (seq !== App.openSeq) return;
    if (typeof text !== 'string') throw new Error(state.t('history.missing'));
    let context;
    if (source.type === 'native') {
      context = JSON.parse(text);
      if (context?.format !== M.SESSION_FORMAT || context.levelPath !== source.levelPath) throw new Error(state.t('history.missing'));
      if (context.audio && !context.audio.file) App.useOriginalAudio(context);
    } else if (source.companion) {
      // 预览缺失时仍打开原始手序。模型会再次核对砖号、时间和长按。
      context = await App.loadRecent(source.companion).catch(() => null);
      if (seq !== App.openSeq) return;
    }
    const opened = source.type === 'native'
      ? App.openFileDoc(() => M.fromNativeSession(context, App.session), source.fileName)
      : await App.openFromText(text, source.fileName, { context });
    if (!opened) return;
    if (id) recordIds.set(opened, id);
    if (S.fileId(source.id) && opened.draftKey?.startsWith(App.DRAFT_PREFIX)) {
      // 记住打开时的浏览器草稿键，游戏里的同名文件更新后不可重用旧映射。
      App.writeText(bindingKey(source.id), JSON.stringify({ id: source.id, time: source.fileTime, path: source.path,
        chart: source.chart, companion: source.companion?.id, draftId: opened.draftKey.slice(App.DRAFT_PREFIX.length) }));
    }
    return opened;
  }
  async function openSelected() {
    const row = selectedRow();
    if (busy || !canOpen(row)) return;
    locked(true);
    notice('');
    const source = row.base || row;
    try {
      if (state.doc && row.draft && state.doc.draftKey === App.DRAFT_PREFIX + row.draft) { close(); return; }
      if (!row.draft && ((source.item && state.gameSession?.id === source.item.id && state.doc?.keys === row.keys)
        || (recordIds.has(state.doc) && recordIds.get(state.doc) === S.recordId(source)))) { close(); return; }
      if (!await openSource(source, row.keys, ++App.openSeq)) return;
      close();
      if (App.openPanel === 'history') App.togglePanel('history');
    } catch (e) { notice(state.t('toast.openFailed', errorText(e))); }
    finally { locked(false); }
  }

  function select(i, focus) {
    const group = groups[i];
    if (!group || busy) return;
    selected = group.id;
    version = '';
    notice('');
    for (const button of $('songList').querySelectorAll('button[data-song]')) {
      const on = Number(button.dataset.song) === i;
      button.setAttribute('aria-pressed', String(on));
      if (on && focus) { button.focus(); button.scrollIntoView?.({ block: 'nearest' }); }
    }
    $('songBody').scrollTop = 0;
    showDetails();
  }
  function clearFilters() {
    $('songSearch').value = $('songKeys').value = $('songSource').value = '';
    window.EditorDropdown.syncAll();
    $('songList').scrollTop = $('songBody').scrollTop = 0;
  }
  function showSongs() {
    if (dialog.open || busy) return;
    App.cancelInput();
    if (App.player.playing) App.togglePlay();
    if (state.doc && !App.flushDraft()) return;
    App.openSeq++; // 之前点的历史或手序文件可能还在读取，不能在曲库背后替换当前编辑。
    if (typeof dialog.showModal === 'function') dialog.showModal();
    else dialog.open = true;
    notice('');
    clearFilters();
    $('songSearch').focus();
    refresh().catch(e => notice(errorText(e)));
  }

  $('songsBtn').addEventListener('click', showSongs);
  $('songsHistory').addEventListener('click', showSongs);
  $('songsClose').addEventListener('click', close);
  $('songSearch').addEventListener('input', renderSongs);
  $('songSource').addEventListener('change', renderSongs);
  $('songKeys').addEventListener('change', renderSongs);
  $('songOpen').addEventListener('click', openSelected);
  $('songList').addEventListener('click', e => select(Number(e.target.closest('[data-song]')?.dataset.song)));
  $('songList').addEventListener('dblclick', e => {
    const i = Number(e.target.closest('[data-song]')?.dataset.song);
    if (groups[i]?.id === selected) openSelected();
  });
  $('songVersions').addEventListener('click', e => {
    const i = Number(e.target.closest('[data-edition]')?.dataset.edition);
    const row = selectedGroup()?.rows[i];
    if (row && !busy) { version = row.uid; notice(''); showDetails(); $('songVersions').querySelector('[data-edition="' + i + '"]')?.focus(); }
  });
  $('songPaths').addEventListener('click', async e => {
    const button = e.target.closest('[data-copy-path]');
    if (!button) return;
    const code = button.parentElement.querySelector('code');
    try { await navigator.clipboard.writeText(code.textContent); notice(state.t('file.copied')); }
    catch {
      const range = document.createRange();
      range.selectNodeContents(code);
      const selection = window.getSelection();
      selection.removeAllRanges();
      selection.addRange(range);
      notice(state.t('songs.manualCopy'));
    }
  });
  dialog.addEventListener('cancel', e => { e.preventDefault(); if (!busy) close(); });
  dialog.addEventListener('keydown', e => {
    if (e.isComposing || busy || !(e.target === $('songSearch') || e.target.closest('[data-song]'))) return;
    if (e.key === 'Enter') { e.preventDefault(); openSelected(); }
    else if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
      e.preventDefault();
      const i = groups.findIndex(g => g.id === selected);
      select(e.target === $('songSearch') ? Math.max(i, 0) : i + (e.key === 'ArrowDown' ? 1 : -1), true);
    }
  });
  $('songImport').addEventListener('click', () => $('songFiles').click());
  $('songFiles').addEventListener('change', async e => {
    const files = Array.from(e.target.files || []);
    e.target.value = '';
    await importSongs(files);
  });
  async function importSongs(files) {
    if (!files.length || busy) return;
    if (!dialog.open) showSongs();
    if (!dialog.open) return;
    locked(true);
    let failed = 0, temporary = false;
    try {
      for (const file of files) {
        if (file.size > M.MAX_FILE_BYTES) { failed++; continue; }
        try {
          const ok = await rememberSong(await file.text(), file.name, file.webkitRelativePath || '');
          temporary ||= !ok;
        } catch { failed++; }
      }
      selected = version = '';
      clearFilters();
      await refresh();
      notice(state.t('songs.importResult', files.length - failed, failed) + (temporary ? ' ' + state.t('songs.temporary') : ''));
    } catch (e) { notice(errorText(e)); }
    finally { locked(false); }
  }

  Object.assign(App, { showSongs, importSongs, renderSongs, rememberSong: recordSong });
})(window.EditorApp);
