using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace RhythmHint;

/// <summary>
/// 回放前后保住玩家这一次游玩的累计数：死了几次、用了几次检查点（通关时按它写「最少死亡」），以及到上一个检查点为止的判定
/// （从检查点继续时，游戏接着它算准确率）。游戏自己重演也会改它们：每死一次加一，从头开始时清零。
/// 在死亡画面上看回放、退出后接着打，通关时写进成绩的就成了重演过的数（2026-12-16：整段观看一次重演几十次死亡，差得更多）。
/// 游戏的接口缺了时不保（回放照常），只记一行日志。
/// </summary>
internal static class ReplayCounters
{
    /// <summary>记下现在的数；读不了时为 null。</summary>
    public static object? Save()
    {
        try
        {
            return Read();
        }
        catch (Exception ex) when (ex is TypeLoadException or MissingMemberException)
        {
            Main.Mod.Logger.Warning($"回放：读不了游戏的死亡次数、判定累计（{ex.Message}），看完回放后这几个数可能不准");
            return null;
        }
    }

    /// <summary>还原 <see cref="Save"/> 记下的数。已经换了场景（判定记录换成新的）时只还原两个计数。</summary>
    public static void Restore(object? saved)
    {
        if (saved == null)
        {
            return;
        }

        try
        {
            Write(saved);
        }
        catch (Exception ex) when (ex is TypeLoadException or MissingMemberException)
        {
            Main.Mod.Logger.Warning($"回放：还原不了游戏的死亡次数、判定累计（{ex.Message}）");
        }
    }

    /// <summary>只还原死亡次数（退出回放后的重开完成时）。</summary>
    public static void RestoreDeaths(object? saved)
    {
        if (saved != null)
        {
            WriteDeaths(saved); // 能存下来就说明接口都在
        }
    }

    // 下面用到游戏的类型，不内联：缺了只在调用处抛（同 ReplayApi 的规矩）
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object Read()
    {
        var counters = new Counters { Deaths = scrController.deaths, CheckpointsUsed = scrController.checkpointsUsed };
        foreach (var tracker in scrMistakesManager.marginTrackers ?? Array.Empty<scrMarginTracker>())
        {
            if (tracker != null)
            {
                counters.Margins.Add(new Margins(tracker));
            }
        }

        return counters;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void WriteDeaths(object saved) => scrController.deaths = ((Counters)saved).Deaths;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Write(object saved)
    {
        var counters = (Counters)saved;
        scrController.deaths = counters.Deaths;
        scrController.checkpointsUsed = counters.CheckpointsUsed;
        var trackers = scrMistakesManager.marginTrackers;
        foreach (var margins in counters.Margins)
        {
            if (trackers != null && Array.IndexOf(trackers, margins.Tracker) >= 0)
            {
                margins.Restore();
            }
        }
    }

    private sealed class Counters
    {
        public int Deaths;
        public int CheckpointsUsed;
        public readonly List<Margins> Margins = new();
    }

    /// <summary>一位玩家的判定累计（scrMarginTracker）：现在的，和到上一个检查点为止的（last 开头的，从检查点重开时游戏退回到它）。</summary>
    private sealed class Margins
    {
        public readonly scrMarginTracker Tracker;
        private readonly List<HitMargin> _hits;
        private readonly int[] _counts;
        private readonly Difficulty _hardest;
        private readonly HitMargin? _last;
        private readonly HitMargin? _lastAtCheckpoint;
        private readonly (int Size, int Score, int LastScore, int Player, int LastPlayer, int Deaths, int Start) _numbers;

        public Margins(scrMarginTracker tracker)
        {
            Tracker = tracker;
            _hits = new List<HitMargin>(tracker.hitMargins);
            _counts = (int[])tracker.hitMarginsCount.Clone();
            _hardest = tracker.hardestDifficulty;
            _last = tracker.lastAddedHitMargin;
            _lastAtCheckpoint = tracker.lastCheckpointHitMargin;
            _numbers = (tracker.lastHitMarginsSize, tracker.xScore, tracker.lastXScore, tracker.playerHitMarginCount, tracker.lastPlayerHitMarginCount, tracker.deaths, tracker.startSeqID);
        }

        public void Restore()
        {
            Tracker.hitMargins = new List<HitMargin>(_hits);
            Array.Copy(_counts, Tracker.hitMarginsCount, Math.Min(_counts.Length, Tracker.hitMarginsCount.Length));
            Tracker.hardestDifficulty = _hardest;
            Tracker.lastAddedHitMargin = _last;
            Tracker.lastCheckpointHitMargin = _lastAtCheckpoint;
            (Tracker.lastHitMarginsSize, Tracker.xScore, Tracker.lastXScore, Tracker.playerHitMarginCount, Tracker.lastPlayerHitMarginCount, Tracker.deaths, Tracker.startSeqID) = _numbers;
        }
    }
}
