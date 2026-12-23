/* 手序编辑器的谱面画布：时间从下往上走，判定线在下面（和游戏里音符往下落一样）；
 * 音符方向选从下往上（同游戏的上落式，state.upward）时整个上下翻过来：判定线在上面、音符从下面上来，标题行仍在最上面。
 * 中间是当前手序，右边是已打开的参考（与当前手序相同处压暗），
 * 中间那列的音符和判定处（横条和箭头的接收器、圆形的判定圈）照游戏里画；左边是小节号和波形，右边是两下之间的间隔。
 * 只负责画和点中了什么，改动由 app.js 做。 */
(function (root) {
  'use strict';

  const COLORS = {
    single: '#f57829', double: '#3d9ee0', multi: '#b273f2',
    frame: '#17181c', header: '#1b1d22', border: '#2b2e35', divider: '#24262c', gutter: '#151519',
    text: '#e9ebef', text2: '#b3b8c2', text3: '#7d838e',
    accent: '#f57829', warn: '#f2c14e', danger: '#ef5b5b', ok: '#4cc38a', alternate: '#ffd08f', dot: 'rgba(255,255,255,0.05)',
  };
  const FONT = '"Segoe UI Variable Text", "Segoe UI", "Microsoft YaHei UI", "PingFang SC", "Hiragino Sans", "Malgun Gothic", system-ui, sans-serif';
  const MONO = '"Cascadia Mono", Consolas, ui-monospace, monospace';

  const colorOf = n => n.lanes.length > 2 ? COLORS.multi : n.lanes.length > 1 ? COLORS.double : COLORS.single;

  // 游戏里四轨面板的颜色（Painter.PanelColor、LaneView、BallSkin 里的 RGB 换成十六进制），编辑器照着画
  const GAME = {
    panel: '#121214', sep: '#333338', measure: '#5c5c66', beat: '#33333b',
    keyFillLit: '#4d4d57', keyText: '#d9d9e6',
    judgeLine: '#474752', judgeFill: '#29292e', judgeRim: '#80808c', judgeInner: '#52525c', ballShadow: 'rgba(0,0,0,0.75)',
  };
  const FLASH_MS = 180; // LaneView.FlashSeconds
  const KEY_SWITCH_MS = 320; // 换键数时轨道宽度的过渡时长
  const REDUCE_MOTION = !!(root.matchMedia && root.matchMedia('(prefers-reduced-motion: reduce)').matches);
  const DOT_STEP = 22; // 背景点阵的间距（CSS 像素）

  function hexToRgb(hex) {
    const n = parseInt(hex.slice(1), 16);
    return [n >> 16 & 255, n >> 8 & 255, n & 255];
  }
  const mixAlpha = (hex, a) => { const [r, g, b] = hexToRgb(hex); return 'rgba(' + r + ',' + g + ',' + b + ',' + a + ')'; };
  /** 两个颜色按比例混（Color.Lerp）。 */
  function mixColor(a, b, t) {
    const x = hexToRgb(a), y = hexToRgb(b);
    return 'rgb(' + x.map((v, i) => Math.round(v + (y[i] - v) * t)).join(',') + ')';
  }

  function roundRect(g, x, y, w, h, r) {
    r = Math.max(0, Math.min(r, w / 2, h / 2));
    g.beginPath();
    g.moveTo(x + r, y);
    g.arcTo(x + w, y, x + w, y + h, r);
    g.arcTo(x + w, y + h, x, y + h, r);
    g.arcTo(x, y + h, x, y, r);
    g.arcTo(x, y, x + w, y, r);
    g.closePath();
  }

  function fmtTime(t) {
    const sign = t < 0 ? '-' : '';
    t = Math.abs(t);
    const m = Math.floor(t / 60), s = Math.floor(t % 60);
    return sign + m + ':' + String(s).padStart(2, '0');
  }

  const lanesOf = (n, state) => state.preview && state.preview.has(n.id) ? state.preview.get(n.id) : n.lanes;

  class ChartView {
    // 时间尺上的播放头和控制栏要显示同一毫秒，先取整再分分钟和秒。
    static clock(t) {
      const ms = Math.round(Math.abs(t) * 1000);
      const sign = t < 0 && ms ? '-' : '';
      return sign + Math.floor(ms / 60000) + ':' + ((ms % 60000) / 1000).toFixed(3).padStart(6, '0');
    }

    constructor(canvas) {
      this.canvas = canvas;
      this.g = canvas.getContext('2d');
      this.doc = null;
      this.geom = null;
      this.dpr = 1;
    }

    setDoc(doc) {
      // 换了键数（2026-12-13 用户：切换 4K、6K、8K 加过渡动画）：从原来这一列的宽度缓动过去，见 keySwitchLane
      if (this.doc && doc && this.doc.keys !== doc.keys && this.geom && !REDUCE_MOTION) this.keySwitch = { width: this.geom.main.w, t0: null, ease: 0 };
      this.doc = doc;
      this.referenceTracks = new Map();
      if (!doc) return;
      const times = new Map((doc.hits || doc.notes).map(h => [h.tile, h.time]));
      this.currentByTile = new Map(doc.notes.map(n => [n.tile, n]));
      for (const [id, map] of Object.entries(doc.refs)) {
        const rows = [];
        let maxHold = 0;
        for (const [tile, note] of map) {
          if (!times.has(tile) || !times.has(note.lastTile)) continue;
          const duration = Math.max(...note.lanes.map(l => l[1]));
          rows.push({ ...note, tile, time: times.get(tile), duration });
          maxHold = Math.max(maxHold, duration);
        }
        if (rows.length) this.referenceTracks.set(id, { rows: rows.sort((a, b) => a.time - b.time), maxHold });
      }
    }

    resize() {
      const r = this.canvas.getBoundingClientRect();
      this.dpr = Math.max(1, window.devicePixelRatio || 1);
      const w = Math.round(r.width * this.dpr), h = Math.round(r.height * this.dpr);
      if (this.canvas.width !== w) this.canvas.width = w;
      if (this.canvas.height !== h) this.canvas.height = h;
      this.w = r.width;
      this.h = r.height;
    }

    /** 各列紧挨着排成一块面板，在抽屉和检查器之间居中。 */
    layout(state) {
      const keys = this.doc ? this.doc.keys : 4;
      const rightRefs = Array.from(this.referenceTracks.keys()).filter(id => state.show[id]);
      const refPad = 0, mainPad = 0, ruler = 56;
      const left = state.leftInset, right = this.w - state.rightInset;
      // 窄屏优先保留全部可编辑轨和至少一列参考。空间不足时收起辅助列，不改显示偏好。
      const available = right - left - 24 - ruler;
      const spare = available - keys * (20 + (rightRefs.length ? 8 : 0));
      const wave = state.show.wave && state.waveform && spare >= 30 ? 30 : 0;
      const gaps = state.show.gaps && spare >= wave + 84 ? 84 : 0;
      // 轨道宽度按窗口高度定；左右放不下（抽屉和检查器都开着、窗口又不宽）就收窄
      const minRefWidth = Math.max(72, keys * Math.round(28 * state.refScale));
      const space = right - left - 24 - ruler - wave - gaps - keys * 28;
      const capacity = Math.max(1, Math.floor(space / minRefWidth));
      const start = Math.max(0, Math.min(state.refStart || 0, rightRefs.length - capacity));
      const visible = rightRefs.slice(start, start + capacity);
      const refs = visible.length;
      const fixed = mainPad * 2 + refs * refPad * 2 + ruler + wave + gaps + 24;
      const perKey = (right - left - fixed) / keys;
      const target = Math.floor(Math.max(28, Math.min(64, (this.h - 200) / 8, perKey / (1 + refs * state.refScale))));
      const lane = Math.min(this.keySwitchLane(target, keys, state), Math.max(14, Math.floor(perKey - refs * 8)));
      const refLane = Math.max(8, Math.min(Math.round(lane * state.refScale), Math.floor((perKey - lane) / Math.max(1, refs))));
      const refW = keys * refLane + refPad * 2;
      const mainW = keys * lane + mainPad * 2;
      const total = ruler + wave + mainW + gaps + refs * refW;
      let x = Math.max(left + 12, left + (right - left - total) / 2);
      const style = state.noteStyle || (state.round ? 'round' : 'bar'); // 横条、圆形、箭头（app.js 的 applyNoteStyle）
      const flow = state.flow ?? (state.upward ? 1 : 0), up = flow >= 0.5;
      const g = { lane, refLane, keys, top: 14, header: 40, s: lane / 68, sr: refLane / 68, round: style === 'round', arrow: style === 'arrow', up, dir: up ? -1 : 1 };
      g.noteTop = g.top + g.header + 6;
      // 游戏里（1080p）轨道宽 68：判定处离面板底边 47（判定圈半径 29、下面留 18），横条（重叠式）的接收器中心也在这里。
      // 从下往上时判定处离面板顶边（标题行下面）47，面板上下的范围不变；dir 是时间往后走时音符在画面上往哪边走（往下 1、往上 -1）
      g.playY = (1 - flow) * (this.h - 150) + flow * (g.noteTop + 47 * g.s);
      const blend = Math.max(0, Math.min(1, (flow - 0.2) / 0.6));
      g.upWeight = blend * blend * (3 - 2 * blend);
      g.bottom = this.h - 150 + 47 * g.s;
      g.far = up ? g.bottom : g.noteTop; // 音符从哪边出来
      g.frame = { x, w: total };
      g.references = [];
      const addReference = id => { g.references.push({ id, x, w: refW, lanesX: x + refPad }); x += refW; };
      g.ruler = { x, w: ruler }; x += ruler;
      g.wave = { x, w: wave }; x += wave;
      g.main = { x, w: mainW, lanesX: x + mainPad }; x += mainW;
      g.gaps = { x, w: gaps }; x += gaps;
      if (visible.length < rightRefs.length) g.refPage = { start, count: visible.length, total: rightRefs.length,
        x: Math.round(x + visible.length * refW / 2), y: Math.round(Math.min(this.h - 38, g.bottom + 14)) };
      visible.forEach(addReference);
      this.geom = g;
      return g;
    }

    /**
     * 换键数的过渡：当前手序这一列的总宽从换之前的宽度缓动到新键数的宽度（三次缓出），轨道跟着变宽变窄、面板随之居中，
     * 同游戏换键数时面板宽度的过渡（PanelMotion）；draw 里同时让新的音符从压暗中显出来。过渡完了返回 target。
     */
    keySwitchLane(target, keys, state) {
      const sw = this.keySwitch;
      if (!sw) return target;
      if (sw.t0 === null) sw.t0 = state.now; // 从换完后画的第一帧起算
      const p = Math.min(1, Math.max(0, (state.now - sw.t0) / KEY_SWITCH_MS));
      if (p >= 1) {
        this.keySwitch = null;
        return target;
      }
      sw.ease = root.EditorMotion ? root.EditorMotion.ease(p) : 1 - Math.pow(1 - p, 3);
      return (sw.width + (target * keys - sw.width) * sw.ease) / keys;
    }

    yAt(t, state) { return this.geom.playY - this.geom.dir * (t - state.time) * state.pxPerSec; }
    timeAt(y, state) { return state.time + this.geom.dir * (this.geom.playY - y) / state.pxPerSec; }

    laneAt(x) {
      const g = this.geom;
      return Math.floor((x - g.main.lanesX) / g.lane);
    }

    /** 点中了什么：音符（哪个键）、左边的时间尺、谱面空白处。 */
    hit(x, y, state) {
      const g = this.geom, doc = this.doc;
      if (!g || !doc) return { kind: 'none' };
      if (x >= g.ruler.x && x < g.wave.x + g.wave.w && y > g.noteTop && y < g.bottom) return { kind: 'ruler', time: this.timeAt(y, state) };
      if (x < g.main.x || x > g.main.x + g.main.w || y < g.noteTop || y > g.bottom) return { kind: 'outside' };
      const lane = this.laneAt(x);
      const t = this.timeAt(y, state), tol = Math.max(10, (g.round || g.arrow ? 25 : 8) * g.s) / state.pxPerSec;
      let best = null, bestD = Infinity;
      for (let i = this.firstVisible(t - tol - 0.001); i < doc.notes.length && doc.notes[i].time <= t + tol; i++) {
        const n = doc.notes[i];
        if (!lanesOf(n, state).some(l => l[0] === lane)) continue;
        const d = Math.abs(n.time - t);
        if (d < bestD) { best = n; bestD = d; }
      }
      if (best) return { kind: 'note', note: best, lane };
      return { kind: 'empty', time: t, lane };
    }

    firstVisible(t, notes = this.doc.notes) {
      let lo = 0, hi = notes.length;
      while (lo < hi) { const mid = (lo + hi) >> 1; if (notes[mid].time < t) lo = mid + 1; else hi = mid; }
      return lo;
    }

    draw(state) {
      const g = this.g, dpr = this.dpr;
      g.setTransform(dpr, 0, 0, dpr, 0, 0);
      g.clearRect(0, 0, this.w, this.h);
      this.drawDots(state);
      if (!this.doc) return;
      const geo = this.layout(state);
      this.drawFrame(state);
      const weight = geo.up ? geo.upWeight : 1 - geo.upWeight;
      if (weight < 1) {
        // 只在转向中段画另一侧。键位与音符保持原比例，坐标换算一直使用当前判定线。
        const other = { ...geo, up: !geo.up, dir: -geo.dir, far: geo.up ? geo.noteTop : geo.bottom };
        this.drawStream(state, other, 1 - weight);
      }
      this.drawStream(state, geo, weight);
      this.drawPlayhead(state);
      if (state.box) this.drawBox(state.box);
    }

    drawStream(state, geo, weight) {
      const g = this.g;
      this.geom = geo;
      g.save();
      g.globalAlpha = weight;
      if (weight < 1) {
        const clip = 47 * geo.s;
        const top = geo.up ? geo.playY - clip : geo.noteTop - 6;
        const bottom = geo.up ? geo.bottom : geo.playY + clip;
        g.beginPath();
        g.rect(0, top, this.w, bottom - top);
        g.clip();
      }
      const ta = this.timeAt(geo.bottom + 20, state), tb = this.timeAt(geo.noteTop - 20, state); // 从下往上时上面是过去
      const t0 = Math.min(ta, tb), t1 = Math.max(ta, tb);

      for (const col of geo.references) this.drawReference(col, col.id, state, t0, t1);
      this.drawMain(state, t0, t1);
      if (this.keySwitch) { // 换键数的过渡：新键数的这一列从压暗中显出来
        g.fillStyle = 'rgba(18,18,20,' + (0.75 * (1 - this.keySwitch.ease)).toFixed(3) + ')';
        g.fillRect(geo.main.x, geo.noteTop - 6, geo.main.w, geo.bottom - geo.noteTop + 6);
      }
      this.drawRuler(state, t0, t1);
      if (geo.wave.w) this.drawWave(state);
      if (geo.gaps.w) this.drawGaps(state, t0, t1);
      g.restore();
    }

    /** 背景点阵：跟着谱面滚动。一格一个点画成小图块，整块铺一次（原来每帧画约 4000 个小方块）。 */
    drawDots(state) {
      const dots = this.dotTile();
      if (!dots) return;
      const g = this.g, step = DOT_STEP, k = dots.scale;
      const flow = state.flow ?? (state.upward ? 1 : 0);
      const x0 = state.leftInset % step, y0 = (1 - 2 * flow) * ((state.time * state.pxPerSec) % step);
      g.save();
      g.translate(x0, y0); // 图块的原点就是一个点
      g.scale(k, k);
      g.fillStyle = dots.pattern;
      g.fillRect(0, -y0 / k, (this.w - x0) / k, this.h / k);
      g.restore();
    }

    /** 点阵的小图块按屏幕像素画（像素比变了重画），铺的时候缩回一格 DOT_STEP 宽。没有离屏画布时不画点阵。 */
    dotTile() {
      if (this.dots && this.dots.dpr === this.dpr) return this.dots;
      const doc = root.document, size = Math.max(1, Math.round(DOT_STEP * this.dpr));
      if (!doc || !doc.createElement) return null;
      const tile = doc.createElement('canvas');
      tile.width = tile.height = size;
      const tg = tile.getContext('2d');
      tg.fillStyle = COLORS.dot;
      tg.fillRect(0, 0, 1.5 * this.dpr, 1.5 * this.dpr);
      this.dots = { dpr: this.dpr, pattern: this.g.createPattern(tile, 'repeat'), scale: DOT_STEP / size };
      return this.dots;
    }

    /** 整块面板：一张卡片、一行标题，轨道列是游戏面板的底色，时间尺、波形、间隔这几列稍亮，列之间细线隔开。 */
    drawFrame(state) {
      const g = this.g, geo = this.geom, x = geo.frame.x, w = geo.frame.w, y = geo.top, h = geo.bottom - geo.top + 10;
      g.save();
      g.shadowColor = 'rgba(0,0,0,0.5)';
      g.shadowBlur = 28;
      g.shadowOffsetY = 10;
      roundRect(g, x, y, w, h, 12);
      g.fillStyle = COLORS.frame;
      g.fill();
      g.restore();

      g.save();
      roundRect(g, x, y, w, h, 12);
      g.clip();
      g.fillStyle = COLORS.header;
      g.fillRect(x, y, w, geo.header);
      const bodyY = y + geo.header;
      for (const col of [geo.main, ...geo.references]) { g.fillStyle = GAME.panel; g.fillRect(col.x, bodyY, col.w, h - geo.header); }
      for (const col of [geo.ruler, geo.wave, geo.gaps]) if (col.w) { g.fillStyle = COLORS.gutter; g.fillRect(col.x, bodyY, col.w, h - geo.header); }
      g.fillStyle = COLORS.divider;
      g.fillRect(x, bodyY - 1, w, 1);
      const edges = [geo.main.x, geo.main.x + geo.main.w, ...geo.references.map(c => c.x)];
      for (const e of edges) if (e) g.fillRect(Math.round(e), bodyY, 1, h - geo.header);
      g.restore();

      roundRect(g, x + 0.5, y + 0.5, w - 1, h - 1, 12);
      g.strokeStyle = COLORS.border;
      g.stroke();

      // 标题：像 ComfyUI 节点的标题栏，每列一个
      const title = (col, text, dot, sub) => {
        if (!col) return;
        g.save();
        g.beginPath();
        g.rect(col.x, y, col.w, geo.header);
        g.clip();
        g.fillStyle = dot;
        g.beginPath();
        g.arc(col.x + 14, y + geo.header / 2, 3.5, 0, Math.PI * 2);
        g.fill();
        g.fillStyle = COLORS.text;
        g.font = '600 12.5px ' + FONT;
        g.textAlign = 'left';
        g.textBaseline = 'middle';
        g.fillText(text, col.x + 24, y + geo.header / 2);
        if (sub && col.w > 200) {
          g.fillStyle = COLORS.text3;
          g.font = '11px ' + FONT;
          g.textAlign = 'right';
          g.fillText(sub, col.x + col.w - 12, y + geo.header / 2);
        }
        g.restore();
      };
      title(geo.main, state.t('col.current'), COLORS.accent, state.t('col.left') + ' · ' + state.t('col.right'));
      for (const col of geo.references)
        title(col, root.FingeringModel.referenceName(col.id, state.t), root.FingeringModel.referenceColor(col.id));
    }

    /** 游戏里一个音符（横条、圆形或箭头）：x 是这条轨道的左边，lw 轨道宽，s 是相对 1080p 的缩放，lane 定箭头的方向。 */
    gameNote(x, lw, s, y, color, lane) {
      const g = this.g;
      if (this.geom.arrow) {
        // 同游戏 LaneView：箭头边长 60、白边 3（1080p、4K 轨道宽 68 时）
        const size = 60 * s, cx = x + lw / 2;
        root.ArrowSprites.draw(g, 'note', root.ArrowSprites.direction(this.geom.keys, lane), color, cx, y, size, 3 * s, this.dpr);
        return { x: cx - size / 2, y: y - size / 2, w: size, h: size, round: true, arrow: true, s };
      }
      if (this.geom.round) {
        const r = 25 * s, rim = Math.max(1, 3 * s), cx = x + lw / 2;
        g.fillStyle = GAME.ballShadow;
        g.beginPath();
        g.arc(cx, y, r + rim / 2, 0, Math.PI * 2);
        g.fill();
        g.fillStyle = color;
        g.beginPath();
        g.arc(cx, y, r, 0, Math.PI * 2);
        g.fill();
        g.strokeStyle = '#ffffff';
        g.lineWidth = rim;
        g.beginPath();
        g.arc(cx, y, r - rim / 2, 0, Math.PI * 2);
        g.stroke();
        g.lineWidth = 1;
        return { x: cx - r, y: y - r, w: r * 2, h: r * 2, round: true, s };
      }
      const inset = 6 * s, w = lw - inset * 2, h = Math.max(5, 16 * s), bx = x + inset, line = Math.max(1, 2 * s);
      roundRect(g, bx, y - h / 2, w, h, 4 * s);
      g.fillStyle = color;
      g.fill();
      roundRect(g, bx + line / 2, y - h / 2 + line / 2, w - line, h - line, 3 * s);
      g.strokeStyle = 'rgba(255,255,255,0.85)';
      g.lineWidth = line;
      g.stroke();
      g.lineWidth = 1;
      return { x: bx, y: y - h / 2, w, h, round: false, s };
    }

    /**
     * 游戏里的长按尾巴（横条：半宽、六成透明；圆形：和球一样宽的胶囊；箭头：比箭头窄的胶囊，半宽 19）。
     * y 是头、y1 是尾：从上往下时尾巴在头的上面，从下往上时在下面。
     */
    gameHold(x, lw, s, y, y1, color) {
      const g = this.g;
      if (this.geom.round || this.geom.arrow) {
        const r = (this.geom.arrow ? 19 : 25) * s, rim = Math.max(1, 3 * s), w = 2 * (r - rim / 2), cx = x + lw / 2;
        // 胶囊的圆头包住尾巴那一端
        const top = y1 < y ? y1 - w / 2 : y, h = (y1 < y ? y : y1 + w / 2) - top, radius = Math.min(w, h) / 2;
        roundRect(g, cx - w / 2, top, w, h, radius);
        g.fillStyle = mixColor(color, GAME.panel, 0.55);
        g.fill();
        g.strokeStyle = color;
        g.lineWidth = rim;
        g.stroke();
        g.lineWidth = 1;
        return;
      }
      const inset = 6 * s, w = lw - inset * 2, alpha = g.globalAlpha;
      g.globalAlpha = alpha * 0.6;
      roundRect(g, x + inset + w * 0.25, Math.min(y, y1), w * 0.5, Math.abs(y - y1), 3 * s);
      g.fillStyle = color;
      g.fill();
      g.globalAlpha = alpha;
    }

    /** 轨道分隔线（2 像素）和节拍线（小节 2 像素、拍 1 像素），和游戏一样；end 是画到哪里。 */
    gameLanes(col, lw, s, state, t0, t1, end) {
      const g = this.g, geo = this.geom, keys = geo.keys, width = lw * keys;
      g.save();
      g.beginPath();
      g.rect(col.x, geo.noteTop - 6, col.w, end - geo.noteTop + 6);
      g.clip();
      this.drawLoop(col, width, state);
      g.fillStyle = GAME.sep;
      const sep = Math.max(1, 2 * s);
      // 和游戏一样轨道铺满整列，最外侧两条贴着边画在里面
      for (let i = 0; i <= keys; i++) g.fillRect(Math.min(Math.max(col.lanesX + i * lw - sep / 2, col.lanesX), col.lanesX + width - sep), geo.noteTop - 6, sep, end - geo.noteTop + 6);
      if (state.show.beats) {
        for (const b of this.doc.beats) {
          if (b.time < t0) continue;
          if (b.time > t1) break;
          const y = this.yAt(b.time, state), h = Math.max(1, (b.measure ? 2 : 1) * s);
          g.fillStyle = b.measure ? GAME.measure : GAME.beat;
          g.fillRect(col.lanesX, y - h / 2, width, h);
        }
      }
      g.restore();
    }

    drawLoop(col, width, state) {
      const loop = state.loop;
      if (loop.a === null && loop.b === null) return;
      const g = this.g, geo = this.geom;
      const a = loop.a !== null ? loop.a : -1e9, b = loop.b !== null ? loop.b : 1e9;
      const ya = this.yAt(a, state), yb = this.yAt(b, state), y0 = Math.min(ya, yb), y1 = Math.max(ya, yb);
      g.fillStyle = loop.on ? 'rgba(245,120,41,0.08)' : 'rgba(255,255,255,0.03)';
      g.fillRect(col.lanesX, Math.max(geo.noteTop - 6, y0), width, Math.min(geo.bottom, y1) - Math.max(geo.noteTop - 6, y0));
    }

    /**
     * 音符画在哪一段里（[上沿, 下沿]）：横条过了判定处只画到接收器的外沿（高 24 × s 的一半），不盖住接收器外侧的键名
     * （游戏里按到就消失，编辑器暂停时刚过去的音符还在）；圆形、箭头样式落进判定圈，画到面板边上。从下往上时整个翻过来。
     */
    noteClip(s) {
      const geo = this.geom, whole = geo.round || geo.arrow;
      if (geo.up) return [whole ? geo.noteTop - 6 : geo.playY - 12 * s, geo.bottom];
      return [geo.noteTop - 6, whole ? geo.bottom : geo.playY + 12 * s];
    }

    /** 编辑器自己的标记画在音符外面一圈：选中（白色、轻轻呼吸）、连按（红）、自动补齐（黄虚线）。 */
    mark(box, color, dashed, width) {
      const g = this.g, pad = 3 * box.s + 1;
      if (dashed) g.setLineDash([4, 3]);
      g.strokeStyle = color;
      g.lineWidth = width;
      if (box.round) {
        g.beginPath();
        g.arc(box.x + box.w / 2, box.y + box.h / 2, box.w / 2 + pad, 0, Math.PI * 2);
      } else roundRect(g, box.x - pad, box.y - pad, box.w + pad * 2, box.h + pad * 2, 5 * box.s + pad);
      g.stroke();
      g.setLineDash([]);
      g.lineWidth = 1;
    }

    /** 参考列：一样的游戏画法缩小；和当前手序一样的压暗，不一样的照常亮着。 */
    drawReference(col, which, state, t0, t1) {
      const g = this.g, geo = this.geom, lw = geo.refLane, s = geo.sr;
      const weight = g.globalAlpha;
      const { rows, maxHold } = this.referenceTracks.get(which);
      this.gameLanes(col, lw, s, state, t0, t1, geo.bottom);
      // 和中间一样：横条画到接收器外沿为止，圆形样式落进判定圈、画到面板边上
      const [clipTop, clipBottom] = this.noteClip(s);
      g.save();
      g.beginPath();
      g.rect(col.x, clipTop, col.w, clipBottom - clipTop);
      g.clip();
      for (let i = this.firstVisible(t0 - maxHold, rows); i < rows.length && rows[i].time <= t1; i++) {
        const r = rows[i], n = this.currentByTile.get(r.tile);
        if (r.time + r.duration < t0) continue;
        const lanes = n && lanesOf(n, state);
        const differs = !n || r.lastTile !== n.lastTile || r.lanes.length !== lanes.length
          || r.lanes.some(([key, hold], j) => key !== lanes[j][0] || hold !== lanes[j][1]);
        const y = this.yAt(r.time, state), color = colorOf(r);
        g.globalAlpha = weight * (differs ? 1 : 0.22);
        for (const [lane, hold] of r.lanes) if (hold > 0) this.gameHold(col.lanesX + lane * lw, lw, s, y, this.yAt(r.time + hold, state), color);
        for (const [lane] of r.lanes) this.gameNote(col.lanesX + lane * lw, lw, s, y, color, lane);
      }
      g.globalAlpha = weight;
      g.restore();
      // 参考列也有一条判定线，和中间对齐
      g.fillStyle = 'rgba(0,0,0,0.7)';
      g.fillRect(col.lanesX, geo.playY - 4 * s, lw * geo.keys, 8 * s);
      g.fillStyle = 'rgba(255,255,255,0.75)';
      g.fillRect(col.lanesX, geo.playY - Math.max(1, 2 * s), lw * geo.keys, Math.max(2, 4 * s));
    }

    drawMain(state, t0, t1) {
      const g = this.g, geo = this.geom, doc = this.doc, lw = geo.lane, col = geo.main, s = geo.s, width = lw * geo.keys;
      const weight = g.globalAlpha;
      this.gameLanes(col, lw, s, state, t0, t1, geo.bottom);

      // 判定处：横条样式先画命中光柱（从接收器往音符来的方向淡出）再画接收器，圆形样式是判定圈，箭头样式是空心箭头接收器；音符压在上面（同游戏）
      if (geo.arrow) this.drawArrowReceptors(state);
      else if (!geo.round) {
        for (let lane = 0; lane < geo.keys; lane++) {
          const f = state.flash[lane], a = f ? 1 - (state.now - f.t) / FLASH_MS : 0;
          if (a <= 0) continue;
          const h = 200 * s, tip = geo.playY - geo.dir * h, grad = g.createLinearGradient(0, geo.playY, 0, tip);
          grad.addColorStop(0, mixAlpha(f.color, 0.45 * a));
          grad.addColorStop(1, mixAlpha(f.color, 0));
          g.fillStyle = grad;
          g.fillRect(col.lanesX + lane * lw, Math.min(geo.playY, tip), lw, h);
        }
        this.drawBarReceptors(state);
      } else this.drawJudgeCircles(state);

      // 音符：横条落进接收器、画到接收器外沿为止，圆形样式落进判定圈、画到面板边上
      const [clipTop, clipBottom] = this.noteClip(s);
      g.save();
      g.beginPath();
      g.rect(col.x, clipTop, col.w, clipBottom - clipTop);
      g.clip();

      const heads = [];
      for (let i = this.firstVisible(t0 - 30); i < doc.notes.length && doc.notes[i].time <= t1; i++) {
        const n = doc.notes[i], lanes = lanesOf(n, state);
        const hold = lanes.reduce((m, l) => Math.max(m, l[1]), 0);
        if (n.time + hold < t0) continue;
        heads.push([n, lanes]);
      }
      const past = state.time - 0.02;
      for (const [n, lanes] of heads) {
        const y = this.yAt(n.time, state), color = colorOf({ lanes });
        g.globalAlpha = weight * (state.playing && n.time < past ? 0.4 : 1);
        for (const [lane, hold] of lanes) if (hold > 0) this.gameHold(col.lanesX + lane * lw, lw, s, y, this.yAt(n.time + hold, state), color);
        g.globalAlpha = weight;
        if (state.show.ghost && n.orig.map(l => l[0]).join() !== lanes.map(l => l[0]).join()) {
          g.setLineDash([3, 3]);
          g.strokeStyle = 'rgba(255,255,255,0.35)';
          for (const [lane] of n.orig) {
            if (lanes.some(l => l[0] === lane)) continue;
            if (geo.arrow) { // 箭头没有现成的虚线路径：画一圈半透明的轮廓
              const alpha = g.globalAlpha;
              g.globalAlpha = alpha * 0.35;
              root.ArrowSprites.draw(g, 'ring', root.ArrowSprites.direction(geo.keys, lane), '#ffffff', col.lanesX + lane * lw + lw / 2, y, 60 * s, Math.max(1, 2 * s), this.dpr);
              g.globalAlpha = alpha;
              continue;
            }
            if (geo.round) {
              g.beginPath();
              g.arc(col.lanesX + lane * lw + lw / 2, y, 25 * s, 0, Math.PI * 2);
            } else roundRect(g, col.lanesX + lane * lw + 6 * s, y - 8 * s, lw - 12 * s, 16 * s, 4 * s);
            g.stroke();
          }
          g.setLineDash([]);
        }
      }

      // 圆形、箭头样式从远到近画（近的压在上面），和游戏一样
      const order = geo.round || geo.arrow ? heads.slice().reverse() : heads;
      for (const [n, lanes] of order) {
        const y = this.yAt(n.time, state), color = colorOf({ lanes });
        const selected = state.selection.has(n.id), hover = state.hover === n.id;
        // 换轨动画：从改之前的轨道滑过来（按轨道顺序一一对应）
        const anim = state.anims && state.anims.get(n.id);
        let progress = 1;
        if (anim) {
          progress = Math.min(1, (state.now - anim.t0) / 170);
          if (progress >= 1) state.anims.delete(n.id);
        }
        const ease = root.EditorMotion ? root.EditorMotion.ease(progress) : 1 - Math.pow(1 - progress, 3);
        const from = anim && progress < 1 ? anim.from.map(l => l[0]).sort((a, b) => a - b) : null;
        g.globalAlpha = weight * (state.playing && n.time < past ? 0.4 : 1);
        for (let k = 0; k < lanes.length; k++) {
          const to = col.lanesX + lanes[k][0] * lw;
          const start = from ? col.lanesX + from[k] * lw : to;
          const box = this.gameNote(start + (to - start) * ease, lw, s, y, color, lanes[k][0]);
          if (hover && !selected) {
            g.fillStyle = 'rgba(255,255,255,0.18)';
            if (box.arrow) {
              const alpha = g.globalAlpha;
              g.globalAlpha = alpha * 0.18;
              root.ArrowSprites.draw(g, 'fill', root.ArrowSprites.direction(geo.keys, lanes[k][0]), '#ffffff', box.x + box.w / 2, y, box.w, 0, this.dpr);
              g.globalAlpha = alpha;
            } else if (box.round) { g.beginPath(); g.arc(box.x + box.w / 2, y, box.w / 2, 0, Math.PI * 2); g.fill(); }
            else { roundRect(g, box.x, box.y, box.w, box.h, 4 * s); g.fill(); }
          }
          if (selected) {
            g.save();
            g.shadowColor = 'rgba(255,255,255,0.7)';
            g.shadowBlur = 12;
            this.mark(box, 'rgba(255,255,255,' + (0.72 + 0.28 * Math.sin(state.now / 260)) + ')', false, 2); // 选中的轻轻呼吸
            g.restore();
          } else if (n.auto) this.mark(box, COLORS.warn, true, 1.5);
        }
        g.globalAlpha = weight;
        if (n.orig.map(l => l[0]).join() !== lanes.map(l => l[0]).join()) {
          g.fillStyle = COLORS.ok;
          g.beginPath();
          g.arc(col.lanesX + width + 4, y, 2.5, 0, Math.PI * 2);
          g.fill();
        }
      }
      g.restore();
    }

    /**
     * 横条样式的判定处（重叠式，同游戏 LaneView.DrawBarReceptors）：一条细线串起各条轨道的接收器，
     * 接收器是比横条宽 6、高 8 的同形框（深色底、灰色描边），横条中心到点时落在框中心；键名写在框下面（从下往上时写在上面）。
     * 播放时命中染上音符颜色、描边往外扩一下，编辑时按轨道键亮一下（底色变亮、描边变白）。
     */
    drawBarReceptors(state) {
      const g = this.g, geo = this.geom, s = geo.s, lw = geo.lane, col = geo.main, keys = geo.keys;
      const labels = state.labels || this.doc.keyLabels;
      const h = 24 * s, inset = 3 * s, radius = 5 * s, rim = Math.max(1, 2 * s);
      const size = Math.max(9, Math.round(14 * s)); // 编辑器的轨道比游戏窄时字不小于 9 像素
      g.fillStyle = GAME.judgeLine;
      g.fillRect(col.lanesX, geo.playY - s, lw * keys, 2 * s);
      for (let lane = 0; lane < keys; lane++) {
        const x = col.lanesX + lane * lw + inset, w = lw - inset * 2, y = geo.playY - h / 2;
        const lit = state.press[lane] !== undefined && state.now - state.press[lane] < 140;
        const f = state.flash[lane], a = f ? Math.max(0, 1 - (state.now - f.t) / FLASH_MS) : 0;
        roundRect(g, x, y, w, h, radius);
        g.fillStyle = lit ? GAME.keyFillLit : GAME.judgeFill;
        g.fill();
        if (a > 0) {
          g.fillStyle = mixAlpha(f.color, 0.55 * a);
          g.fill();
        }
        g.lineWidth = rim;
        roundRect(g, x + rim / 2, y + rim / 2, w - rim, h - rim, radius - rim / 2);
        g.strokeStyle = lit ? '#ffffff' : GAME.judgeRim;
        g.stroke();
        if (a > 0) {
          const grow = 5 * s * (1 - a);
          roundRect(g, x - grow + rim / 2, y - grow + rim / 2, w + grow * 2 - rim, h + grow * 2 - rim, radius + grow);
          g.strokeStyle = mixAlpha(f.color, a);
          g.stroke();
        }
        g.lineWidth = 1;
        g.fillStyle = GAME.keyText;
        g.font = '700 ' + size + 'px ' + FONT;
        g.textAlign = 'center';
        g.textBaseline = 'middle';
        g.fillText(labels[lane] || String(lane + 1), x + w / 2, geo.up ? y - 2 * s - size * 0.7 : y + h + 2 * s + size * 0.7, w - 2);
      }
    }

    /**
     * 箭头样式的判定区（同游戏 LaneView.DrawReceptors）：一条细线串起各条轨道的接收器（空心箭头，边长 66、轮廓粗 3，方向同音符），
     * 按键时底色变亮、轮廓变白，命中时整个染上音符颜色、轮廓往外扩一下；键名写在接收器中间。
     */
    drawArrowReceptors(state) {
      const g = this.g, geo = this.geom, s = geo.s, lw = geo.lane, col = geo.main, keys = geo.keys, A = root.ArrowSprites;
      const labels = state.labels || this.doc.keyLabels, size = 66 * s, rim = 3 * s, font = Math.max(9, Math.round(15 * s));
      g.fillStyle = GAME.judgeLine;
      g.fillRect(col.lanesX, geo.playY - s, lw * keys, 2 * s);
      const alpha = g.globalAlpha;
      for (let lane = 0; lane < keys; lane++) {
        const cx = col.lanesX + lane * lw + lw / 2, cy = geo.playY, deg = A.direction(keys, lane);
        const lit = state.press[lane] !== undefined && state.now - state.press[lane] < 140;
        const f = state.flash[lane], a = f ? Math.max(0, 1 - (state.now - f.t) / FLASH_MS) : 0;
        A.draw(g, 'fill', deg, lit ? GAME.keyFillLit : GAME.judgeFill, cx, cy, size, rim, this.dpr);
        A.draw(g, 'ring', deg, lit ? '#ffffff' : GAME.judgeRim, cx, cy, size, rim, this.dpr);
        if (a > 0) {
          g.globalAlpha = alpha * 0.55 * a;
          A.draw(g, 'fill', deg, f.color, cx, cy, size, rim, this.dpr);
          g.globalAlpha = alpha * a;
          A.draw(g, 'ring', deg, f.color, cx, cy, size, rim, this.dpr, 1 + 0.3 * (1 - a));
          g.globalAlpha = alpha;
        }
        g.fillStyle = GAME.keyText;
        g.font = '700 ' + font + 'px ' + FONT;
        g.textAlign = 'center';
        g.textBaseline = 'middle';
        g.fillText(labels[lane] || String(lane + 1), cx, cy + 1, size * 0.64);
      }
    }

    /** 圆形样式的判定区：一条细线串起四个判定圈（深色底、外圈和内圈），命中时染色、外圈扩散，按键时变亮。 */
    drawJudgeCircles(state) {
      const g = this.g, geo = this.geom, s = geo.s, lw = geo.lane, col = geo.main, keys = geo.keys;
      const labels = state.labels || this.doc.keyLabels, r = 29 * s, rim = 3 * s;
      g.fillStyle = GAME.judgeLine;
      g.fillRect(col.lanesX, geo.playY - s, lw * keys, 2 * s);
      for (let lane = 0; lane < keys; lane++) {
        const f = state.flash[lane], a = f ? 1 - (state.now - f.t) / FLASH_MS : 0;
        if (a <= 0) continue;
        const cx = col.lanesX + lane * lw + lw / 2, glow = g.createRadialGradient(cx, geo.playY, 0, cx, geo.playY, r * 2.2);
        glow.addColorStop(0, mixAlpha(f.color, 0.7 * a));
        glow.addColorStop(1, mixAlpha(f.color, 0));
        g.fillStyle = glow;
        g.fillRect(cx - r * 2.2, geo.playY - r * 2.2, r * 4.4, r * 4.4);
      }
      for (let lane = 0; lane < keys; lane++) {
        const cx = col.lanesX + lane * lw + lw / 2, cy = geo.playY;
        const lit = state.press[lane] !== undefined && state.now - state.press[lane] < 140;
        const f = state.flash[lane], a = f ? Math.max(0, 1 - (state.now - f.t) / FLASH_MS) : 0;
        g.fillStyle = lit ? GAME.keyFillLit : GAME.judgeFill;
        g.beginPath();
        g.arc(cx, cy, r, 0, Math.PI * 2);
        g.fill();
        g.lineWidth = rim;
        g.strokeStyle = lit ? '#ffffff' : GAME.judgeRim;
        g.beginPath();
        g.arc(cx, cy, r - rim / 2, 0, Math.PI * 2);
        g.stroke();
        g.lineWidth = rim * 0.75;
        g.strokeStyle = GAME.judgeInner;
        g.beginPath();
        g.arc(cx, cy, r * 36 / 46, 0, Math.PI * 2);
        g.stroke();
        if (a > 0) {
          g.fillStyle = mixAlpha(f.color, 0.55 * a);
          g.beginPath();
          g.arc(cx, cy, r, 0, Math.PI * 2);
          g.fill();
          g.lineWidth = rim;
          g.strokeStyle = mixAlpha(f.color, a);
          g.beginPath();
          g.arc(cx, cy, r + r * 14 / 46 * (1 - a), 0, Math.PI * 2);
          g.stroke();
        }
        g.lineWidth = 1;
        g.fillStyle = GAME.keyText;
        g.font = '700 ' + Math.round(20 * s) + 'px ' + FONT;
        g.textAlign = 'center';
        g.textBaseline = 'middle';
        g.fillText(labels[lane] || String(lane + 1), cx, cy + 1, r * 1.6);
      }
    }

    drawRuler(state, t0, t1) {
      const g = this.g, geo = this.geom, doc = this.doc, col = geo.ruler;
      g.save();
      g.beginPath();
      g.rect(col.x, geo.noteTop - 6, col.w + geo.wave.w, geo.bottom - geo.noteTop + 6);
      g.clip();
      g.textAlign = 'right';
      g.textBaseline = 'middle';
      const dir = geo.dir; // 越往后越往上（从上往下）或越往下（从下往上）
      let measure = 0, lastY = dir * Infinity;
      for (const b of doc.beats) {
        if (b.measure) measure++;
        if (b.time < t0 || !b.measure) continue;
        if (b.time > t1) break;
        const y = this.yAt(b.time, state);
        g.fillStyle = 'rgba(255,255,255,0.08)';
        g.fillRect(col.x + col.w - 6, y - 0.5, 6, 1);
        if ((lastY - y) * dir < 30) continue;
        lastY = y;
        g.fillStyle = COLORS.text2;
        g.font = '600 11px ' + MONO;
        g.fillText(String(measure), col.x + col.w - 10, y - 6);
        g.fillStyle = COLORS.text3;
        g.font = '10px ' + MONO;
        g.fillText(fmtTime(b.time), col.x + col.w - 10, y + 7);
      }
      if (!doc.beats.length) {
        // 没有节拍线（打开的是文件）：每秒标一次
        for (let s = Math.ceil(t0); s <= t1; s++) {
          g.fillStyle = COLORS.text3;
          g.font = '10px ' + MONO;
          g.fillText(fmtTime(s), col.x + col.w - 10, this.yAt(s, state));
        }
      }
      const loop = state.loop;
      for (const [t, label] of [[loop.a, 'A'], [loop.b, 'B']]) {
        if (t === null) continue;
        const y = this.yAt(t, state);
        g.fillStyle = COLORS.accent;
        roundRect(g, col.x + 6, y - 8, 16, 16, 4);
        g.fill();
        g.fillStyle = '#1a0d03';
        g.font = '700 10px ' + MONO;
        g.textAlign = 'center';
        g.fillText(label, col.x + 14, y + 0.5);
        g.textAlign = 'right';
      }
      g.restore();
    }

    drawWave(state) {
      const audio = state.waveform;
      if (!audio || !audio.peaks.length || !audio.perSecond) return;
      const g = this.g, geo = this.geom, col = geo.wave, offset = state.audioOffset;
      const cx = col.x + col.w / 2, half = col.w / 2 - 4;
      g.save();
      g.beginPath();
      g.rect(col.x, geo.noteTop - 6, col.w, geo.bottom - geo.noteTop + 6);
      g.clip();
      const step = Math.max(1, Math.floor(audio.perSecond / state.pxPerSec));
      for (let y = geo.noteTop - 6; y < geo.bottom; y += 2) {
        const t = this.timeAt(y, state) + offset;
        const i = Math.floor(t * audio.perSecond);
        if (i < 0 || i >= audio.peaks.length) continue;
        let v = 0;
        for (let k = 0; k < step && i + k < audio.peaks.length; k++) v = Math.max(v, audio.peaks[i + k]);
        const w = (v / 255) * half;
        g.fillStyle = (y - geo.playY) * geo.dir > 0 ? 'rgba(245,120,41,0.5)' : 'rgba(170,180,200,0.32)'; // 判定线另一边（已经过去的）染橙色
        g.fillRect(cx - w, y, w * 2, 1.5);
      }
      g.restore();
    }

    drawGaps(state, t0, t1) {
      const g = this.g, geo = this.geom, doc = this.doc, col = geo.gaps, model = root.FingeringModel;
      g.save();
      g.beginPath();
      g.rect(col.x, geo.noteTop - 6, col.w, geo.bottom - geo.noteTop + 6);
      g.clip();
      g.textAlign = 'left';
      g.textBaseline = 'middle';
      const dir = geo.dir; // 后一个音符在前一个的上面（从上往下）或下面（从下往上）
      let lastY = dir * Infinity;
      for (let i = Math.max(1, this.firstVisible(t0)); i < doc.notes.length && doc.notes[i - 1].time <= t1; i++) {
        const a = doc.notes[i - 1], b = doc.notes[i];
        const ya = this.yAt(a.time, state), yb = this.yAt(b.time, state), span = (ya - yb) * dir;
        if (span < 13) continue;
        const y = (ya + yb) / 2;
        if ((lastY - y) * dir < 13) continue;
        lastY = y;
        const gap = b.start - a.start;
        g.fillStyle = COLORS.text3;
        g.font = '10.5px ' + MONO;
        const value = model.noteValue(doc, b.start, gap);
        g.fillText(Math.round(gap * 1000) + (value ? ' · ' + value : ''), col.x + 12, y);
        g.fillStyle = 'rgba(255,255,255,0.09)';
        g.fillRect(col.x + 5, Math.min(ya, yb) + 3, 1, span - 6);
      }
      g.restore();
    }

    /** 播放头：时间尺和间隔列里是橙线，轨道里是游戏的判定线。 */
    drawPlayhead(state) {
      const g = this.g, geo = this.geom;
      g.save();
      g.shadowColor = 'rgba(245,120,41,0.8)';
      g.shadowBlur = 8;
      g.fillStyle = COLORS.accent;
      g.fillRect(geo.ruler.x, geo.playY - 1, geo.ruler.w + geo.wave.w, 2);
      if (geo.gaps.w) g.fillRect(geo.gaps.x, geo.playY - 1, geo.gaps.w, 2);
      g.restore();
      const label = ChartView.clock(state.time);
      g.font = '600 10.5px ' + MONO;
      const w = g.measureText(label).width + 12;
      roundRect(g, geo.ruler.x + geo.ruler.w - w - 4, geo.playY - 9, w, 18, 9);
      g.fillStyle = COLORS.accent;
      g.fill();
      g.fillStyle = '#1a0d03';
      g.textAlign = 'center';
      g.textBaseline = 'middle';
      g.fillText(label, geo.ruler.x + geo.ruler.w - w / 2 - 4, geo.playY + 0.5);
    }

    drawBox(box) {
      const g = this.g;
      const x = Math.min(box.x0, box.x1), y = Math.min(box.y0, box.y1), w = Math.abs(box.x1 - box.x0), h = Math.abs(box.y1 - box.y0);
      g.fillStyle = 'rgba(245,120,41,0.08)';
      g.fillRect(x, y, w, h);
      g.strokeStyle = 'rgba(245,120,41,0.8)';
      g.setLineDash([4, 3]);
      g.strokeRect(x + 0.5, y + 0.5, w, h);
      g.setLineDash([]);
    }

    /** 框里的音符（只看当前手序那一列）。 */
    notesInBox(box, state) {
      const geo = this.geom, doc = this.doc;
      const x0 = Math.min(box.x0, box.x1), x1 = Math.max(box.x0, box.x1);
      const t0 = this.timeAt(box.y0, state), t1 = this.timeAt(box.y1, state), ta = Math.min(t0, t1), tb = Math.max(t0, t1);
      const out = [];
      for (let i = this.firstVisible(ta); i < doc.notes.length && doc.notes[i].time <= tb; i++) {
        const n = doc.notes[i];
        if (n.lanes.some(([lane]) => {
          const a = geo.main.lanesX + lane * geo.lane + 5, b = a + geo.lane - 10;
          return b >= x0 && a <= x1;
        })) out.push(n.id);
      }
      return out;
    }
  }

  root.ChartView = ChartView;
  root.ChartColors = COLORS;
  root.ChartColorOf = colorOf;
})(typeof globalThis !== 'undefined' ? globalThis : this);
