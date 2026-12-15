/* 网页编辑器的弹簧，和游戏内 SpringSpec 使用相同的时长、弹性和速度单位。
 * 窗口交给浏览器合成，不占播放时的绘制循环。中途反向先按动画实际时间取出位置和速度。 */
(function (root) {
  'use strict';
  const reduced = root.matchMedia && root.matchMedia('(prefers-reduced-motion: reduce)');
  const active = new Map();

  function spring(x, v, target, dt, duration, bounce = 0) {
    const w = 2 * Math.PI / duration, d = w * (1 - bounce);
    const f = w * Math.sqrt(bounce * (2 - bounce)), decay = Math.exp(-d * dt);
    const c = f ? Math.cos(f * dt) : 1, s = f ? Math.sin(f * dt) / f : dt;
    const a = x - target;
    return {
      x: target + decay * (a * c + (v + d * a) * s),
      v: decay * (v * c - (d * v + w * w * a) * s),
    };
  }

  function ease(p, bounce = 0) {
    if (p <= 0 || p >= 1) return p <= 0 ? 0 : 1;
    const u = Math.max(0, (p - 0.75) * 4);
    const t = p + (1 - p) * u * u;
    return spring(0, 0, 1, t, 1, bounce).x / spring(0, 0, 1, 1, 1, bounce).x;
  }

  const presets = {
    drawer: { enter: 0.34, exit: 0.26, bounce: 0.05, transform: p => 'translateX(' + (p - 1) * 106 + '%)' },
    dialog: { enter: 0.34, exit: 0.22, bounce: 0.16, transform: p => 'scale(' + (0.895 + 0.105 * p) + ')' },
    menu: { enter: 0.23, exit: 0.16, bounce: 0.10, transform: p => 'scale(' + (0.94 + 0.06 * p) + ')' },
    toast: { enter: 0.26, exit: 0.20, bounce: 0.12, transform: p => 'scale(' + (0.91 + 0.09 * p) + ')' },
  };

  function sample(entry) {
    return entry.at(Math.max(0, entry.animation.currentTime || 0) / 1000);
  }

  // 返回 false 时调用方走无 Web Animations API 的兼容路径。
  function present(el, kind, open, done) {
    if (typeof el.animate !== 'function') return false;
    const old = active.get(el);
    const target = open ? 1 : 0;
    if (old && old.target === target) return true;
    const start = old ? sample(old) : { x: 1 - target, v: 0, alpha: 1 - target, alphaV: 0 };
    if (old) old.cancel();
    if (reduced && reduced.matches) {
      if (done) done();
      return true;
    }

    const style = presets[kind], body = kind === 'dialog' ? el.querySelector('.modal-card') : el;
    const at = t => {
      const pose = spring(start.x, start.v, target, t, open ? style.enter : style.exit, open ? style.bounce : 0);
      const fade = spring(start.alpha, start.alphaV, target, t, open ? 0.19 : 0.16);
      return { x: pose.x, v: pose.v, alpha: fade.x, alphaV: fade.v };
    };
    const frames = [], backdrop = [];
    // 合成器在相邻样本间连续插值。退出后在看不见时释放节点，无需等位移长尾结束。
    for (let i = 0; i <= 120; i++) {
      const { x, v, alpha } = at(i / 120);
      const finish = i > 0 && (open ? Math.abs(x - 1) < 0.0003 && Math.abs(v) < 0.005 : alpha < 0.001);
      const frame = { transform: style.transform(finish ? target : x) };
      const opacity = finish ? target : Math.max(0, Math.min(1, alpha));
      if (body === el) frame.opacity = opacity;
      else backdrop.push({ opacity });
      frames.push(frame);
      if (finish) break;
    }

    const timing = { duration: (frames.length - 1) * 1000 / 120, fill: 'both' };
    const animation = body.animate(frames, timing);
    const dim = backdrop.length ? el.animate(backdrop, timing) : null;
    const entry = { at, animation, target, cancel, finish };
    active.set(el, entry);
    function cancel() {
      animation.onfinish = null;
      animation.cancel();
      if (dim) dim.cancel();
      active.delete(el);
    }
    function finish() {
      if (active.get(el) !== entry) return;
      cancel();
      if (done) done();
    }
    animation.onfinish = finish;
    return true;
  }

  if (reduced && reduced.addEventListener) reduced.addEventListener('change', () => {
    if (reduced.matches) for (const entry of [...active.values()]) entry.finish();
  });

  // 画布让位与抽屉取同一条位置曲线，快速收放也不会错开。
  function position(el, target) {
    const entry = active.get(el);
    return entry ? sample(entry).x : target;
  }

  if (root.Element && typeof root.Element.prototype.animate === 'function') {
    const html = root.document.documentElement;
    html.classList.add('window-motion');
    // 一次性的短反馈也用同一套弹簧形状。旧浏览器保留样式表里的近似曲线。
    if (root.CSS && root.CSS.supports('transition-timing-function', 'linear(0, 1)')) {
      for (const [name, b] of [['--ease', 0], ['--spring', 0.19]]) {
        const stops = Array.from({ length: 33 }, (_, i) => ease(i / 32, b).toFixed(5));
        html.style.setProperty(name, 'linear(' + stops.join(', ') + ')');
      }
    }
  }
  root.EditorMotion = { spring, ease, present, position };
})(typeof globalThis !== 'undefined' ? globalThis : this);
