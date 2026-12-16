using System;
using System.Collections.Generic;

namespace RhythmHint.Core;

public enum KeyCountReason
{
    Manual,
    Fingering,
    Pressure,
    Multitap,

    /// <summary>旧排法：按估算难度的档位选。</summary>
    Difficulty,

    /// <summary>旧排法：估不出难度，用 4K。</summary>
    NoEstimate,
}

/// <summary>自动模式仍优先采用可用专属手序的键数。</summary>
public readonly record struct KeyCountChoice(int Keys, KeyCountReason Reason)
{
    public bool FollowFile => Reason != KeyCountReason.Manual;
}

/// <summary>同指短间隔越短，负担越大。Peak 是最紧的连续两秒，不按整秒切块。</summary>
public readonly record struct KeyPressure(int Presses, int Repeats, int Conflicts, double Load, double Peak)
{
    // 短谱至少按 300 次摊薄，避免偶尔一次重按就换布局。局部连打在长谱中仍有独立权重。
    public double Cost => Load / Math.Max(300, Presses) + 0.001 * Peak;
}

/// <summary>只在确定整首排法时调用。比较真正要显示的各套排法，不按评级分段。</summary>
public static class KeyCountChooser
{
    public static KeyCountChoice Manual(int keys) => new(KeyLayout.IsMode(keys) ? keys : 4, KeyCountReason.Manual);

    /// <summary>档位上限之外的一档：起点设成它就是不用这种键数。</summary>
    public const int Never = DifficultyTiers.Count + 1;

    /// <summary>
    /// 2.0.0 之前的排法沿用当时的选法（2026-12-16 用户）：估算难度低于 6K 的起点用 4K，到 8K 的起点用 8K，中间 6K，估不出时 4K。
    /// 只看难度，调换手间隔不会换键数。
    /// </summary>
    /// <param name="tier">现在的难度估算，和徽章是同一个（同一天用户：难度模型不要改）。</param>
    public static KeyCountChoice ByTier(int sixFrom, int eightFrom, int tier) =>
        tier <= 0 ? new KeyCountChoice(4, KeyCountReason.NoEstimate)
        : new KeyCountChoice(tier >= eightFrom ? 8 : tier >= sixFrom ? 6 : 4, KeyCountReason.Difficulty);

    public static KeyCountChoice Choose(LevelPlans plans, double rate, int tier)
    {
        var minimum = plans.MinimumKeys;
        var best = minimum;
        var pressure = plans.Pressure(best, rate);
        // 档位只平滑调整多用手指的代价。即使难度很高，改善为零也不会加键。
        var weight = 1 + Math.Max(0, Math.Min(DifficultyTiers.Count, tier)) * 0.5 / DifficultyTiers.Count;
        double Cost(int keys, KeyPressure p) => weight * p.Cost + (keys == 4 ? 0 : keys == 6 ? 0.009 : 0.065);
        for (var keys = minimum + 2; keys <= 8; keys += 2)
        {
            if (pressure.Conflicts == 0 && (pressure.Repeats == 0 || Cost(best, pressure) <= Cost(keys, default))) break;
            var candidate = plans.Pressure(keys, rate);
            // 长按未松开时再次分到同一键，优先避开。否则用相同标准比较所有候选，允许从 4K 直达 8K。
            if (candidate.Conflicts < pressure.Conflicts ||
                (candidate.Conflicts == pressure.Conflicts && Cost(keys, candidate) < Cost(best, pressure) - 1e-9))
            {
                best = keys;
                pressure = candidate;
            }
        }

        return new KeyCountChoice(best, best == minimum && minimum > 4 ? KeyCountReason.Multitap : KeyCountReason.Pressure);
    }

    public static KeyPressure Measure(IReadOnlyList<PlannedNote> notes, double rate, double window)
    {
        if (!(rate > 0) || double.IsInfinity(rate)) rate = 1;
        var last = new double[8];
        var held = new double[8];
        for (var i = 0; i < last.Length; i++) last[i] = held[i] = double.NegativeInfinity;
        var recent = new Queue<(double Time, double Load)>();
        int presses = 0, repeats = 0, conflicts = 0;
        double load = 0, peak = 0, sum = 0;
        for (var i = 0; i < notes.Count; i++)
        {
            var note = notes[i];
            var time = note.Time / rate;
            var moment = 0.0;
            var left = note.Lanes.Count;
            for (var lane = 0; lane < last.Length && left > 0; lane++)
            {
                if (!note.Lanes.TryGetValue(lane, out var duration)) continue;
                left--;
                presses++;
                if (held[lane] > time + 1e-6) conflicts++;
                var gap = time - last[lane];
                if (window > 0 && gap <= window + 1e-6)
                {
                    repeats++;
                    moment += 1 + Math.Max(0, 1 - Math.Max(0, gap) / window);
                }
                last[lane] = time;
                held[lane] = Math.Max(held[lane], time + duration / rate);
            }

            if (moment <= 0) continue;
            while (recent.Count > 0 && recent.Peek().Time <= time - 2) sum -= recent.Dequeue().Load;
            recent.Enqueue((time, moment));
            sum += moment;
            peak = Math.Max(peak, sum);
            load += moment;
        }

        return new KeyPressure(presses, repeats, conflicts, load, peak);
    }
}
