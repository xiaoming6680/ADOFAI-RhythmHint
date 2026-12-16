using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace RhythmHint.Core;

/// <summary>回放时要用到的纯计算：从哪一个按键开始注入、逐下比对重演结果。</summary>
public static class ReplayPlan
{
    /// <summary>
    /// 从第 startFloor 块砖重开时，第一个要注入的按键序号。星球重开后已经站在 startFloor 上，
    /// 原来让星球落到这块砖的那一下（和它之前的所有按键）不能再送进去，否则会被当成下一块砖的「太快」。
    /// 星球落到这块砖之前按的也不送：落到这块砖的是自动砖、中旋这类星球自己前进的时，前面几块砖上按的键（游戏不理）
    /// 原来会在重开后一起送进去（2026-12-14 用户：要考虑自动砖这些特殊砖）。从录制起点开始时是 0。
    /// </summary>
    public static int FirstKeyFrom(ReplayRecording recording, int startFloor)
    {
        if (startFloor <= recording.StartFloor)
        {
            return 0;
        }

        var last = -1;
        var arrival = double.NegativeInfinity;
        foreach (var hit in recording.Hits)
        {
            if (!hit.Advanced || hit.Floor > startFloor)
            {
                continue;
            }

            last = Math.Max(last, hit.KeyIndex);
            arrival = Math.Max(arrival, hit.T);
        }

        var keys = recording.Keys;
        var skip = 0;
        if (last >= 0)
        {
            // 同一时刻按下的几个键（双押砖、伪双押）一起跳过，松开不跳：之后的松开还要送进去，长按才会照原样结束
            skip = last + 1;
            var t = keys[last].T;
            while (skip < keys.Count && keys[skip].Down && keys[skip].T <= t)
            {
                skip++;
            }
        }

        while (skip < keys.Count && keys[skip].T <= arrival)
        {
            skip++;
        }

        return skip;
    }

    /// <summary>
    /// 在死亡画面上用快捷键或「观看这一局」看刚才这一局时从哪里开始（2026-12-14 用户：打开回放一律从头，只有死亡后看的那一局从死亡前 10 秒开始）：
    /// 死了的局从死亡前 seconds 秒开始（不早于第一下），直接从那里播放、不暂停（原来到起点暂停，用户问为什么一进去就暂停）；
    /// seconds 为 0 或没有死（通关、中途退出）时为 null，照旧从头开始。
    /// </summary>
    public static double? StartNearEnd(ReplayRecording recording, int seconds)
    {
        if (seconds <= 0 || !recording.Result.StartsWith("died", StringComparison.Ordinal))
        {
            return null;
        }

        var first = recording.Hits.Count > 0 ? recording.Hits[0].T : 0;
        return Math.Max(first, recording.EndT - seconds);
    }

    /// <summary>录制到这个歌曲时间已经结束，而且没有死（通关、中途退出）：这以后再没有按键，星球冲过去死掉是自然的，不是重演和录制对不上。</summary>
    public static bool Outlived(ReplayRecording recording, double songTime) =>
        !recording.Result.StartsWith("died", StringComparison.Ordinal) && recording.EndT > 0 && songTime >= recording.EndT - 0.05;

    /// <summary>
    /// 游戏没有自己结束时，播到哪个歌曲时间停住：中途退出的局就在结束那一刻（再往后没有按键，快的谱里马上会冲过去死掉）；
    /// 死亡、通关的多等 0.3 秒，让游戏自己判出来。
    /// </summary>
    public static double StopTime(ReplayRecording recording) => recording.Result == "quit" ? recording.EndT : recording.EndT + 0.3;

    /// <summary>
    /// 往回跳到某个歌曲时间时，从哪块砖重开：取在这个时间之前、离它至少 lead 秒的最后一块被打到的砖
    /// （游戏从检查点开始还会先放几拍预备，所以不用再往前多留）。找不到时从录制起点开始。
    /// canStart 给出时只从它认可的砖重开（自由区、中旋、长按这类砖上重开，游戏的开局对不上录制，见 ReplayApi.CanRestartAt），
    /// 不认可的往前找。
    /// </summary>
    public static int SeekFloor(ReplayRecording recording, double songTime, double lead = 0.0, Func<int, bool>? canStart = null)
    {
        var floor = recording.StartFloor;
        foreach (var hit in recording.Hits)
        {
            if (!hit.Advanced)
            {
                continue;
            }

            if (hit.T > songTime - lead)
            {
                break;
            }

            if (hit.Floor > floor && (canStart == null || canStart(hit.Floor)))
            {
                floor = hit.Floor;
            }
        }

        return floor;
    }

