using System;
using System.Collections.Generic;

namespace RhythmHint.Core;

/// <summary>
/// 游玩期间只读。每次装入新排法时重建，包含每个音符之前最后一组长按的下标，倒跳时也可直接查询。
/// 普通音符按键位组合共用数组。返回的数组只读，使用者只能读取前 count 项。
/// </summary>
public sealed class PlaybackLanes : INoteLanes
{
    private readonly IReadOnlyList<PlannedNote> _notes;
    private readonly Entry[] _entries;
    private readonly record struct Entry(int[] Lanes, double[] Holds, int LastHold);

    public PlaybackLanes(IReadOnlyList<PlannedNote> notes)
    {
        _notes = notes;
        _entries = new Entry[notes.Count];
        const int maxKeys = 8;
        var combinations = new int[1 << maxKeys][];
        var taps = new double[maxKeys];
        var lastHold = -1;
        for (var i = 0; i < notes.Count; i++)
        {
            var map = notes[i].Lanes;
            var mask = 0;
            var count = 0;
            double[]? holds = null;
            // SortedDictionary 的枚举器每次都会分配一个栈。最多 8 轨，按升序查到全部键就停。
            for (var lane = 0; count < map.Count && lane < maxKeys; lane++)
            {
                if (!map.TryGetValue(lane, out var duration)) continue;
                mask |= 1 << lane;
                if (duration != 0)
                {
                    holds ??= new double[map.Count];
                    holds[count] = duration;
                    if (duration > 0) lastHold = i;
                }
                count++;
            }

            if (count != map.Count) throw new ArgumentOutOfRangeException(nameof(notes));
            var keys = combinations[mask];
            if (keys == null)
            {
                keys = combinations[mask] = new int[count];
                var k = 0;
                for (var lane = 0; lane < maxKeys; lane++)
                    if ((mask & (1 << lane)) != 0) keys[k++] = lane;
            }
            _entries[i] = new Entry(keys, holds ?? taps, lastHold);
        }
    }

    public int LanesOf(int index, out int[] lanes, out double[] holds)
    {
        ref readonly var entry = ref _entries[index];
        lanes = entry.Lanes;
        holds = entry.Holds;
        return lanes.Length;
    }

    public void Active(int nextNote, double now, List<ActiveHold> into)
    {
        into.Clear();
        var end = Math.Min(nextNote, _entries.Length);
        while (end > 0)
        {
            var i = _entries[end - 1].LastHold;
            if (i < 0 || now - _notes[i].Time > Holds.MaxHoldSeconds) break;
            Holds.Append(_notes[i], i, now, this, into);
            end = i;
        }
    }
}
