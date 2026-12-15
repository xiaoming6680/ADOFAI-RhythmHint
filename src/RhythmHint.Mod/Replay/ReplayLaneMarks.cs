using System;
using RhythmHint.Core;
using UnityEngine;

namespace RhythmHint;

/// <summary>
/// 回放中下落面板上的标记（第四版原型）：每个音符被按下时，在它的轨道上、判定线旁画一道短线，线上方偏快、下方偏慢，
/// 旁边写毫秒数；双押、伪多押各键在各自轨道上分开标。每条轨道只保留最近一下：播放时 1.1 秒淡出，暂停时一直留着。
/// 面板里的坐标（LaneView 的裁剪组里画）。
/// </summary>
internal static class ReplayLaneMarks
{
    /// <summary>标记离判定线最远多少像素（按面板缩放），再偏也贴在这里。</summary>
    private const float MaxOffset = 24f;

    public static void Draw(OverlayFrame f, OverlayLayout l, ReplayAnalysis analysis, float lineY)
    {
        var now = f.Now;
        var paused = ReplayPlayer.Paused || ReplayPlayer.Ended;
        var last = analysis.LastAt(now);
        var seen = new bool[Math.Max(1, l.Keys)];
        var size = Mathf.RoundToInt(12 * l.Scale);
        for (var i = last; i >= 0; i--)
        {
            var press = analysis.Presses[i];
            var age = now - press.T;
            if (age > (paused ? 3.0 : 1.1))
            {
                break;
            }

            if (!press.Timed)
            {
                continue; // 没打中砖的、长按结尾的松开、漏按（没有按下）都不在判定线旁标偏差
            }

            // 同一块砖上的第几下（双押砖按几下就对应几条轨道）
            var lane = ReplayLanes.LaneFor(f.Notes, press.Floor, CountOnFloor(analysis, i) - 1);
            if (lane < 0 || lane >= seen.Length || seen[lane])
            {
                continue;
            }

            seen[lane] = true;
            var alpha = paused ? Mathf.Max(0.4f, 1 - ((float)age * 0.25f)) : Mathf.Clamp01(1 - ((float)age / 1.1f));
            var color = GameJudgments.Color(press.Judgment);
            // 偏快画在音符来的那一侧（从上往下时在判定线上方，从下往上时在下方）
            var sign = l.Flow.Down - l.Flow.Up;
            var offset = Mathf.Clamp((float)press.Ms / 60f, -1, 1) * MaxOffset * l.Scale * sign;
            var x = l.LaneX(lane);
            var w = l.LaneWidth;
            var y = lineY + offset;
            Painter.Rect(new Rect(x + (w * 0.18f), y - (1.5f * l.Scale), w * 0.64f, 3 * l.Scale), color.WithAlpha(alpha), 1.5f * l.Scale);
            var text = Signed(press.Ms);
            var ty = y + ((press.Ms < 0 ? -14 : 14) * l.Scale * sign);
            var r = new Rect(x - (8 * l.Scale), ty - (size * 0.8f), w + (16 * l.Scale), size * 1.6f);
            Painter.Text(new Rect(r.x + 1, r.y + 1, r.width, r.height), text, size, new Color(0, 0, 0, 0.55f * alpha), bold: true);
            Painter.Text(r, text, size, color.WithAlpha(alpha), bold: true);
        }
    }

    /// <summary>第 index 下所在的砖一共被按了几下（到 index 为止，双押砖才会大于 1）。</summary>
    private static int CountOnFloor(ReplayAnalysis analysis, int index)
    {
        var floor = analysis.Presses[index].Floor;
        var count = 0;
        for (var i = index; i >= 0 && analysis.Presses[i].Floor == floor; i--)
        {
            if (!analysis.Presses[i].Ghost)
            {
                count++;
            }
        }

        return count;
    }

    private static string Signed(double ms)
    {
        var v = Math.Round(ms);
        return v > 0 ? "+" + v : v < 0 ? "−" + (-v) : "±0";
    }
}
