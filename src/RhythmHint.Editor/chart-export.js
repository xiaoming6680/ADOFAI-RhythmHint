/* 导出当前手序。各格式共用音乐时间（毫秒），不改编辑器里的音符、参考排法和保存状态。 */
(function (root, factory) {
  if (typeof module === 'object' && module.exports) module.exports = factory(require('./model.js'), require('./phira.js'));
  else root.ChartExport = factory(root.FingeringModel, root.PhiraExport);
})(typeof globalThis !== 'undefined' ? globalThis : this, function (M, Phira) {
  'use strict';

  class ExportError extends Error {
    constructor(key, ...args) { super(key); this.args = args; }
  }

  // .osu 是按行读的，曲名等来自别人的手序文件，不能让它插入新行或分节。
  const field = text => M.plain(text).replace(/[\x00-\x1f\x7f-\x9f\u2028\u2029]+/g, ' ').trim();
  function defaults(doc) {
    const m = doc.meta;
    const artist = field(m.artist);
    const file = field(doc.fileName.replace(/(?: \d+K)?\.json$/i, ''));
    // 手序的曲名有长度限制，富文本标签可能截断在一半。游戏给的文件名常有完整标题。
    const fromFile = artist && file.startsWith(artist + ' - ') ? file.slice(artist.length + 3) : file;
    const song = field(m.song);
    return {
      title: (/<\/?[a-z][^>]*$/i.test(song) ? fromFile : song) || fromFile || 'RhythmHint',
      artist: artist || 'Unknown',
      creator: field(m.author) || field(m.charter) || 'RhythmHint',
    };
  }

  // 游戏的 tempo 还包含用来调整轨道的瞬间变速。优先沿用编辑器推算的音乐拍线，
  // 合并等间隔的拍（会话里的时间只存到 1 微秒），按整段计算拍长，避免逐拍舍入。
  function beatMap(doc, shift, fallbackBpm, format) {
    const beats = doc.beats;
    const map = [];
    const ms = t => t * 1000 + shift;
    if (beats.length >= 2 && beats.every((b, i) => !i || b.time > beats[i - 1].time)) {
      let i = 0;
      while (i + 1 < beats.length) {
        const step = beats[i + 1].time - beats[i].time;
        let j = i + 1;
        while (j + 1 < beats.length && Math.abs(beats[j + 1].time - beats[j].time - step) < 0.0000021) j++;
        const duration = (beats[j].time - beats[i].time) * 1000;
        const bpm = Math.round(60000 * (j - i) / duration);
        // 只有整段误差不超过会话的时间精度时才恢复整数 BPM（如 183.99999759 → 184）。
        const length = bpm > 0 && Math.abs(duration - 60000 * (j - i) / bpm) <= 0.001001
          ? 60000 / bpm : duration / (j - i);
        map.push({ at: ms(beats[i].time), length });
        i = j;
      }
    } else {
      for (const p of doc.tempo.slice().sort((a, b) => a.time - b.time)) {
        // 同一时刻的变速只取最后一次。极端砖速不用作音乐 BPM。
        if (p.bpm < 20 || p.bpm > 1000) continue;
        if (map.length && map[map.length - 1].at === ms(p.time)) map.pop();
        map.push({ at: ms(p.time), length: 60000 / p.bpm });
      }
      if (!map.length) map.push({ at: shift, length: 60000 / fallbackBpm });
    }
    // 从完整小节开始。给音乐和第一个键都留出位置，负偏移也不裁音符。
    const first = map[0], downbeat = Math.max(0, beats.findIndex(b => b.measure));
    const firstHit = ms(doc.notes[0].time);
    // RPE 将第一拍在歌曲中的时间直接记入 META.offset。有前置音符才向前补整拍。
    if (format === 'pez') {
      const lead = Math.max(0, Math.ceil((first.at - Math.min(shift, firstHit)) / first.length));
      first.at -= lead * first.length;
      return map;
    }
    const pad = Math.max(0, Math.ceil((first.at - Math.min(0, firstHit - 1000)) / first.length));
    first.at -= (Math.ceil((pad + downbeat) / 4) * 4 - downbeat) * first.length;
    return map;
  }

  const TICKS = 2304; // 每拍 2^8 × 3^2，兼容常用二分、三连、九连及不规则时间
  function beat(tick) {
    const n = tick % TICKS;
    let a = TICKS, b = n;
    while (b) [a, b] = [b, a % b];
    return [Math.floor(tick / TICKS), n / a, TICKS / a];
  }

  // Malody 和 RPE 的时间都是分数拍。变速点按上一段实际能表示的时间定位，防止舍入误差逐段累积。
  function beatClock(map) {
    const points = [];
    const ticks = (p, ms) => p.tick + Math.round((ms - p.at) * TICKS / p.length);
    for (const p of map) {
      const prev = points[points.length - 1];
      const tick = prev ? ticks(prev, p.at) : 0;
      const at = prev ? prev.at + (tick - prev.tick) * prev.length / TICKS : p.at;
      if (prev && tick === prev.tick) points.pop();
      points.push({ tick, at, length: p.length });
    }
    // 长按结尾可以跨过任意多个变速点，头尾分别按绝对时间查找。
    function locate(ms) {
      let lo = 0, hi = points.length;
      while (lo + 1 < hi) {
        const mid = (lo + hi) >>> 1;
        if (points[mid].at <= ms) lo = mid;
        else hi = mid;
      }
      return ticks(points[lo], ms);
    }
    const time = points.map(p => ({ beat: beat(p.tick), bpm: +(60000 / p.length).toFixed(8) }));
    return { locate, time };
  }

  function fractionalChart({ map, notes, keys }) {
    const { locate, time } = beatClock(map);
    const note = [];
    forEachKey(notes, keys, locate, (column, start, end) => {
      const key = { beat: beat(start), column };
      if (end !== null) key.endbeat = beat(end);
      note.push(key);
    });
    return { note, time };
  }

  function malody(data) {
    const { title, artist, creator, keys, version, audio, map } = data;
    const { note, time } = fractionalChart(data);
    // BGM 的正 offset 表示音乐在第 0 拍之后开始播放。
    note.push({ beat: [0, 0, 1], sound: audio, vol: 100, offset: Math.round(-map[0].at), type: 1 });
    return JSON.stringify({
      meta: {
        $ver: 0, creator, background: '', version, preview: 0, id: 0, mode: 0, time: Math.floor(Date.now() / 1000),
        song: { title, artist, id: 0 }, mode_ext: { column: keys, bar_begin: 0 },
      },
      time, effect: [], note,
    });
  }

  function mania({ title, artist, creator, keys, version, audio, map, notes }) {
    const lines = [
      'osu file format v14', '',
      '[General]', 'AudioFilename: ' + audio, 'AudioLeadIn: ' + Math.max(0, 1000 - Math.round(notes[0].at)),
      'PreviewTime: -1', 'Countdown: 0', 'SampleSet: Normal', 'Mode: 3', '',
      '[Metadata]', 'Title:' + title, 'TitleUnicode:' + title, 'Artist:' + artist, 'ArtistUnicode:' + artist,
      'Creator:' + creator, 'Version:' + version, 'Source:A Dance of Fire and Ice', 'Tags:RhythmHint ADOFAI',
      'BeatmapID:0', 'BeatmapSetID:-1', '',
      '[Difficulty]', 'HPDrainRate:5', 'CircleSize:' + keys, 'OverallDifficulty:7', 'ApproachRate:5',
      'SliderMultiplier:1.4', 'SliderTickRate:1', '',
      '[Events]', '', '[TimingPoints]',
    ];
    for (const p of map) lines.push([+p.at.toFixed(6), +p.length.toFixed(9), 4, 1, 0, 100, 1, 0].join(','));
    lines.push('', '[HitObjects]');
    forEachKey(notes, keys, Math.round, (column, start, end) => {
      const x = Math.floor((column + 0.5) * 512 / keys);
      lines.push(x + ',192,' + start + (end === null ? ',1,0,' : ',128,0,' + end + ':') + '0:0:0:0:');
    });
    return lines.join('\r\n') + '\r\n';
  }

  function forEachKey(notes, keys, locate, emit) {
    const busy = Array(keys).fill(-Infinity);
    for (const n of notes) {
      const start = locate(n.at);
      for (const [lane, hold] of n.lanes) {
        // 同一轨同一时刻不能放两个键，也不能在长按中间塞单押。提示具体的砖，交给玩家改。
        if (start < busy[lane]) throw new ExportError('export.overlap', n.tile, lane + 1);
        const end = hold > 0 ? Math.max(start + 1, locate(n.at + hold * 1000)) : null;
        busy[lane] = end === null ? start + 1 : end;
        emit(lane, start, end);
      }
    }
  }

  function chart(doc, format, ext, options = {}) {
    if (!doc.notes.length) throw new ExportError('export.empty');
    const { shift = (doc.audio?.offset || 0) * 1000, bpm = 120 } = options;
    if (!Number.isFinite(shift) || !Number.isFinite(bpm) || bpm < 20 || bpm > 1000) throw new ExportError('export.timing');
    const keys = doc.keys, meta = defaults(doc);
    for (const k of Object.keys(meta)) meta[k] = field(options[k]) || meta[k];
    const map = beatMap(doc, shift, bpm, format);
    // 用判定线上的首砖时间和当前编辑列，不能从 hits 或原稿重新排一次。
    const notes = doc.notes.map(n => ({ at: n.time * 1000 + shift, lanes: n.lanes, tile: n.tile }));
    if (notes.some(n => n.lanes.some(l => Math.abs(n.at) + l[1] * 1000 > 2147483647))
      || map.some(p => !Number.isFinite(p.at) || !Number.isFinite(p.length) || p.length <= 0)) throw new ExportError('export.timing');
    const data = { ...meta, keys, version: keys + 'K RhythmHint', audio: 'audio.' + ext, map, notes };
    const base = M.cleanFileName(meta.artist + ' - ' + meta.title) + ' [' + keys + 'K]';
    if (format === 'pez') {
      const files = Phira.write(data, fractionalChart(data), { ...options, level: field(options.level) }, ExportError);
      return { fileName: base + '.pez', ...files };
    }
    const mal = format === 'mcz';
    if (!mal && format !== 'osz') throw new Error('Unsupported format');
    if (mal) return { fileName: base + '.mcz', name: 'RhythmHint-' + keys + 'K.mc', text: malody(data), audio: data.audio };

    // 外层下载名可以改，解包后的谱面、音乐和难度名也必须能区分歌曲和当前改稿。
    const id = M.hashText(JSON.stringify([meta, keys, ext, map, notes])).toUpperCase();
    const stem = 'RhythmHint-' + keys + 'K-' + id;
    data.version += ' ' + id;
    data.audio = stem + '.' + ext;
    return { fileName: base + ' ' + id + '.osz', name: stem + '.osu', text: mania(data), audio: data.audio };
  }

  // 音乐已经压缩过。各格式都用标准 ZIP 的 store 模式，离线打开也不依赖第三方库。
  const table = Uint32Array.from({ length: 256 }, (_, i) => {
    for (let j = 0; j < 8; j++) i = (i >>> 1) ^ (i & 1 ? 0xedb88320 : 0);
    return i;
  });
  function crc32(bytes) {
    let crc = -1;
    for (let i = 0; i < bytes.length; i++) crc = (crc >>> 8) ^ table[(crc ^ bytes[i]) & 255];
    return (crc ^ -1) >>> 0;
  }
  function zip(files) {
    const local = [], central = [];
    let offset = 0, size = 0;
    for (const [name, bytes] of files) {
      const utf8 = new TextEncoder().encode(name);
      // 本地文件头和中央目录的版本、标志、大小、校验和、文件名长度是同一段。
      const header = new DataView(new ArrayBuffer(30));
      header.setUint32(0, 0x04034b50, true);
      header.setUint16(4, 20, true);
      header.setUint16(6, 0x800, true);
      header.setUint16(12, 33, true); // 1980-01-01
      header.setUint32(14, crc32(bytes), true);
      header.setUint32(18, bytes.length, true);
      header.setUint32(22, bytes.length, true);
      header.setUint16(26, utf8.length, true);
      const entry = new DataView(new ArrayBuffer(46));
      entry.setUint32(0, 0x02014b50, true);
      entry.setUint16(4, 20, true);
      new Uint8Array(entry.buffer, 6, 26).set(new Uint8Array(header.buffer, 4, 26));
      entry.setUint32(42, offset, true);
      local.push(header, utf8, bytes);
      central.push(entry, utf8);
      offset += 30 + utf8.length + bytes.length;
      size += 46 + utf8.length;
    }
    if (offset + size + 22 > 0xffffffff) throw new ExportError('export.large');
    const end = new DataView(new ArrayBuffer(22));
    end.setUint32(0, 0x06054b50, true);
    end.setUint16(8, files.length, true);
    end.setUint16(10, files.length, true);
    end.setUint32(12, size, true);
    end.setUint32(16, offset, true);
    return new Blob([...local, ...central, end], { type: 'application/zip' });
  }

  const headerOf = bytes => String.fromCharCode(...bytes.subarray(0, 12));
  function audioType(bytes) {
    const signature = headerOf(bytes);
    if (signature.startsWith('OggS')) return 'ogg';
    if (signature.startsWith('RIFF') && signature.endsWith('WAVE')) return 'wav';
    if (signature.startsWith('ID3') || (bytes[0] === 255 && (bytes[1] & 0xe6) === 0xe2)) return 'mp3';
    throw new ExportError('export.audioRequired');
  }

  // 编辑器还允许选择 FLAC、M4A。仅这两种通过浏览器解码后转为两端通用的 16 位 PCM WAV。
  function needsWav(bytes) {
    const header = headerOf(bytes);
    return header.startsWith('fLaC') || header.slice(4, 8) === 'ftyp';
  }
  function wave(buffer) {
    const { length, sampleRate, numberOfChannels: channels } = buffer;
    if (!length || channels < 1 || channels > 2) throw new ExportError('export.audioRequired');
    const size = length * channels * 2;
    if (size + 44 > 0xffffffff) throw new ExportError('export.large');
    const out = new DataView(new ArrayBuffer(44 + size));
    out.setUint32(0, 0x52494646); // RIFF
    out.setUint32(4, size + 36, true);
    out.setUint32(8, 0x57415645); // WAVE
    out.setUint32(12, 0x666d7420); // fmt
    out.setUint32(16, 16, true);
    out.setUint16(20, 1, true);
    out.setUint16(22, channels, true);
    out.setUint32(24, sampleRate, true);
    out.setUint32(28, sampleRate * channels * 2, true);
    out.setUint16(32, channels * 2, true);
    out.setUint16(34, 16, true);
    out.setUint32(36, 0x64617461); // data
    out.setUint32(40, size, true);
    for (let c = 0; c < channels; c++) {
      const samples = buffer.getChannelData(c);
      for (let i = 0; i < length; i++) {
        const value = Math.max(-32768, Math.min(32767, Math.round(samples[i] * 32768)));
        out.setInt16(44 + (i * channels + c) * 2, value, true);
      }
    }
    return new Uint8Array(out.buffer);
  }
  function pack(doc, format, bytes, options) {
    const c = chart(doc, format, audioType(bytes), options);
    const encoder = new TextEncoder();
    const files = [[c.name, encoder.encode(c.text)], [c.audio, bytes]];
    if (format === 'pez') files.push([c.background, c.cover], ['info.txt', encoder.encode(c.info)]);
    return { fileName: c.fileName, blob: zip(files) };
  }

  return { defaults, chart, needsWav, wave, pack, ExportError };
});
