using System;
using System.Collections.Generic;
using System.Linq;

namespace RhythmHint.Core;

/// <summary>
/// 一次编辑：音符 Id → 改成按哪几个键（按轨道排好）。只放真的变了的音符。
/// <see cref="Missed"/> 只有套回草稿时用：玩家改过、但分组变了套不上的音符有几个。
/// </summary>
public sealed class EditChange : Dictionary<int, IReadOnlyList<LanePress>>
{
    public int Missed { get; internal set; }
}

/// <summary>
/// 编辑操作（网页版 model.js 的 ops）：算出一次编辑要改哪些音符，不改文档本身（交给 <see cref="EditHistory.Apply"/>）。
/// 任何一个音符改得不合法（轨道超出、键重复、个数变了）就整次不做，返回 null；返回空的 <see cref="EditChange"/> 表示没有要改的。
/// 长按跟着键走（2026-11-19 评审：原来按轨道顺序重新分长按，镜像后 D 长按没有变成 K 长按；Mod 的镜像是跟着键的）。
/// </summary>
public static class EditOps
{
    /// <summary>「这个音符不改」（区别于 null：不合法，整次不做）。</summary>
    private static readonly LanePress[] Skip = new LanePress[0];

    /// <summary>单押改到某条轨道；多押不动。</summary>
    public static EditChange? ToLane(EditDocument doc, IEnumerable<EditNote> notes, int lane) =>
        Plan(notes, n => n.Lanes.Count == 1 ? WithLanes(doc, n, new[] { lane }) : Skip);

    /// <summary>
    /// 选中音符后按了第 <paramref name="lane"/> 条轨道的键（app-edit.js 的 laneKeyPressed）：单押改到这条轨道，多押不动。
    /// <paramref name="kept"/> 是本来就在这条轨道上的单押：玩家看过了、就这么按，界面把它们交给 <see cref="EditDocument.Confirm"/>
    /// （自动补齐的不再待检查）。选中的全是多押时界面应提示改用检查器，这里照样返回空的改动。
    /// </summary>
    public static EditChange? PressLane(EditDocument doc, IReadOnlyList<EditNote> notes, int lane, out IReadOnlyList<EditNote> kept)
    {
        var change = ToLane(doc, notes, lane);
        kept = change == null
            ? Array.Empty<EditNote>()
            : notes.Where(n => n.Lanes.Count == 1 && n.Lanes[0].Lane == lane && !change.ContainsKey(n.Id)).ToArray();
        return change;
    }

    /// <summary>整体左右挪 <paramref name="delta"/> 条轨道。</summary>
    public static EditChange? Shift(EditDocument doc, IEnumerable<EditNote> notes, int delta) =>
        Plan(notes, n => WithLanes(doc, n, n.Lanes.Select(l => l.Lane + delta).ToArray()));

    /// <summary>左右镜像（轨道 → 键数 − 1 − 轨道）。</summary>
    public static EditChange? Mirror(EditDocument doc, IEnumerable<EditNote> notes) =>
        Plan(notes, n => WithLanes(doc, n, n.Lanes.Select(l => doc.Keys - 1 - l.Lane).ToArray()));

    /// <summary>多押里单独挪一个键：这个键不在音符里、目标轨道已经有键时不合法；原地不动时不改。</summary>
    public static EditChange? MoveKey(EditDocument doc, EditNote note, int from, int to) =>
        Plan(new[] { note }, n =>
        {
            if (!n.Lanes.Any(l => l.Lane == from))
            {
                return null;
            }

            if (from == to)
            {
                return Skip;
            }

            return n.Lanes.Any(l => l.Lane == to) ? null : WithLanes(doc, n, n.Lanes.Select(l => l.Lane == from ? to : l.Lane).ToArray());
        });

    /// <summary>直接指定按哪几个键（检查器里点选）：个数要和原来一样；还在的键带着自己的长按，换掉的键按轨道顺序换到新点的键上。</summary>
    public static EditChange? Set(EditDocument doc, EditNote note, IReadOnlyList<int> targets) =>
        Set(doc, new[] { note }, targets);

    public static EditChange? Set(EditDocument doc, IEnumerable<EditNote> notes, IReadOnlyList<int> targets) =>
        Plan(notes, n =>
        {
            var mapped = PickedLanes(n, targets);
            return mapped == null ? null : WithLanes(doc, n, mapped);
        });