    /// <summary>
    /// 重演和录制第一处对不上的那一下：录制里让星球前进的各下（fromFloor 之后）中时间最早的一下，它在重演里没有同一块砖、
    /// 偏差相差不超过 toleranceMs 的判定。都对得上时为 null。重演在录制没死的地方死掉时，回放从这一下之前重开对齐（见 ReplayPlayer）。
    /// </summary>
    public static ReplayHit? FirstMismatch(IReadOnlyList<ReplayHit> recorded, IReadOnlyList<ReplayHit> replayed, int fromFloor, double toleranceMs = 20)
    {
        var got = new Dictionary<int, ReplayHit>();
        foreach (var hit in replayed)
        {
            if (hit.Advanced && !got.ContainsKey(hit.Floor))
            {
                got[hit.Floor] = hit;
            }
        }

        ReplayHit? first = null;
        foreach (var want in recorded)
        {
            if (!want.Advanced || want.Floor <= fromFloor)
            {
                continue;
            }

            // 没有按键的（自动砖、不死模式下的漏按）只看星球到没到这块砖：它的时刻是星球按帧走到哪里算的，不是按键时间戳，帧率不同会差几毫秒到几十毫秒
            if (got.TryGetValue(want.Floor, out var hit) && (want.KeyIndex < 0 || Math.Abs(hit.Ms - want.Ms) <= toleranceMs))
            {
                continue;
            }

            if (first == null || want.T < first.T)
            {
                first = want;
            }
        }

        return first;
    }

    /// <summary>给日志看：录制里的这一下在重演里怎么了（没有判定、判了但没前进、被算到别的砖上）。</summary>
    public static string ExplainMismatch(ReplayHit want, IReadOnlyList<ReplayHit> replayed)
    {
        ReplayHit? same = null;
        foreach (var hit in replayed)
        {
            if (Math.Abs(hit.T - want.T) < 0.0005)
            {
                same = hit;
                if (hit.Advanced)
                {
                    break;
                }
            }
        }

        var head = string.Format(CultureInfo.InvariantCulture, "录制第 {0} 块 {1:0.###} 秒那一下（{2} {3:0.#} 毫秒）", want.Floor, want.T, want.Margin, want.Ms);
        if (same == null)
        {
            return head + "在重演里没有判定";
        }

        return same.Advanced
            ? head + string.Format(CultureInfo.InvariantCulture, "在重演里算作第 {0} 块 {1} {2:0.#} 毫秒", same.Floor, same.Margin, same.Ms)
            : head + string.Format(CultureInfo.InvariantCulture, "在重演里判成 {0}，星球没有前进", same.Margin);
    }

    /// <summary>逐下比对录制和重演的判定，返回不一致的条目（给日志看）。只比让星球前进的判定，按砖号对齐。</summary>
    public static ReplayComparison Compare(IReadOnlyList<ReplayHit> recorded, IReadOnlyList<ReplayHit> replayed, int fromFloor)
    {
        var expected = new Dictionary<int, ReplayHit>();
        foreach (var hit in recorded)
        {
            if (hit.Advanced && hit.Floor > fromFloor)
            {
                expected[hit.Floor] = hit;
            }
        }

        var result = new ReplayComparison();
        foreach (var hit in replayed)
        {
            if (!hit.Advanced)
            {
                continue;
            }

            if (!expected.TryGetValue(hit.Floor, out var want))
            {
                result.Extra.Add(hit);
                continue;
            }

            result.Matched++;
            result.MaxMsError = Math.Max(result.MaxMsError, Math.Abs(want.Ms - hit.Ms));
            if (want.Margin != hit.Margin)
            {
                result.Different.Add((want, hit));
            }

            expected.Remove(hit.Floor);
        }

        result.Missing.AddRange(expected.Values);
        result.Missing.Sort((a, b) => a.Floor.CompareTo(b.Floor));
        return result;
    }
}

public sealed class ReplayComparison
{
    public int Matched { get; set; }

    public double MaxMsError { get; set; }

    public List<(ReplayHit Recorded, ReplayHit Replayed)> Different { get; } = new();

    /// <summary>录制里有、重演时没打到（还没播到的也算）。</summary>
    public List<ReplayHit> Missing { get; } = new();

    /// <summary>重演时打到、录制里没有的砖。</summary>
    public List<ReplayHit> Extra { get; } = new();

    public string Describe(int limit = 8)
    {
        var text = new StringBuilder();
        text.Append(string.Format(CultureInfo.InvariantCulture,
            "一致 {0} 下，判定不同 {1} 下，最大毫秒差 {2:0.###}，录制有而重演没有 {3} 块，重演多出 {4} 块",
            Matched - Different.Count, Different.Count, MaxMsError, Missing.Count, Extra.Count));
        for (var i = 0; i < Different.Count && i < limit; i++)
        {
            var (want, got) = Different[i];
            text.Append(string.Format(CultureInfo.InvariantCulture, "\n  第 {0} 块：录制 {1} {2:0.###} 毫秒，重演 {3} {4:0.###} 毫秒",
                want.Floor, want.Margin, want.Ms, got.Margin, got.Ms));
        }

        return text.ToString();
    }
}
