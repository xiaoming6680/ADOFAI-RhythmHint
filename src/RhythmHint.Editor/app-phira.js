/* Phira 布局页。每轨存 X 和目标线号，高度与速度属于线，和编辑器里的手序互不影响。 */
(function (App) {
  'use strict';

  const { $, esc, state } = App;
  const P = window.PhiraExport, E = window.ChartExport;
  const panel = $('phiraPanel'), stage = $('phiraStage');
  const dropdown = window.EditorDropdown;
  dropdown.enhance($('phiraScope'));
  const colors = ['#ff9651', '#64c8ff', '#bb9aff', '#59d7aa', '#f0c55b', '#fc829f', '#76a4ff', '#d3d972'];
  const color = line => colors[line % colors.length];
  const used = () => [...new Set(config.lines)].sort((a, b) => a - b);
  const option = (val, label) => '<option value="' + val + '">' + esc(label) + '</option>';
  const clamp = (v, half) => Number.isFinite(v) ? Math.min(half, Math.max(-half, v)) : 0;
  let config, labels, cover, dragging, previous;

  function setPreset(id, value) {
    for (const button of $(id).querySelectorAll('button')) {
      button.setAttribute('aria-pressed', String(button.dataset.preset === value));
    }
  }

  function highlight() {
    const scope = $('phiraScope').value;
    config.lines.forEach((line, i) => {
      const picked = scope === String(line);
      $('phiraRow' + i).classList.toggle('picked', picked);
      const key = stage.querySelector('[data-handle="' + i + '"]');
      key?.classList.toggle('picked', picked);
      key?.classList.toggle('dim', !picked && scope !== 'all');
    });
  }

  function pickLine(i) {
    if (used().length === 1) return;
    $('phiraScope').value = String(config.lines[i]);
    dropdown.syncAll();
    renderSettings();
    highlight();
  }

  function renderStage() {
    const yOf = i => 50 - clamp(config.settings[i].y, P.HALF_HEIGHT) * 50 / P.HALF_HEIGHT;
    const groups = new Map();
    for (const i of used()) {
      const y = yOf(i);
      if (!groups.has(y)) groups.set(y, []);
      groups.get(y).push(i);
    }
    let html = '';
    for (const [y, ids] of groups) {
      html += '<div class="phira-judge" style="top:' + y + '%;--lane:' + color(ids[0]) + '"></div>';
    }
    config.x.forEach((v, i) => {
      const line = config.lines[i], y = yOf(line), x = 50 + clamp(v, P.HALF_WIDTH) * 50 / P.HALF_WIDTH;
      const speed = config.settings[line].speed;
      const title = labels[i] + ' · X ' + v + ' · #' + line;
      // 相同速度下，从上边缘落到高处判定线的时间应当更短。
      const duration = Math.max(0.12, y * 0.12 / (speed > 0 ? speed : 10));
      html += '<div class="phira-guide" style="left:' + x + '%;height:' + y + '%;--lane:' + color(line) + '">'
        + '<i style="animation-duration:' + duration + 's;animation-delay:' + (-duration * (0.1 + i * 0.23)) + 's"></i></div>'
        + '<button class="phira-handle' + (y > 88 ? ' high' : '') + '" data-handle="' + i + '" title="' + esc(title)
        + '" style="left:' + x + '%;top:' + y + '%;--lane:' + color(line) + '"><b>' + esc(labels[i]) + '</b></button>';
    });
    stage.innerHTML = html;
    highlight();
  }

  function renderSettings() {
    const scope = $('phiraScope').value;
    for (const [id, field] of [['phiraY', 'y'], ['phiraSpeed', 'speed']]) {
      const values = (scope === 'all' ? used() : [Number(scope)]).map(i => config.settings[i][field]);
      const same = values.every(v => v === values[0]);
      $(id).placeholder = same ? '' : state.t('phira.mixed');
      $(id).value = same && Number.isFinite(values[0]) ? String(values[0]) : '';
      $(id + 'Range').value = String(values[0]);
      $(id + 'Range').classList.toggle('mixed', !same);
    }
  }
  function renderLines() {
    const scope = $('phiraScope'), previous = scope.value, ids = used();
    $('phiraShared').hidden = ids.length !== 1;
    $('phiraScopeField').hidden = $('phiraHelp').hidden = ids.length === 1;
    $('phiraSummary').textContent = ids.map(id => labels.filter((_, i) => config.lines[i] === id).join(' ')).join('   /   ');
    scope.innerHTML = option('all', state.t('phira.all')) + ids.map(id => {
      const lanes = labels.filter((_, i) => config.lines[i] === id);
      return option(id, '#' + id + '   ·   ' + lanes.join('  '));
    }).join('');
    scope.value = ids.length > 1 && ids.some(i => String(i) === previous) ? previous : 'all';
    dropdown.syncAll();
    renderSettings();
    renderStage();
  }

  function renderRows() {
    const choices = Array.from({ length: P.LINE_COUNT }, (_, i) => option(i, '#' + i)).join('');
    $('phiraRows').innerHTML = labels.map((label, i) => {
      const name = state.t('keys.laneN', i + 1) + ' · ' + label;
      return '<div class="phira-row" id="phiraRow' + i + '" style="--lane:' + color(config.lines[i]) + '">'
        + '<label for="phiraX' + i + '" title="' + esc(name) + '"><i></i><b>' + esc(label) + '</b></label>'
        + '<input class="input" id="phiraX' + i + '" data-x="' + i + '" type="number" min="-675" max="675" step="any" required'
        + ' list="phiraChoices" aria-label="' + esc(name + ' · X') + '">'
        + '<select class="input" id="phiraLine' + i + '" data-line="' + i + '" aria-label="'
        + esc(name + ' · ' + state.t('phira.line')) + '">' + choices + '</select></div>';
    }).join('');
    labels.forEach((_, i) => {
      $('phiraX' + i).value = String(config.x[i]);
      $('phiraLine' + i).value = String(config.lines[i]);
      dropdown.enhance($('phiraLine' + i));
    });
    renderLines();
  }

  // 只手动复用同键数上次导出的布局。封面、音乐和难度标记始终属于本次导出。
  const storageKey = keys => 'rhythmhint.editor.phira.v1.' + keys;
  function readLayout(keys) {
    const saved = App.readJson(storageKey(keys));
    if (!saved) return null;
    try { P.validate(keys, saved, E.ExportError); } catch { return null; }
    return saved;
  }
  function remember() {
    if (App.writeText(storageKey(labels.length), JSON.stringify(config))) {
      previous = readLayout(labels.length);
      $('phiraPrevious').hidden = !previous;
    }
  }
  function loadLayout(saved) {
    config = P.layout(labels.length);
    if (saved) {
      config.x = saved.x.slice();
      config.lines = saved.lines.slice();
      for (const i of used()) {
        const { y, speed } = saved.settings[i];
        config.settings[i] = { y, speed };
      }
    }
    setPreset('phiraPositions', ['sample', 'compact', 'even'].find(v => P.positions(labels.length, v).every((x, i) => x === config.x[i])));
    setPreset('phiraGrouping', ['main', 'hands', 'each'].find(v => P.assignments(labels.length, v).every((n, i) => n === config.lines[i])));
    $('phiraFine').open = false;
    $('phiraScope').value = 'all';
    renderRows();
  }

  function setCover(file) {
    cover = file;
    $('phiraCoverName').textContent = file ? file.name : state.t('phira.defaultCover');
    $('phiraClearCover').hidden = !cover;
  }
  function show(on) {
    if (on && !config) {
      labels = App.shownLabels();
      $('phiraChoices').innerHTML = P.choices.map(x => option(x, String(x))).join('');
      $('phiraLevel').value = state.doc.keys + 'K';
      setCover(null);
      previous = readLayout(labels.length);
      $('phiraPrevious').hidden = !previous;
      loadLayout();
    }
    $('exportDialog').classList.toggle('phira-mode', on);
    panel.hidden = !on;
    $('exportDialog').scrollTop = panel.scrollTop = 0;
    if ($('exportDialog').open) $('exportHeading').focus();
  }
  function clear() {
    config = cover = dragging = previous = null;
    show(false);
  }

  for (const id of ['phiraPositions', 'phiraGrouping']) {
    $(id).addEventListener('click', e => {
      const value = e.target.dataset.preset;
      if (!value) return;
      setPreset(id, value);
      if (id === 'phiraPositions') {
        config.x = P.positions(labels.length, value);
        labels.forEach((_, i) => { $('phiraX' + i).value = String(config.x[i]); });
        renderStage();
      } else {
        config.lines = P.assignments(labels.length, value);
        $('phiraScope').value = 'all';
        renderRows();
      }
    });
  }
  $('phiraRows').addEventListener('click', e => {
    const label = e.target.closest('label');
    if (label) pickLine(Number(label.getAttribute('for').slice('phiraX'.length)));
  });
  $('phiraRows').addEventListener('input', e => {
    if (e.target.dataset.x === undefined) return;
    config.x[Number(e.target.dataset.x)] = e.target.valueAsNumber;
    setPreset('phiraPositions', null);
    renderStage();
  });
  $('phiraRows').addEventListener('change', e => {
    if (e.target.dataset.line === undefined) return;
    const i = Number(e.target.dataset.line);
    config.lines[i] = Number(e.target.value);
    setPreset('phiraGrouping', null);
    $('phiraRow' + i).setAttribute('style', '--lane:' + color(config.lines[i]));
    renderLines();
  });
  $('phiraScope').addEventListener('change', () => { renderSettings(); highlight(); });
  for (const [id, field] of [['phiraY', 'y'], ['phiraSpeed', 'speed']]) {
    const range = $(id + 'Range');
    for (const input of [$(id), range]) {
      input.addEventListener('input', () => {
        const scope = $('phiraScope').value;
        config.settings.forEach((s, i) => {
          if (scope === 'all' || i === Number(scope)) s[field] = input.valueAsNumber;
        });
        if (input === range) $(id).value = input.value;
        else range.value = input.value;
        range.classList.remove('mixed');
        renderStage();
      });
    }
  }

  // 数字框支持精确定位。拖动只改水平位置，垂直位置由判定线控制。
  function move(i, x) {
    const v = +clamp(x, P.HALF_WIDTH).toFixed(2);
    config.x[i] = v;
    $('phiraX' + i).value = String(v);
    setPreset('phiraPositions', null);
    renderStage();
    App.phira.changed?.();
  }
  stage.addEventListener('pointerdown', e => {
    const target = e.target.closest('[data-handle]');
    if (!target || e.button !== 0) return;
    const i = Number(target.dataset.handle);
    pickLine(i);
    dragging = { i, x: e.clientX, value: clamp(config.x[i], P.HALF_WIDTH), pointer: e.pointerId };
    stage.setPointerCapture(e.pointerId);
    e.preventDefault();
  });
  stage.addEventListener('pointermove', e => {
    if (!dragging || dragging.pointer !== e.pointerId) return;
    if (e.clientX === dragging.x && !dragging.moved) return;
    dragging.moved = true;
    move(dragging.i, dragging.value + (e.clientX - dragging.x) * 2 * P.HALF_WIDTH / stage.clientWidth);
  });
  stage.addEventListener('lostpointercapture', () => { dragging = null; });
  stage.addEventListener('keydown', e => {
    if (!['ArrowLeft', 'ArrowRight'].includes(e.key) || e.target.dataset.handle === undefined) return;
    e.preventDefault();
    const i = Number(e.target.dataset.handle);
    pickLine(i);
    move(i, clamp(config.x[i], P.HALF_WIDTH) + (e.key === 'ArrowLeft' ? -1 : 1) * (e.shiftKey ? 10 : 1));
    stage.querySelector('[data-handle="' + i + '"]').focus();
  });
  $('phiraChooseCover').addEventListener('click', () => $('phiraCover').click());
  $('phiraCover').addEventListener('change', e => {
    const file = e.target.files[0];
    e.target.value = '';
    if (file) setCover(file);
  });
  $('phiraClearCover').addEventListener('click', () => setCover(null));
  $('phiraReset').addEventListener('click', () => loadLayout());
  $('phiraPrevious').addEventListener('click', () => loadLayout(previous));

  async function options() {
    try { P.validate(state.doc.keys, config, E.ExportError); }
    catch (err) {
      if (err.message === 'phira.badX' || err.message === 'phira.badLine') {
        $('phiraFine').open = true;
        $('phiraX' + (err.args[0] - 1)).focus();
      } else if (err.message === 'phira.badSpeed' || err.message === 'phira.badY') {
        pickLine(config.lines.indexOf(err.args[0]));
        $(err.message === 'phira.badSpeed' ? 'phiraSpeed' : 'phiraY').focus();
      }
      throw err;
    }
    const settings = { phira: config, level: $('phiraLevel').value };
    if (cover) {
      const image = cover;
      if (window.createImageBitmap) {
        try { (await window.createImageBitmap(image)).close(); }
        catch { throw new E.ExportError('phira.badCover'); }
      }
      settings.cover = new Uint8Array(await image.arrayBuffer());
    }
    return settings;
  }

  App.phira = { show, clear, options, remember };
})(window.EditorApp);