    /// <summary>套用参考排法：分组一样的音符照参考按，参考在哪个键长按，套过来也在那个键；分组不一样的跳过。</summary>
    public static EditChange? Reference(EditDocument doc, IEnumerable<EditNote> notes, string which) =>
        Plan(notes, n =>
        {
            var r = doc.ReferenceLanes(n, which);
            return r == null ? Skip : WithHolds(doc, n, r);
        });

    /// <summary>恢复成打开时的样子。</summary>
    public static EditChange? Revert(IEnumerable<EditNote> notes) => Plan(notes, n => n.Original.ToArray());

    /// <summary>
    /// 把一个音符改成按 <paramref name="targets"/> 这几条轨道：targets[i] 是现在第 i 个键（按轨道排）挪去的轨道，长按跟着键走。
    /// 个数不对、轨道超出、重复时为 null。
    /// </summary>
    internal static LanePress[]? WithLanes(EditDocument doc, EditNote note, IReadOnlyList<int> targets)
    {
        var from = note.Lanes;
        if (!ValidLanes(doc, targets, from.Count))
        {
            return null;
        }

        return LanePresses.Sorted(targets.Select((lane, i) => new LanePress(lane, from[i].Hold)));
    }

    /// <summary>
    /// 按 <paramref name="pairs"/>（轨道和想要的长按）排这个音符，长按用音符自己的：按长短一一对上，最长的给想要最长的那个键。
    /// 参考排法、草稿记下的长按和这次的一样时就是原样；对不太上时也不改动长按本身（时间以游戏为准）。
    /// </summary>
    internal static LanePress[]? WithHolds(EditDocument doc, EditNote note, IReadOnlyList<LanePress> pairs)
    {
        var lanes = pairs.Select(p => p.Lane).ToArray();
        if (!ValidLanes(doc, lanes, note.Lanes.Count))
        {
            return null;
        }

        var want = pairs.Select(p => double.IsNaN(p.Hold) || double.IsInfinity(p.Hold) ? 0 : p.Hold).ToArray();
        var holds = note.Lanes.Select(l => l.Hold).OrderByDescending(h => h).ToArray();
        var order = Enumerable.Range(0, want.Length).OrderByDescending(i => want[i]).ThenBy(i => i).ToArray();
        return LanePresses.Sorted(order.Select((i, rank) => new LanePress(lanes[i], holds[rank])));
    }

    /// <summary>count 个互不相同、在 0 到键数 − 1 之间的轨道。</summary>
    private static bool ValidLanes(EditDocument doc, IReadOnlyList<int> lanes, int count)
    {
        if (lanes.Count != count)
        {
            return false;
        }

        var seen = new HashSet<int>();
        return lanes.All(l => l >= 0 && l < doc.Keys && seen.Add(l));
    }

    /// <summary>检查器里点选的几个键对应到原来的哪个键：还在的键原地，换掉的键按轨道顺序换到新点的键上。</summary>
    private static int[]? PickedLanes(EditNote note, IReadOnlyList<int> targets)
    {
        var from = note.Lanes.Select(l => l.Lane).ToArray();
        if (targets.Count != from.Length)
        {
            return null;
        }

        var added = targets.Where(l => !from.Contains(l)).OrderBy(l => l).ToArray();
        var k = 0;
        var mapped = new int[from.Length];
        for (var i = 0; i < from.Length; i++)
        {
            if (targets.Contains(from[i]))
            {
                mapped[i] = from[i];
            }
            else if (k < added.Length)
            {
                mapped[i] = added[k++];
            }
            else
            {
                return null; // targets 里有重复：新点的键不够分
            }
        }

        return mapped;
    }

    /// <summary>逐个音符算新的键：null 整次不做，<see cref="Skip"/> 这个音符不改，和现在一样的也不放进改动。</summary>
    private static EditChange? Plan(IEnumerable<EditNote> notes, Func<EditNote, LanePress[]?> next)
    {
        var change = new EditChange();
        foreach (var note in notes)
        {
            var lanes = next(note);
            if (ReferenceEquals(lanes, Skip))
            {
                continue;
            }

            if (lanes == null)
            {
                return null;
            }

            if (!LanePresses.Same(lanes, note.Lanes))
            {
                change[note.Id] = lanes;
            }
        }

        return change;
    }
}
