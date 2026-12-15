const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const path = require('node:path');

function mount() {
  const query = { matches: false, addEventListener(_, notify) { this.notify = notify; } };
  const root = { matchMedia: () => query };
  vm.runInNewContext(fs.readFileSync(path.join(__dirname, '..', 'motion.js'), 'utf8'), root);
  const clips = [];
  const element = { animate(frames, timing) {
    const clip = { frames, timing, currentTime: 0, cancel() { this.cancelled = true; } };
    clips.push(clip);
    return clip;
  } };
  return { motion: root.EditorMotion, element, clips, query };
}

test('spring follows the same path across refresh rates and handoffs', () => {
  const { motion } = mount();
  for (const bounce of [0, 0.15]) {
    const expected = motion.spring(0, 0.7, 1, 0.2, 0.34, bounce);
    for (const hz of [30, 60, 120, 240, 300]) {
      let value = { x: 0, v: 0.7 };
      for (let i = 0; i < hz / 5; i++) value = motion.spring(value.x, value.v, 1, 1 / hz, 0.34, bounce);
      assert.ok(Math.abs(value.x - expected.x) < 1e-10);
      assert.ok(Math.abs(value.v - expected.v) < 1e-10);
    }
  }
});

test('a drawer can reverse twice without losing momentum or firing a stale hide', () => {
  const { motion, element, clips } = mount();
  let hidden = 0;
  motion.present(element, 'drawer', true);
  clips[0].currentTime = 100;
  const first = motion.position(element, 1);
  motion.present(element, 'drawer', false, () => hidden++);
  assert.equal(motion.position(element, 0), first);
  clips[1].currentTime = 1;
  assert.ok(motion.position(element, 0) > first);
  clips[1].currentTime = 80;
  const second = motion.position(element, 0);
  const stale = clips[1].onfinish;
  motion.present(element, 'drawer', true);
  stale();
  assert.equal(hidden, 0);
  assert.equal(motion.position(element, 1), second);
  clips[2].currentTime = 1;
  assert.ok(motion.position(element, 1) < second);
  clips[2].onfinish();
  assert.equal(motion.position(element, 1), 1);
  assert.ok(clips.every(c => c.cancelled));
});

test('switching to reduced motion finishes the visual close exactly once', () => {
  const { motion, element, clips, query } = mount();
  let hidden = 0;
  motion.present(element, 'toast', false, () => hidden++);
  const finish = clips[0].onfinish;
  query.matches = true;
  query.notify();
  finish();
  assert.equal(hidden, 1);
  motion.present(element, 'drawer', true);
  assert.equal(clips.length, 1);
});
