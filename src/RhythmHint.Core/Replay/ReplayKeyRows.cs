using System;
using System.Collections.Generic;
using System.Linq;

namespace RhythmHint.Core;

/// <summary>按键面板上的一下：按下、松开的歌曲时间，游戏给的判定（这一下没有引起判定时为 null）。</summary>
public sealed record ReplayKeySegment(double Down, double Up, Judgment? Judgment, double Ms, int Floor, bool Advanced);

/// <summary>按键面板的一行：一个键，按了几下，让星球前进的那几下的平均偏差（毫秒，正值偏慢；没有时 null）。</summary>
public sealed record ReplayKeyRow(string Label, int Presses, double? Mean, IReadOnlyList<ReplayKeySegment> Segments)
{
    // 同一键通常按顺序按下、松开。旧回放或多个设备共用键名可能乱序，保留逐项检查。
    private readonly bool _ordered = Ordered(Segments);

    private static bool Ordered(IReadOnlyList<ReplayKeySegment> segments)
    {
        for (var i = 1; i < segments.Count; i++)
            if (!(segments[i - 1].Up <= segments[i].Up && segments[i - 1].Down <= segments[i].Down)) return false;
        return true;
    }

    /// <summary>和 [from, to] 相交的候选区间。保留起点之前按下、到起点尚未松开的键。</summary>
    public (int First, int End) Candidates(double from, double to)
    {
        if (!_ordered) return (0, Segments.Count);
        var lo = 0;
        var hi = Segments.Count;
        while (lo < hi)
        {
            var mid = lo + (hi - lo) / 2;
            if (Segments[mid].Up < from) lo = mid + 1;
            else hi = mid;
        }

        var first = lo;
        hi = Segments.Count;
        while (lo < hi)
        {
            var mid = lo + (hi - lo) / 2;
            if (Segments[mid].Down <= to) lo = mid + 1;
            else hi = mid;
        }

        return (first, lo);
    }
}

/// <summary>
/// 回放的按键面板（2026-12-14 用户：仿 DeathReplay 显示玩家实际按的每个键，但样子不同）：本局按过的每个键一行，按键盘位置排，
/// 不用先绑定；每一下是一段（按住多久），带游戏的判定。不和提示的键对照（玩家实际按的键不止四个）。
/// 键名是录下的 SkyHook 键名。
/// </summary>
public static class ReplayKeyRows
{
    /// <summary>没松开的一下最多画多长（秒）：录制到最后还按着时画到这一局结束，但不超过这么长。</summary>
    private const double MaxOpenHold = 2;

    // 键盘上从左上到右下的顺序（SkyHook 的键名）；不在这里的排在后面，按名字排
    private static readonly string[] Order =
    {
        "Escape", "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12",
        "Grave", "Alpha1", "Alpha2", "Alpha3", "Alpha4", "Alpha5", "Alpha6", "Alpha7", "Alpha8", "Alpha9", "Alpha0", "Minus", "Equal", "Backspace",
        "Tab", "Q", "W", "E", "R", "T", "Y", "U", "I", "O", "P", "LeftBrace", "RightBrace", "Backslash",
        "CapsLock", "A", "S", "D", "F", "G", "H", "J", "K", "L", "Semicolon", "Apostrophe", "Enter",
        "LShift", "Z", "X", "C", "V", "B", "N", "M", "Comma", "Dot", "Slash", "RShift",
        "LControl", "Super", "LAlt", "Space", "RAlt", "RControl",
        "Insert", "Home", "PageUp", "Delete", "End", "PageDown", "ArrowUp", "ArrowLeft", "ArrowDown", "ArrowRight",
        "NumLock", "KeypadSlash", "KeypadAsterisk", "KeypadMinus", "Keypad7", "Keypad8", "Keypad9", "KeypadPlus",
        "Keypad4", "Keypad5", "Keypad6", "Keypad1", "Keypad2", "Keypad3", "KeypadEnter", "Keypad0", "KeypadDot",
        "MouseLeft", "MouseMiddle", "MouseRight", "MouseX1", "MouseX2",
    };

    /// <param name="maxRows">最多几行：键太多时留按得最多的几个。</param>
    public static IReadOnlyList<ReplayKeyRow> Build(ReplayRecording recording, int maxRows = 16)
    {
        var hitsByKey = new Dictionary<int, ReplayHit>();
        foreach (var hit in recording.Hits)
        {
            if (hit.KeyIndex >= 0 && !hitsByKey.ContainsKey(hit.KeyIndex))
            {
                hitsByKey[hit.KeyIndex] = hit;
            }
        }

        var segments = new Dictionary<string, List<ReplayKeySegment>>(StringComparer.Ordinal);
        var keys = recording.Keys;
        for (var i = 0; i < keys.Count; i++)
        {
            var down = keys[i];
            if (!down.Down || down.Label.Length == 0)
            {
                continue;
            }

            var up = Math.Min(Math.Max(recording.EndT, down.T), down.T + MaxOpenHold);
            for (var j = i + 1; j < keys.Count; j++)
            {
                if (keys[j].Key == down.Key)
                {
                    up = keys[j].T;
                    break;
                }
            }

            hitsByKey.TryGetValue(i, out var hit);
            var judgment = hit == null ? null : JudgmentRules.FromGameName(hit.Margin);
            if (!segments.TryGetValue(down.Label, out var list))
            {
                segments[down.Label] = list = new List<ReplayKeySegment>();
            }

            list.Add(new ReplayKeySegment(down.T, up, judgment, hit?.Ms ?? 0, hit?.Floor ?? -1, hit?.Advanced == true));
        }

        return segments
            .OrderByDescending(kv => kv.Value.Count)
            .ThenBy(kv => Position(kv.Key))
            .Take(Math.Max(1, maxRows))
            .OrderBy(kv => Position(kv.Key))
            .ThenBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv =>
            {
                var timed = kv.Value.Where(s => s.Advanced && Math.Abs(s.Ms) <= ReplayAnalysis.StatRange).Select(s => s.Ms).ToList();
                return new ReplayKeyRow(kv.Key, kv.Value.Count, timed.Count > 0 ? timed.Average() : null, kv.Value);
            })
            .ToList();
    }

    private static int Position(string label)
    {
        var i = Array.IndexOf(Order, label);
        return i >= 0 ? i : Order.Length;
    }
}
