/* 保存：存进游戏的手序文件夹（选文件夹、权限，句柄记在 IndexedDB）、同名文件另起名字、下载、确认框。 */
(function (App) {
  'use strict';

  const { M, $, state, errorText, copy } = App;

  // 只更新这次保存的结果，保留草稿恢复、检查补键等需要操作的提示。
  let lastNotice;
  function toast(...args) {
    if (lastNotice) lastNotice();
    lastNotice = App.toast(...args);
  }

  // ---------- 保存 ----------
  const DB_NAME = 'rhythmhint-editor', STORE = 'handles';
  function idb(mode, fn) {
    return new Promise((resolve, reject) => {
      const open = indexedDB.open(DB_NAME, 1);
      let blocked = false;
      open.onblocked = () => {
        blocked = true;
        reject(new Error('Folder database blocked'));
      };
      open.onupgradeneeded = () => open.result.createObjectStore(STORE);
      open.onerror = () => reject(open.error);
      open.onsuccess = () => {
        const db = open.result;
        // 已回退到手选文件夹时，迟来的旧请求不能再写回旧位置。
        if (blocked) { db.close(); return; }
        try {
          const tx = db.transaction(STORE, mode);
          const req = fn(tx.objectStore(STORE));
          tx.oncomplete = () => { db.close(); resolve(req && req.result); };
          tx.onerror = tx.onabort = () => { db.close(); reject(tx.error); };
        } catch (e) {
          db.close();
          reject(e);
        }
      };
    });
  }
  // 游戏的手序文件夹和文档里的中转文件夹各记一个：游戏换了位置、换成中转文件夹时不会存到旧的地方
  const folderKey = () => (state.doc && state.doc.saveStartIn ? 'fingerings-inbox' : 'fingerings');
  // 读写不了 IndexedDB（隐私模式等）：当作没记住，每次保存问一次
  const getFolder = () => idb('readonly', s => s.get(folderKey())).catch(e => { console.warn('RhythmHint: cannot read the folder', e); return null; });
  const putFolder = handle => idb('readwrite', s => s.put(handle, folderKey())).catch(e => console.warn('RhythmHint: cannot remember the folder', e));
  const forgetFolder = () => idb('readwrite', s => s.delete(folderKey())).catch(e => console.warn('RhythmHint: cannot forget the folder', e));

  function validateName() {
    const input = $('modalName');
    const stem = M.editableStem(input.value);
    if (stem !== input.value) input.value = stem;
    const name = M.saveFileName(stem);
    $('modalNameError').hidden = !!name;
    input.setAttribute('aria-invalid', String(!name));
    $('modalOk').disabled = !name;
    return name;
  }
  $('modalName').addEventListener('input', validateName);

  function modal(title, body, path, okLabel, fileName = null) {
    App.cancelInput();
    $('modalCopy').title = state.t('file.copy');
    $('modalTitle').textContent = title;
    $('modalBody').textContent = body;
    $('modalBody').hidden = !body;
    $('modalNameRow').hidden = fileName === null;
    $('modalOk').disabled = false;
    if (fileName !== null) {
      $('modalName').value = M.editableStem(fileName);
      validateName();
    }
    $('modalPathRow').hidden = !path;
    $('modalPath').textContent = path || '';
    $('modalOk').textContent = okLabel;
    $('modalCancel').textContent = state.t('save.cancel');
    const el = $('modal');
    if (el.hidden) modalFocus = document.activeElement;
    window.EditorDropdown.close(false);
    document.querySelectorAll('.topbar, .rail, .stage').forEach(node => { node.inert = true; });
    if (modalResolve) modalResolve(false);
    el.hidden = false;
    el.querySelector('.modal-card').inert = false;
    window.EditorMotion.present(el, 'dialog', true);
    if (fileName !== null) {
      $('modalName').focus({ preventScroll: true });
      $('modalName').select?.();
    } else $('modalCancel').focus({ preventScroll: true });
    return new Promise(resolve => { modalResolve = resolve; });
  }
  let modalResolve = null, modalFocus = null;
  function closeModal(ok) {
    if (!modalResolve) return;
    if (ok && !$('modalNameRow').hidden) {
      ok = validateName();
      if (!ok) return;
    }
    const resolve = modalResolve, el = $('modal');
    modalResolve = null;
    // 卡片退场时底层不会被点到。选择文件夹需要浏览器的用户手势，立即继续原操作。
    el.querySelector('.modal-card').inert = true;
    const hide = () => {
      if (modalResolve) return;
      el.hidden = true;
      document.querySelectorAll('.topbar, .rail, .stage').forEach(node => { node.inert = false; });
      if (modalFocus && modalFocus.focus) modalFocus.focus({ preventScroll: true });
      modalFocus = null;
    };
    if (!window.EditorMotion.present(el, 'dialog', false, hide)) hide();
    resolve(ok);
  }
  $('modalOk').addEventListener('click', () => closeModal(true));
  $('modalCancel').addEventListener('click', () => closeModal(false));
  $('modalCopy').addEventListener('click', e => copy($('modalPath').textContent, e.currentTarget));

  function download(text, name) {
    const url = URL.createObjectURL(text instanceof Blob ? text : new Blob([text], { type: 'application/json' }));
    const a = document.createElement('a');
    a.href = url;
    a.download = name;
    document.body.appendChild(a);
    a.click();
    a.remove();
    setTimeout(() => URL.revokeObjectURL(url), 2000); // 有意的延时：等浏览器开始下载再释放
  }

  /**
   * 存进游戏了：记成已保存的是开始保存时的那一步（snap，saveToGame 开头记下的）。存的途中（等文件夹权限时）又改了一处，
   * 那一处不在文件里，照样算没保存（2026-11-19 评审：原来标的是存完时的样子，多改的那处也显示已保存）。
   */
  function saved(snap, name) {
    snap.history.markSaved(snap.step);
    App.metaDirty = App.metaEdits !== snap.metaEdits;
    snap.doc.savedBase = snap.base(name); // 游戏下次用存进去的这份导出时，草稿也认得
    if (snap.target.protectSource && name.toLowerCase() === snap.target.usedFile.toLowerCase()) {
      snap.doc.recreatedSource = true; // 原件已经不存在，本次新建了同名文件；之后继续保存到这一份
    }
    App.allowDraft(); // 这一页刚存进游戏，就以这一页为准
    App.writeDraft(); // 草稿留着、记成已保存：从「历史」打开这一关时还是保存时的样子
    App.renderHeader();
  }

  const saveFolderText = () => (state.doc && state.doc.saveFolder) || '…/Mods/RhythmHint/Fingerings';

  /**
   * 记住的手序文件夹，还有读写权限时才用；玩家拒绝了权限、文件夹不在了就忘掉，重新问（2026-11-19 评审：原来永远留着，只能清浏览器数据）。
   * 别的错误（比如浏览器要玩家再点一下才肯问权限）照旧报出来，记住的不丢，再点一次保存就行。
   */
  async function rememberedFolder(dir) {
    try {
      if ((await dir.queryPermission({ mode: 'readwrite' })) === 'granted' || (await dir.requestPermission({ mode: 'readwrite' })) === 'granted') return dir;
    } catch (e) {
      if (!e || e.name !== 'NotFoundError') throw e;
    }
    await forgetFolder();
    return null;
  }

  /** 游戏的手序文件夹（读写权限，句柄记在 IndexedDB 里）：没记住或没权限就问玩家、让他选；玩家取消为 null。 */
  async function fingeringsFolder(handle) {
    if (!handle) return pickFolder(); // 首次选位置的说明和文件名已合在同一弹窗中
    const dir = await rememberedFolder(handle);
    if (dir) return dir;
    // 2026-11-19 玩家截图：游戏装在 C:\Program Files (x86) 时浏览器不让选游戏里的文件夹，Mod 改让这里存到文档里的中转文件夹
    const inbox = !!(state.doc && state.doc.saveStartIn);
    if (!(await modal(state.t('save.pickTitle'), state.t(inbox ? 'save.pickBodyInbox' : 'save.pickBody'), saveFolderText(), state.t('save.pickGo')))) return null;
    return pickFolder();
  }

  /**
   * 让玩家选手序文件夹（要在点击里调用：浏览器只在玩家刚点过时打开选择框）。游戏的手序文件夹和文档里的中转文件夹都叫 Fingerings：
   * 选的不叫这个就是选错了，提示后重选，不再给「仍然保存」，也不记住（2026-11-19 评审：选错一次就一直存错地方）。玩家取消为 null。
   */
  async function pickFolder() {
    const inbox = !!(state.doc && state.doc.saveStartIn);
    for (;;) {
      let dir;
      try {
        dir = await window.showDirectoryPicker(inbox
          ? { id: 'rhythmhint-fingerings-inbox', mode: 'readwrite', startIn: state.doc.saveStartIn }
          : { id: 'rhythmhint-fingerings', mode: 'readwrite' });
      } catch (e) {
        if (e && e.name === 'AbortError') return null; // 只在选择框中表示用户取消
        throw e;
      }
      if (dir.name.toLowerCase() === 'fingerings') { await putFolder(dir); return dir; }
      if (!(await modal(state.t('save.pickTitle'), state.t('save.wrongFolder', dir.name), saveFolderText(), state.t('save.pickAgain')))) return null;
    }
  }

  /** 文件面板「更换保存位置」：选好了才换，取消了照旧用原来的。 */
  $('changeFolder').addEventListener('click', async e => {
    e.currentTarget.blur();
    try {
      const dir = await pickFolder();
      if (dir) toast(state.t('save.folderSet', dir.name), 'ok');
    } catch (err) {
      toast(state.t('save.failed', errorText(err)), 'error');
    }
  });

  /** 文件夹里这个文件的文字；没有这个文件为 null。同名的是个文件夹时给空串（读不出来，这个名字不能用）。 */
  async function existingText(dir, name) {
    try {
      const file = await (await dir.getFileHandle(name)).getFile();
      return file.size > M.MAX_FILE_BYTES ? '' : await file.text();
    } catch (e) {
      if (e && e.name === 'NotFoundError') return null;
      if (e && e.name === 'TypeMismatchError') return '';
      throw e;
    }
  }

  // 正在存进游戏（等文件夹权限、写文件）：这期间再按 Ctrl+S、再点保存不再发起一次（2026-11-19：原来每按一次就多一个权限提示、多写一次）。
  // 存的途中又改的不在这次的文件里，照样算没保存，存完再按一次就行
  let saving = false;
  async function saveToGame(asFile = false) {
    const doc = state.doc;
    if (!doc || saving) return;
    saving = true;
    try {
      const downloadOnly = asFile || !window.showDirectoryPicker;
      const handle = downloadOnly ? null : await getFolder();
      if (state.doc !== doc) return;
      const first = !downloadOnly && !handle;
      const title = state.t(asFile ? 'top.saveAs' : 'top.save');
      const message = first ? state.t(doc.saveStartIn ? 'save.pickBodyInbox' : 'save.pickBody')
        : downloadOnly ? '' : state.t('save.nameHint');
      const repair = M.repairInfo(doc);
      const inboxCopy = repair && doc.saveStartIn;
      let fileName = await modal(title, message, asFile ? '' : saveFolderText(), first ? state.t('save.pickGo') : title, inboxCopy ? repair.suggested : doc.fileName);
      if (!fileName || state.doc !== doc) return;
      // 使用中转目录时原文件不在所选文件夹里，仍需避开它的名称。
      if (inboxCopy && fileName.toLowerCase() === doc.usedFile.toLowerCase()) fileName = M.numberedFileName(fileName, 2);
      const text = M.toFileText(doc);
      if (downloadOnly) {
        download(text, fileName);
        App.rememberSong(text, fileName, '', true);
        if (asFile) toast(state.t('saveAs.done', fileName), 'ok');
        else toast(state.t('save.downloaded', fileName, saveFolderText()), 'warn', null, 12000);
        return;
      }
      // 确认时记下关卡和编辑步数。等待文件夹授权期间的改动仍算未保存。
      const snap = {
        doc, original: doc.fileName, history: state.history, step: state.history.current, metaEdits: App.metaEdits, base: M.baseFor(doc),
        // 文件冲突沿用游戏里的谱面、键数和作者规则。
        target: { fileName, requireNew: !!repair, usedFile: doc.usedFile, protectSource: !!doc.usedFile && !doc.recreatedSource && doc.notes.some(n => n.filled),
          inbox: !!doc.saveStartIn, keys: doc.keys, meta: { charts: doc.meta.charts, author: doc.meta.author } },
      };
      let dir = await fingeringsFolder(handle);
      if (!dir) return;
      let name;
      try {
        name = await writeInto(dir, snap.target, text);
      } catch (e) {
        if (!e || (e.name !== 'NotFoundError' && e.name !== 'NotAllowedError')) throw e;
        // 记住的文件夹被删、被挪走或没有权限了：忘掉，问玩家重新选（选择框要玩家再点一下才能打开）
        await forgetFolder();
        if (!(await modal(state.t('save.pickTitle'), state.t('save.folderLost'), saveFolderText(), state.t('save.pickGo')))) return;
        dir = await pickFolder();
        if (!dir) return;
        name = await writeInto(dir, snap.target, text);
      }
      if (name === null) { toast(state.t('save.tooMany', snap.target.fileName), 'error', null, 12000); return; }
      App.rememberSong(text, name, dir.name + '/' + name, true);
      const renamed = name !== snap.target.fileName;
      // 存完时已经换了一关：那一关的文件照样写好了，这一关不算保存
      if (state.doc === doc) {
        if (name !== snap.original && doc.fileName === snap.original) { doc.fileName = name; App.renderFilePanel(); } // 存的途中玩家自己改了名字就留着他的
        saved(snap, name);
      }
      toast(state.t(renamed ? 'save.renamed' : 'save.done', name), 'ok', null, renamed ? 12000 : 6000);
    } catch (e) {
      toast(state.t('save.failed', errorText(e)), 'error');
    } finally {
      saving = false;
    }
  }

  /** 写进文件夹，返回存成的文件名；同名的都不能覆盖、没名字可用时为 null。target：开始保存时的文件名、游戏正用着的文件、键数、谱面指纹、作者。 */
  async function writeInto(dir, target, text) {
    // 同名的是另一首谱、别的键数或别人的手序时另起名字，不覆盖（M.saveName，和 Mod 搬中转文件夹时同一规则）
    // saveName 按顺序检查候选名，最后一次读取的就是选中目标的旧内容。
    let previous;
    const name = await M.saveName(target, async n => (previous = await existingText(dir, n)));
    if (!name) return null;
    const handle = await dir.getFileHandle(name, { create: previous === null });
    const writable = await handle.createWritable({ mode: 'exclusive' });
    try {
      await writable.write(text);
      // close 才发布临时文件。另一个标签页或游戏刚写过时放弃这次提交，保留草稿。
      const current = await handle.getFile();
      if (current.size > M.MAX_FILE_BYTES || (await current.text() ?? '') !== (previous ?? '')) {
        throw new Error(state.t('save.changed'));
      }
      await writable.close();
    } catch (e) {
      // 取消临时写入，保留已有文件。流可能已经关闭，此时仍提示原来的写入错误。
      try { await writable.abort(); } catch { /* 已关闭 */ }
      throw e;
    }
    return name;
  }
  $('saveBtn').addEventListener('click', () => saveToGame());
  $('saveAsBtn').addEventListener('click', () => saveToGame(true));

  Object.assign(App, { closeModal, saveToGame, download });
})(window.EditorApp);
