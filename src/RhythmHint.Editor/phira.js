/* Phira / Re:PhiEdit 160。所有坐标都是 RPE 单位，判定线按数组下标从 0 编号。 */
(function (root, factory) {
  if (typeof module === 'object' && module.exports) module.exports = factory();
  else root.PhiraExport = factory();
})(typeof globalThis !== 'undefined' ? globalThis : this, function () {
  'use strict';

  const LINE_COUNT = 24;
  const HALF_WIDTH = 675, HALF_HEIGHT = 450;
  // 四轨取自 Light Years Away、First Town，六轨和八轨沿用 Nightingale、Distorted Fate 的间距。
  const inner = [106.58, 248.68, 390.79, 532.89];
  const choices = [0, ...[96.43, ...inner, 319.74].flatMap(x => [-x, x])].sort((a, b) => a - b);
  function positions(keys, preset = 'sample') {
    if (preset === 'sample' && [4, 6, 8].includes(keys)) {
      const right = keys === 4 ? [106.58, 319.74] : inner.slice(0, keys / 2);
      return right.map(x => -x).reverse().concat(right);
    }
    if (preset === 'compact' && keys === 4) return [-248.68, -106.58, 106.58, 248.68];
    const spacing = (preset === 'compact' ? 960 : 2 * HALF_WIDTH) / keys;
    return Array.from({ length: keys }, (_, i) => +((i - (keys - 1) / 2) * spacing).toFixed(2));
  }
  function assignments(keys, mode = 'main') {
    return Array.from({ length: keys }, (_, i) => mode === 'each' ? i : mode === 'hands' && i >= Math.ceil(keys / 2) ? 1 : 0);
  }
  function layout(keys) {
    return { x: positions(keys), lines: assignments(keys), settings: Array.from({ length: LINE_COUNT }, () => ({ y: -300, speed: 10 })) };
  }

  // 预设和自定义共用同一份检查。不要对调、排序或截断玩家设置的列。
  function validate(keys, config, ErrorType) {
    if (!Array.isArray(config?.x) || !Array.isArray(config.lines) || !Array.isArray(config.settings)
      || config.x.length !== keys || config.lines.length !== keys) throw new ErrorType('phira.layoutError');
    for (let i = 0; i < keys; i++) {
      const x = config.x[i], line = config.lines[i];
      if (!Number.isFinite(x) || Math.abs(x) > HALF_WIDTH) throw new ErrorType('phira.badX', i + 1);
      if (!Number.isInteger(line) || line < 0 || line >= LINE_COUNT) throw new ErrorType('phira.badLine', i + 1);
      const cfg = config.settings?.[line];
      if (!Number.isFinite(cfg?.y) || Math.abs(cfg.y) > HALF_HEIGHT) throw new ErrorType('phira.badY', line);
      if (!Number.isFinite(cfg.speed) || cfg.speed <= 0 || cfg.speed > 9999) throw new ErrorType('phira.badSpeed', line);
    }
  }

  function constant(value, speed = false) {
    const e = { startTime: [0, 0, 1], endTime: [1, 0, 1], start: value, end: value, linkgroup: 0 };
    if (!speed) Object.assign(e, { bezier: 0, bezierPoints: [0, 0, 0, 0], easingType: 1, easingLeft: 0, easingRight: 1 });
    return [e];
  }
  function controls(key, value) {
    return [0, 9999999].map(x => ({ x, easing: 1, [key]: value }));
  }
  function judgeLine(index, notes, config) {
    const active = notes.length > 0;
    return {
      Group: 0, Name: 'Line ' + index, Texture: 'line.png', father: -1, anchor: [0.5, 0.5],
      bpmfactor: 1, isCover: 1, isGif: false, zOrder: 0, numOfNotes: notes.length, notes,
      alphaControl: controls('alpha', 1), posControl: controls('pos', 1), sizeControl: controls('size', 1),
      skewControl: controls('skew', 0), yControl: controls('y', 1),
      eventLayers: [{
        alphaEvents: constant(active ? 255 : 0), moveXEvents: constant(0), moveYEvents: constant(active ? config.y : 0),
        rotateEvents: constant(0), speedEvents: constant(active ? config.speed : 10, true),
      }],
      extended: { inclineEvents: constant(0) },
    };
  }

  // 内置的 320 × 180 深色波形封面。直接内嵌 PNG，file:// 离线打开也能打包。
  const defaultCover = 'iVBORw0KGgoAAAANSUhEUgAAAUAAAAC0CAMAAADSOgUjAAAAFVBMVEUQEhcXGyMfJC43MTr1eClGq+WedfWsukZfAAADq0lEQVR42u3cYXOqMBCF4T1W+/9/8h2d1kFKvGRzCEhevjitusk+AgkJIRSejTjkjR9++BGHvPHDDz/ikDd++OFHHPzwww8//PDDDz/88MMPP/zwww8/8sYPP/yIQ9744YcfccgbP/zwIw5++OGHH3HIGz/88CMOeeOHH37EwQ8//PDD77D1/b5v+LX5ZQTxm/rVC+LXBohfG+Bofrf7thgnBzik3+22FCcFOKjfYx90AA53/jMDjtd+eAEHbH+tgCP2X5yAQ/b/5oDX+5YDHLP/PAO8XieCdYCDXn+8Al6vU8EqwJH8poepC3A4vx8jmQAH9HsgybQHDnX+myDJdAjvntflcqkqp/LzJUCZzoFK5jHPP/87/Ba8rgKq/HwJUKZGRMk85p9XO9yqghUmQFMrrPAAKrYHvL+vOBagsjvC7PPK5JMAVDRUeANAZXeE2auiE2DV9xb/bwVUU72adoQeBW8OqJ3y+F+ATwFUfBagDgYo046gzQF/+0nHApTpSNLK/FsBlYXfCLChPvP+XxdAVXzv3R4gE2BLfUr9PztgqZ/UACjTHqjwACqVh+OXywHKdAhrnzx6F/gHUKZzoGJMQJkaEcVnAcoEKFMrLNOpSBnAr/vW+/VleyI9/noCLrz3BPwqbL3zyP1SMh3CMvUDZWoM1ekQlukcKFNHWqbehDqdA2VqRGS6EpGpO6am3kT/VlimSzkdoz/bvWCZroUVnwXo6m/JNJig6AvYei2c7m+9nW/NAyqSgPP6dAKUaQRbpuEsRStgdhwxByjTULhM44GJ+izWS52G9GWaS5BpQFWmyTG55nbW9JMMgDKNSMs0u6joAViq735zIjJNz+bmkesn1uWZR16MkwGU6QaB5DxydcEy3ckg060dCg+gGvNZW7Bqv1fjZ787a329lMzDf5/cuoIVxwJUbA4Yse4+w7X3Ee4FWFUfB+DKcjxxNgTskdfufjsBnuk5tC/LuToBnus5vlusVBrJ72XrAnjm50j7Vmvun9cu633erBeWCfDc68DKK9Zl2gNPvo6uCCjTIXz2dYglQJnOgadfx1kAlKkROf862GVAmVrhEdYRl/3aAcdYh130awYc/jmCjYA8h7ENEL82QPxanuKL31QQv/PGwQ8//PDDDz/88MMPP/zwww8//PDDDz/88MNv2w0/8sYPP/yIQ9744YcfccgbP/zwIw5++OGHH3744Ycffvjhhx9++OGHH3njhx9+xCFv/PDDjzjkbYnzD79RPBczWRFZAAAAAElFTkSuQmCC';
  function coverImage(bytes, ErrorType) {
    if (!bytes) return { ext: 'png', bytes: Uint8Array.from(atob(defaultCover), c => c.charCodeAt(0)) };
    if (bytes.length > 24 && [137, 80, 78, 71, 13, 10, 26, 10].every((v, i) => bytes[i] === v)) return { ext: 'png', bytes };
    if (bytes.length > 4 && bytes[0] === 255 && bytes[1] === 216 && bytes[2] === 255) return { ext: 'jpg', bytes };
    throw new ErrorType('phira.badCover');
  }

  function write(data, fraction, options, ErrorType) {
    const { keys, title, artist, creator, map, notes } = data;
    const config = options.phira ?? layout(keys);
    validate(keys, config, ErrorType);
    const image = coverImage(options.cover, ErrorType);
    const id = String(Date.now()) + String(Math.floor(Math.random() * 1000)).padStart(3, '0');
    const name = id + '.json', audio = id + data.audio.slice(data.audio.lastIndexOf('.')), background = id + '.' + image.ext;
    const level = options.level || keys + 'K';
    // 音乐时长优先取实际文件。读不到时至少覆盖最后一个键的尾端。
    const length = notes.reduce((t, n) => Math.max(t, n.at / 1000 + Math.max(...n.lanes.map(l => l[1]))), 0);
    const duration = Number.isFinite(options.duration) && options.duration > 0 ? options.duration : length;
    const byLine = Array.from({ length: LINE_COUNT }, () => []);
    for (const note of fraction.note) {
      const index = config.lines[note.column];
      byLine[index].push({
        type: note.endbeat ? 2 : 1, startTime: note.beat, endTime: note.endbeat || note.beat,
        positionX: config.x[note.column], above: 1, alpha: 255, isFake: 0,
        size: 1, speed: 1, visibleTime: 999999, yOffset: 0,
      });
    }
    const chart = {
      BPMList: fraction.time.map(p => ({ bpm: p.bpm, startTime: p.beat })),
      META: {
        RPEVersion: 160, background, charter: creator, composer: artist, duration, id, illustration: '', level,
        name: title, offset: Math.round(map[0].at), song: audio,
      },
      chartTime: 0, judgeLineGroup: ['Default'], multiLineString: '', multiScale: 1,
      judgeLineList: byLine.map((list, i) => judgeLine(i, list, config.settings[i])),
    };
    const date = new Date();
    const stamp = [date.getFullYear(), date.getMonth() + 1, date.getDate(), date.getHours(), date.getMinutes(), date.getSeconds()].join('_') + '_';
    const info = [
      '#', 'Name: ' + title, 'Path: ' + id, 'Song: ' + audio, 'Picture: ' + background, 'Chart: ' + name,
      'Level: ' + level, 'Composer: ' + artist, 'Charter: ' + creator, 'LastEditTime: ' + stamp,
      'Length: ' + duration.toFixed(3), 'EditTime: 0', 'Group: Default', '',
    ].join('\r\n');
    return { name, text: JSON.stringify(chart), audio, background, cover: image.bytes, info };
  }

  return { LINE_COUNT, HALF_WIDTH, HALF_HEIGHT, choices, positions, assignments, layout, validate, write };
});
