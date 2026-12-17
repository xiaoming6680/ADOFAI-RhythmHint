using UnityEngine;

namespace RhythmHint;

/// <summary>
/// 下落面板的柔光（试验，2026-12-14 外观升级第三批）。用户定：打歌时的提示维持 2.0.0 的样子，只试柔光，
/// 「进游戏后看一下，如果不合适就改成 2.0.0 的样式」。所以柔光全在这一处：判定线上下一道很淡的光带，命中的按键框周围一团这一下颜色的光，
/// 快到判定线（0.12 秒以内）的音符底下一团渐亮的光。三种音符样式都画，画在判定线、按键框和音符底下。
/// 撤掉：把 <see cref="Enabled"/> 改成 false（LaneView 里只有一行调用），面板就回到 2.0.0 的样子。
/// </summary>
internal static class HintGlow
{
    /// <summary>同时控制判定区和移动音符的柔光。</summary>
    public const bool Enabled = true;

    private const float FlashSeconds = 0.22f;
    private const float NearSeconds = 0.12f;

    public static void DrawJudgment(OverlayFrame f, OverlayLayout l, float hitY)
    {
        if (!Enabled || !WindowSkin.Repaint)
        {
            return;
        }

        // 判定线上下的光带：中间最亮、往两边淡出
        var band = l.Sizing.HeadHeight;
        var line = new Rect(l.Padding, hitY - band, l.LaneWidth * l.Keys, band);
        Painter.FadeUp(line, Color.white.WithAlpha(0.06f));
        Painter.FadeDown(new Rect(line.x, hitY, line.width, band), Color.white.WithAlpha(0.06f));

        // 命中：按键框周围一团这一下颜色的光，0.22 秒淡完
        foreach (var kv in f.Flash)
        {
            var a = 1f - ((Time.unscaledTime - kv.Value.Time) / FlashSeconds);
            if (a > 0 && kv.Key < l.Keys)
            {
                Painter.Glow(new Vector2(l.LaneCenter(kv.Key), hitY), l.LaneWidth * 0.95f, kv.Value.Color.WithAlpha(0.5f * a), l.Sizing.HeightRatio);
            }
        }
    }

    /// <summary>跟随音符所在的图层，避免地砖遮住音符后还浮着一团光。</summary>
    public static void DrawNearNotes(OverlayFrame f, OverlayLayout l, float hitY, float speed)
    {
        if (!Enabled || (Painter.Scene == null && !WindowSkin.Repaint)) return;
        for (var i = f.NextNote; i < f.Notes.Count; i++)
        {
            var dt = ReplayLaneGhosts.TimeTo(f, i);
            if (dt > NearSeconds)
            {
                break;
            }

            if (dt < 0)
            {
                continue;
            }

            var note = f.Notes[i];
            var a = 1f - (float)(dt / NearSeconds);
            var count = f.LanesOf(i, out var lanes, out _);
            for (var j = 0; j < count; j++)
            {
                var lane = lanes[j];
                if (lane >= l.Keys)
                {
                    continue;
                }

                var y = hitY - (float)(ReplayLaneGhosts.TimeTo(f, i, lane) * speed);
                Painter.Glow(new Vector2(l.LaneCenter(lane), y), l.LaneWidth * 0.6f, Painter.NoteColor(note).WithAlpha(0.3f * a), l.Sizing.HeightRatio);
            }
        }
    }
}
