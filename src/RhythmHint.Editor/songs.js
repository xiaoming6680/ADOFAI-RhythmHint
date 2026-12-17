/* 曲库只记录本机编辑来源。按谱面指纹归并曲目，绝不按曲名、文件名或键数猜测它们是同一张谱。 */
(function (root, factory) {
  'use strict';
  if (typeof module === 'object' && module.exports) module.exports = factory(require('./model.js'));
  else root.RhythmSongs = factory(root.FingeringModel);
})(typeof globalThis !== 'undefined' ? globalThis : this, function (M) {
  'use strict';

  const FORMAT = 'rhythmhint-web-library';
  const chartId = id => typeof id === 'string' && /^[0-9]+-[a-f0-9]+(?:-[68]k)?$/.test(id) ? id.replace(/-[68]k$/, '') : '';
  const fileId = id => typeof id === 'string' && /^[a-f0-9]{32}$/.test(id);
  // 同名手序更新后应当重新载入，不能沿用上一份内容。
  function recordId(row) {
    if (row.type === 'level' && row.item?.offline) return 'preview-' + row.item.id;
    return (row.type === 'saved' || row.type === 'native') && fileId(row.id) ? row.id + '-' + row.fileTime : '';
  }
  const str = v => typeof v === 'string' ? v : '';
  const norm = v => str(v).replace(/\\/g, '/').toLowerCase();
  const time = v => Number.isSafeInteger(v) && v > 0 && v < 8640000000000000 ? v : 0;
  const byTime = (a, b) => b.time - a.time || a.uid.localeCompare(b.uid);
  const firstChart = meta => Array.isArray(meta.charts) ? meta.charts.map(chartId).find(Boolean) || '' : '';
  const titleOf = v => M.plain(str(v.song)) || str(v.fileName).replace(/\.json$/i, '')
    || str(v.levelPath).split(/[\\/]/).pop() || str(v.chart) || v.uid;

  function sessionEntry(s) {
    if (!s || !chartId(s.id) || !s.fingering) return null;
    return { id: s.id, song: s.fingering.song, artist: s.fingering.artist, charter: s.fingering.charter,
      notes: s.fingering.notes?.length, keys: s.fingering.keys || 4, fileName: s.fileName,
      levelPath: s.levelPath, session: s.id + '.js', current: true };
  }

  // 没有原谱路径的旧记录，只借用同一指纹下唯一确定的来源。如果有两份不同路径，保留各自路径。
  function collect({ recent = [], session, catalogs = [], local = [], drafts = [], directory = '' }) {
    const entries = [], levels = [], known = new Set(), paths = new Map(), matches = new Map();
    const aliases = new Map(), identities = new Map(), details = new Map(), previews = new Map();
    function add(raw, type, uid, chart, more = {}) {
      if (!raw || known.has(uid)) return;
      known.add(uid);
      const row = { type, uid, chart, fileName: str(raw.fileName), path: str(raw.path), levelPath: str(raw.levelPath),
        song: M.plain(str(raw.song)), artist: M.plain(str(raw.artist)), charter: M.plain(str(raw.charter)),
        keys: Number.isInteger(raw.keys) && raw.keys > 0 ? raw.keys : 0,
        notes: Number.isInteger(raw.notes) && raw.notes > 0 ? raw.notes : 0, time: time(raw.time), ...more };
      if (row.levelPath && chart) {
        if (!paths.has(chart)) paths.set(chart, new Map());
        paths.get(chart).set(norm(row.levelPath), row.levelPath);
      }
      entries.push(row);
      return row;
    }

    const current = sessionEntry(session), sessions = recent.slice();
    if (current && !sessions.some(item => item.id === current.id)) sessions.unshift(current);
    const contexts = new Map();
    for (const item of sessions) {
      const chart = chartId(item.id);
      if (!chart || item.session !== item.id + '.js') continue;
      contexts.set(item.id, item);
      add(item, 'session', 'session:' + item.id, chart, { item, time: time(item.exported), draftId: item.id,
        cache: directory && directory + (item.current ? 'session.js' : (item.restored ? 'catalog/archive/' : 'recent/') + item.session) });
    }

    for (const catalog of catalogs) {
      if (catalog?.format !== FORMAT) continue;
      for (const info of Array.isArray(catalog.details) ? catalog.details : []) {
        if (fileId(info?.id)) details.set(info.id, info);
      }
      for (const raw of Array.isArray(catalog.files) ? catalog.files : []) {
        if (!fileId(raw?.id)) continue;
        const type = raw.native === true ? 'native' : 'saved';
        add(raw, type, type + ':' + raw.id, firstChart(raw), { id: raw.id, draftId: str(raw.draftId), fileTime: time(raw.time),
          cache: directory && directory + 'catalog/' + raw.id + '.js' });
      }
      for (const level of Array.isArray(catalog.levels) ? catalog.levels : []) {
        if (str(level?.levelPath)) levels.push(level);
      }
      // 旧版游戏有时只记了关卡路径。仅当游戏确实记录过这条路径时，允许用户打开对应的离线预览。
      for (const item of M.parseRecent(catalog.previews)) {
        if (!item.offline || !item.levelPath || !chartId(item.id)) continue;
        const preview = { ...item, archived: true, restored: true };
        previews.set(norm(item.levelPath), preview);
        if (!contexts.has(item.id)) contexts.set(item.id, preview);
      }
      for (const link of Array.isArray(catalog.links) ? catalog.links : []) {
        const chart = chartId(link?.chart), path = str(link?.levelPath);
        if (!chart || !path) continue;
        const target = link.matched ? matches : paths;
        if (!target.has(chart)) target.set(chart, new Map());
        target.get(chart).set(norm(path), path);
        if (str(link.alias)) aliases.set(chart, link.alias);
        if (chartId(link.group)) identities.set(chart, chartId(link.group));
      }
    }

    for (const raw of local) {
      if (str(raw?.id)) add(raw, 'local', 'local:' + raw.id, firstChart(raw), { id: raw.id, draftId: str(raw.draftId) });
    }
    const levelPaths = new Set();
    for (const row of entries) {
      const info = details.get(row.id);
      if (info && row.path === str(info.path) && row.fileTime === info.time) {
        row.draftId = str(info.draftId);
        if (!row.chart) row.chart = chartId(info.chart);
        if (row.type === 'saved' && info.companion) row.companion = contexts.get(info.companion);
      }
      row.group = identities.get(row.chart);
      if (!row.song && aliases.has(row.chart)) row.song = aliases.get(row.chart);
      const choices = paths.get(row.chart);
      if (!row.levelPath && choices?.size === 1) row.levelPath = choices.values().next().value;
      if (row.levelPath) levelPaths.add(norm(row.levelPath));
      row.matches = [...(matches.get(row.chart)?.values() || [])].filter(path => norm(path) !== norm(row.levelPath));
    }
    for (const level of levels) {
      const path = norm(level.levelPath);
      if (levelPaths.has(path)) {
        for (const row of entries) {
          if (norm(row.levelPath) === path) row.nativeHistory = true;
        }
        continue;
      }
      const preview = previews.get(path);
      add(level, 'level', 'level:' + path, chartId(preview?.id), preview ? {
        item: preview, keys: preview.keys, notes: preview.notes,
        draftId: preview.id, cache: directory && directory + 'catalog/archive/' + preview.session,
      } : {});
    }

    // 仅有草稿时也要列出来。旧草稿只有轨号和砖号，不凭它伪造原始节奏。
    const bases = new Map(entries.filter(e => e.draftId).map(e => [e.draftId, e]));
    for (const d of drafts) {
      if (!str(d?.key)) continue;
      const key = d.key;
      const chart = chartId(key);
      const base = bases.get(key) || (chart ? entries.find(e => e.item && e.chart === chart) : undefined);
      const keys = chart ? Number(key.match(/-([68])k$/)?.[1] || 4) : base?.keys || d.keys;
      if (base?.draftId === d.key) {
        base.time = Math.max(base.time, time(d.time));
        base.unsaved = !d.saved;
        base.draft = d.key;
        continue;
      }
      const uid = 'draft:' + d.key;
      const row = add(d, 'draft', uid, chart || base?.chart || '', { ...base, keys, type: 'draft', uid,
        base, draft: d.key, unsaved: !d.saved, time: time(d.time) });
      if (row && d.fileName) row.fileName = d.fileName;
    }
    return entries.map(row => ({ ...row, title: titleOf(row) })).sort(byTime);
  }

  function groups(entries, query = '', keys = '', source = '') {
    const words = norm(query).trim().split(/\s+/).filter(Boolean), found = new Map();
    for (const row of entries) {
      if (keys && Number(keys) !== row.keys) continue;
      if (source === 'draft' && !row.draft) continue;
      if (source === 'native' && row.type !== 'native' && row.type !== 'level' && !row.nativeHistory) continue;
      if (source && source !== 'draft' && source !== 'native' && source !== row.type) continue;
      const text = norm([row.title, row.artist, row.charter, row.fileName, row.levelPath, row.path, row.cache, row.note, row.chart, ...(row.matches || [])].join(' '));
      if (!words.every(word => text.includes(word))) continue;
      const id = row.group || row.chart || row.uid;
      if (!found.has(id)) found.set(id, { id, rows: [], title: row.title, artist: row.artist, time: row.time });
      found.get(id).rows.push(row);
    }
    return [...found.values()];
  }

  return { FORMAT, collect, groups, fileId, chartId, recordId };
});
