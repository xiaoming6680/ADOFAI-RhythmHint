using System.Collections.Generic;
using System.Linq;

namespace RhythmHint.Core;

/// <summary>编辑器里一个音符按的一个键：轨道，和这个键按住多少秒（0 是普通音符）。</summary>
public readonly record struct LanePress(int Lane, double Hold);

/// <summary>
/// 手序编辑器里的一个音符（网页版 model.js 的 note）。编辑只改按哪几个键（<see cref="Lanes"/>），不增删音符、不改时间和长按：
/// 时间以游戏为准，长按跟着键走。
/// </summary>
public sealed class EditNote
{
    internal EditNote(int id, int first, int last, TileHit firstHit, TileHit lastHit, IReadOnlyList<LanePress> lanes, bool filled)
    {
        Id = id;
        First = first;
        Last = last;
        Tile = firstHit.TileIndex;
        LastTile = lastHit.TileIndex;
        Start = firstHit.Time;
        Lanes = lanes;
        Original = lanes;
        Filled = filled;
        NeedsReview = filled;
    }

    /// <summary>第几个音符（从 0 起），也是在 <see cref="EditDocument.Notes"/> 里的位置。</summary>
    public int Id { get; }

    /// <summary>第一块砖在 <see cref="EditDocument.Hits"/> 里的位置。</summary>
    public int First { get; }

    /// <summary>最后一块砖在 <see cref="EditDocument.Hits"/> 里的位置（伪多押由几块挨着的砖组成）。</summary>
    public int Last { get; }

    /// <summary>第一块砖的砖号。</summary>
    public int Tile { get; }

    /// <summary>最后一块砖的砖号。</summary>
    public int LastTile { get; }

    /// <summary>第一块砖的时间（秒）：间隔、几分音符、连按都用它。</summary>
    public double Start { get; }

    /// <summary>多押的提示和打击音都跟随第一块砖，与 <see cref="HintTiming"/> 一致。</summary>
    public double HintTime => Start;

    /// <summary>现在按哪几个键，按轨道排好。只由 <see cref="EditHistory"/> 改。</summary>
    public IReadOnlyList<LanePress> Lanes { get; internal set; }

    /// <summary>打开时按哪几个键（「恢复」回到这里，改没改和它比）。</summary>
    public IReadOnlyList<LanePress> Original { get; }

    /// <summary>是自动补齐的（专属手序对不上的地方用自动排键补的）：来源，改了也不变。</summary>
    public bool Filled { get; }

    /// <summary>玩家看过这个自动补齐的音符、按了它现在的键（就这么按）。</summary>
    public bool Confirmed { get; internal set; }

    /// <summary>还要检查：自动补齐、没确认、也没改过（<see cref="EditDocument.MarkReview"/> 算）。</summary>
    public bool NeedsReview { get; internal set; }

    /// <summary>和打开时比改过（按哪几个键、哪个键长按，有一样不同就算：D 长按 + K 镜像成 D + K 长按也算改了）。</summary>
    public bool Changed => !LanePresses.Same(Lanes, Original);

    /// <summary>同时按两个及以上键。</summary>
    public bool IsChord => Lanes.Count > 1;
}

/// <summary><see cref="LanePress"/> 列表的小工具。</summary>
internal static class LanePresses
{
    /// <summary>按轨道排好的一份。</summary>
    public static LanePress[] Sorted(IEnumerable<LanePress> lanes) => lanes.OrderBy(l => l.Lane).ToArray();

    /// <summary>按哪几个键、各自长按都一样（都按轨道排好）。</summary>
    public static bool Same(IReadOnlyList<LanePress> a, IReadOnlyList<LanePress> b)
    {
        if (a.Count != b.Count)
        {
            return false;
        }

        for (var i = 0; i < a.Count; i++)
        {
            if (a[i].Lane != b[i].Lane || !a[i].Hold.Equals(b[i].Hold))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>按哪几个键一样（不看长按）。</summary>
    public static bool SameLanes(IReadOnlyList<LanePress> a, IReadOnlyList<int> lanes)
    {
        if (a.Count != lanes.Count)
        {
            return false;
        }

        var sorted = lanes.OrderBy(l => l).ToArray();
        for (var i = 0; i < a.Count; i++)
        {
            if (a[i].Lane != sorted[i])
            {
                return false;
            }
        }

        return true;
    }
}
