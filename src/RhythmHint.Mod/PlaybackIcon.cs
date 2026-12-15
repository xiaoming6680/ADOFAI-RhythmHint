using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

/// <summary>同一按钮的两个状态共用弹簧。鼠标和快捷键都由播放状态驱动，点击范围固定。</summary>
internal static class PlaybackIcon
{
    public static void Draw(string id, Rect button, float size, bool playing, Color ink, Color accent, bool live = true)
    {
        if (!Repaint) return;
        var target = playing ? 1f : 0f;
        var t = live ? Mathf.Clamp01(Motion.Animate(id, target, Motion.Disclosure)) : target;
#if RHYTHMHINT_DEV
        if (live && id == "ed:listenIcon") AutoShot.ListenMix = t;
#endif
        var movement = Motion.Reduced ? 0 : 1f;
        var pulse = 4 * t * (1 - t) * movement;
        var center = button.center;
        if (pulse > 0.001f)
        {
            var radius = button.height * (0.5f + 0.10f * pulse);
            Stroke(new Rect(center.x - radius, center.y - radius, 2 * radius, 2 * radius),
                With(accent, pulse * 0.65f), Mathf.Max(1, size * 0.09f), radius);
        }

        if (t < 1) Icon(center, size * (1 - 0.55f * t * movement), "play", With(ink, ink.a * (1 - t)), 35 * t * movement);
        if (t > 0) Icon(center, size * (1 - 0.55f * (1 - t) * movement), "pause", With(ink, ink.a * t), -35 * (1 - t) * movement);
    }
}
