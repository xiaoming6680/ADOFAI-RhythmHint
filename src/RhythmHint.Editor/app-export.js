/* 导出跨游戏谱包。弹窗只修改这次下载的副本，保留草稿、撤销栈和原来的音乐。 */
(function (App) {
  'use strict';

  const { $, state, player } = App;
  const E = window.ChartExport, dialog = $('exportDialog');
  let source = null, fromPlayer = false, job = null;

  function status(text, kind) {
    const el = $('exportStatus');
    el.hidden = !text;
    el.textContent = text || '';
    el.classList.toggle('error', kind === 'error');
    el.classList.toggle('done', kind === 'done');
  }

  function setSource(file, currentMusic = false) {
    source = file;
    fromPlayer = currentMusic;
    const label = file ? file.name : state.t('audio.none');
    $('exportSource').textContent = label;
    $('exportSource').title = label;
    status(file ? '' : state.t('export.audioRequired'), 'error');
    setBusy(false);
  }

  function setBusy(busy) {
    for (const id of ['exportChoose', 'exportSong', 'exportArtist', 'exportCreator', 'exportShift', 'exportBpm']) $(id).disabled = busy;
    $('exportMcz').disabled = $('exportOsz').disabled = $('exportPez').disabled = busy || !source;
    $('exportPhira').disabled = $('phiraBack').disabled = $('phiraReset').disabled = $('phiraPrevious').disabled = busy;
    $('phiraPanel').inert = busy;
  }

  function open() {
    const doc = state.doc;
    if (!doc || dialog.open) return;
    if (player.playing) App.togglePlay();
    job = null;
    const meta = E.defaults(doc);
    $('exportSong').value = meta.title;
    $('exportArtist').value = meta.artist;
    $('exportCreator').value = meta.creator;
    // 与打拍声对齐。player.offset 还带有这台机器的画面校准，练习倍速也不应写进谱包。
    $('exportShift').value = String(+(player.baseOffset * 1000 + player.userOffsetMs).toFixed(4));
    $('exportBpmField').hidden = doc.beats.length >= 2 || doc.tempo.length > 0;
    $('exportBpm').value = '120';
    $('exportStats').textContent = state.t('export.stats', doc.keys, doc.notes.reduce((sum, n) => sum + n.lanes.length, 0));
    App.phira.clear();
    setSource(App.exportAudioSource(), true);
    App.cancelInput();
    dialog.showModal();
  }

  // RPE 的 Length 和 META.duration 是整段音乐时长。导出窗口里另选的歌曲不能沿用播放器的旧值。
  function durationOf(bytes) {
    const known = fromPlayer && player.hasAudio && (player.buffer?.duration || player.el?.duration);
    if (Number.isFinite(known) && known > 0) return known;
    const audio = document.createElement('audio');
    if (!audio.load) return null;
    return new Promise(resolve => {
      const url = URL.createObjectURL(new Blob([bytes]));
      const finish = () => {
        clearTimeout(timer);
        const value = audio.duration;
        audio.removeEventListener('loadedmetadata', finish);
        audio.removeEventListener('error', finish);
        audio.removeAttribute('src');
        audio.load();
        URL.revokeObjectURL(url);
        resolve(value);
      };
      const timer = setTimeout(finish, 5000);
      audio.preload = 'metadata';
      audio.addEventListener('loadedmetadata', finish);
      audio.addEventListener('error', finish);
      audio.src = url;
    });
  }

  async function save(format) {
    if (!dialog.open || job || !source) return;
    const doc = state.doc;
    const options = {
      title: $('exportSong').value, artist: $('exportArtist').value, creator: $('exportCreator').value,
      shift: $('exportShift').valueAsNumber, bpm: $('exportBpm').valueAsNumber,
    };
    const pending = job = {};
    const current = () => job === pending && dialog.open && state.doc === doc;
    setBusy(true);
    status(state.t('export.busy'));
    try {
      if (format === 'pez') {
        Object.assign(options, await App.phira.options());
        if (!current()) return;
      }
      if (source.size >= 0xffffffff) throw new E.ExportError('export.large');
      let bytes = new Uint8Array(await source.arrayBuffer());
      if (!current()) return;
      if (E.needsWav(bytes)) {
        status(state.t('export.converting'));
        let buffer;
        try { buffer = await window.EditorPlayer.decode(bytes); }
        catch { throw new E.ExportError('export.audioRequired'); }
        if (!current()) return;
        bytes = E.wave(buffer);
        options.duration = buffer.duration;
      } else if (format === 'pez' && bytes.length) {
        options.duration = await durationOf(bytes);
        if (!current()) return;
      }
      const result = E.pack(doc, format, bytes, options);
      App.download(result.blob, result.fileName);
      if (format === 'pez') App.phira.remember();
      status(state.t('export.done', result.fileName), 'done');
    } catch (e) {
      if (!current()) return;
      const message = e instanceof E.ExportError ? state.t(e.message, ...e.args) : state.t('export.failed', App.errorText(e));
      status(message, 'error');
    } finally {
      if (job === pending) { job = null; setBusy(false); }
    }
  }

  $('exportBtn').addEventListener('click', open);
  $('exportClose').addEventListener('click', () => dialog.close());
  $('exportChoose').addEventListener('click', () => $('exportAudio').click());
  $('exportAudio').addEventListener('change', e => {
    const file = e.target.files[0];
    e.target.value = '';
    if (file && dialog.open && !job) setSource(file);
  });
  $('exportMcz').addEventListener('click', () => save('mcz'));
  $('exportOsz').addEventListener('click', () => save('osz'));
  $('exportPez').addEventListener('click', () => save('pez'));
  function phiraPage(open) {
    status(source ? '' : state.t('export.audioRequired'), 'error');
    App.phira.show(open);
  }
  $('exportPhira').addEventListener('click', () => phiraPage(true));
  $('phiraBack').addEventListener('click', () => phiraPage(false));
  dialog.addEventListener('cancel', e => {
    if (!$('phiraPanel').hidden && !job) { e.preventDefault(); phiraPage(false); }
  });
  $('phiraPanel').addEventListener('click', e => {
    if (source && !job && (e.target.dataset.preset || e.target.closest('#phiraClearCover'))) status('');
  });
  App.phira.changed = () => { if (source && !job) status(''); };
  $('phiraPanel').addEventListener('input', App.phira.changed);
  for (const id of ['phiraReset', 'phiraPrevious']) $(id).addEventListener('click', () => { if (source) status(''); });
  dialog.addEventListener('close', () => { if (!dialog.open) { job = null; source = null; App.phira.clear(); } });
  dialog.addEventListener('keydown', e => {
    e.stopPropagation();
    if ((e.ctrlKey || e.metaKey) && /^[so]$/i.test(e.key)) e.preventDefault();
  });
  dialog.addEventListener('keyup', e => e.stopPropagation());
})(window.EditorApp);
