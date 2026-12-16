using System;
using System.Collections.Generic;

namespace RhythmHint.Core;

public static partial class NotePlanner
{
    // A roll occupies two successive moments, a chord one. Both use a pair of fingers.
    private readonly record struct TimeAction(int Moment, double Time, int Presses, bool Roll, TrackAxis Axis, bool ContinuesPhrase)
    {
        public bool IsDouble => !Roll && Presses == 2;
    }

    private static List<PlannedNote> PlanTimeGroups(List<List<TileHit>> moments, FingeringOptions options,
        IReadOnlyDictionary<int, TrackAxis>? axes, HashSet<int>? compactTriples = null)
    {
        var notes = new List<PlannedNote>(moments.Count);
        var heldUntil = new[] { double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity };
        var actions = BuildTimeActions(moments, options, axes);
        LinkSlowingSingles(actions, moments, options.ResetWindow);
        LinkRecurringDoubles(actions, options.ResetWindow);
        // 三押占满一手。首砖间隔刚过换手分界而手指还没歇够时，不能把下一组又重置到同一只手。
        if (compactTriples is { Count: > 0 })
        {
            for (var i = 1; i < actions.Count; i++)
            {
                var current = actions[i];
                var previous = actions[i - 1];
                if (current.ContinuesPhrase || current.Time - previous.Time >= options.JackWindow - Epsilon) continue;
                if (compactTriples.Contains(moments[previous.Moment][0].TileIndex)
                    || compactTriples.Contains(moments[current.Moment][0].TileIndex))
                    actions[i] = current with { ContinuesPhrase = true };
            }
        }

        for (var start = 0; start < actions.Count;)
        {
            var end = start + 1;
            while (end < actions.Count && actions[end].ContinuesPhrase) end++;
            // 独立乐句以同手三押起步时，按多押偏好起手。后面的重分组不能把开头整段翻手。
            var hand = compactTriples?.Contains(moments[actions[start].Moment][0].TileIndex) == true
                ? (options.ChordsOnOtherHand ? 0 : 1)
                : PhraseStartingHand(actions, start, end, options.ChordsOnOtherHand);
            for (var i = start; i < end; i++)
            {
                var action = actions[i];
                if (i != start) hand = 1 - hand;
                hand = AvailableHand(hand, action.Time, action.Presses);
                var moment = moments[action.Moment];
                var primary = Lanes.IndexLane(hand);
                if (action.Roll)
                {
                    var secondary = Lanes.Partner(primary);
                    WriteHit(moment[0], options.OuterRoll ? secondary : primary);
                    WriteHit(moments[action.Moment + 1][0], options.OuterRoll ? primary : secondary);
                }
                else if (moment.Count > 1)
                {
                    var extra = Lanes.IndexLane(1 - hand);
                    if (moment.Count == 3)
                    {
                        // 三押补键优先避开长按，再给前后相邻的单点留出一号键。
                        var outside = Lanes.Partner(extra);
                        var previous = notes.Count == 0 ? null : notes[notes.Count - 1];
                        var justUsed = previous != null && action.Time - previous.Time <= options.ResetWindow + Epsilon
                            && previous.Lanes.ContainsKey(extra) && !previous.Lanes.ContainsKey(outside);
                        var nextSingle = i + 1 < end && actions[i + 1].Presses == 1;
                        if (heldUntil[outside] < action.Time - Epsilon
                            && (heldUntil[extra] >= action.Time - Epsilon || justUsed || nextSingle))
                            extra = outside;
                    }
                    var chord = BuildChord(moment, hand, extra);
                    notes.Add(chord);
                    foreach (var lane in chord.Lanes) RememberHold(lane.Key, action.Time, lane.Value);
                }
                else
                {
                    WriteHit(moment[0], primary);
                }
            }
            start = end;
        }
        return notes;

        void WriteHit(TileHit hit, int lane)
        {
            var note = new PlannedNote(hit.TileIndex, hit.Time);
            note.Lanes.Add(lane, hit.HoldSeconds);
            notes.Add(note);
            RememberHold(lane, hit.Time, hit.HoldSeconds);
        }

        void RememberHold(int lane, double time, double duration)
        {
            if (duration > 0) heldUntil[lane] = Math.Max(heldUntil[lane], time + duration);
        }

        int AvailableHand(int preferred, double time, int presses)
        {
            int Conflicts(int hand)
            {
                var primary = Lanes.IndexLane(hand);
                var secondary = Lanes.Partner(primary);
                var mask = 1 << primary;
                if (presses >= 2) mask |= 1 << secondary;
                if (presses == 3)
                {
                    var extra = Lanes.IndexLane(1 - hand);
                    if (heldUntil[extra] >= time - Epsilon) extra = Lanes.Partner(extra);
                    mask |= 1 << extra;
                }
                if (presses == Lanes.Count) mask = (1 << Lanes.Count) - 1;
                var cost = 0;
                for (var lane = 0; lane < Lanes.Count; lane++)
                {
                    if (heldUntil[lane] < time - Epsilon) continue;
                    // An occupied key takes precedence over the preference to rest its whole hand.
                    if ((mask & (1 << lane)) != 0) cost += Lanes.Count + 1;
                    if (Lanes.HandOf(lane) == hand) cost++;
                }
                return cost;
            }
            return Conflicts(preferred) <= Conflicts(1 - preferred) ? preferred : 1 - preferred;
        }
    }

    private static List<TimeAction> BuildTimeActions(List<List<TileHit>> moments, FingeringOptions options,
        IReadOnlyDictionary<int, TrackAxis>? axes)
    {
        var actions = new List<TimeAction>(moments.Count);
        var lastStrike = double.NegativeInfinity;
        var rollLimit = options.ResetWindow / 2;
        // 外轮是内轮整串倒过来：多出来的一下在内轮放最后（K J D F J，结尾 D F J 是一段楼梯），在外轮放最前（J F D J K，开头 J F D）。
        // 原来只把每组两个键对调，结尾变成 F D J，楼梯断开（2026-12-16 用户）。
        var outward = options.UseRoll && !options.OuterRoll;
        for (var i = 0; i < moments.Count;)
        {
            if (options.UseRoll && IsReturningRoll(moments, i, rollLimit))
            {
                // The return beat can also start the next instance of the same subdivision.
                // Reserve its hand, but decide whether it is a tap or a roll from the notes ahead.
                var unit = moments[i + 1][0].Time - moments[i][0].Time;
                AddTriple(i, keepPulse: false);
                i += 3;
                while (HasReturnSubdivision(moments, i, unit))
                {
                    AddTriple(i, keepPulse: true);
                    i += 3;
                }
                if (outward)
                {
                    i = AddOutwardRun(i, keepPulse: true);
                    continue;
                }
                Add(i, keepPulse: true);
                i++;
            }
            else if (outward)
            {
                i = AddOutwardRun(i, keepPulse: false);
            }
            else
            {
                var roll = options.UseRoll && i + 1 < moments.Count && IsFreeTap(moments[i]) && IsFreeTap(moments[i + 1])
                    && moments[i + 1][0].Time - moments[i][0].Time <= rollLimit + Epsilon;
                Add(i, roll);
                i += roll ? 2 : 1;
            }
        }
        return actions;

        // 三下一组、后面空一格：内轮 K J F，外轮 J F D。
        void AddTriple(int i, bool keepPulse)
        {
            Add(i, roll: !outward, keepPulse: keepPulse);
            Add(outward ? i + 1 : i + 2, roll: outward, keepPulse: true);
        }

        // 从 start 起的一整串快速单点（只有一下也算）：奇数下时先落一下，其余两下一组。返回下一个时刻。
        int AddOutwardRun(int start, bool keepPulse)
        {
            var end = start + 1;
            while (end < moments.Count && IsFreeTap(moments[end - 1]) && IsFreeTap(moments[end]) && Gap(end) <= rollLimit + Epsilon
                && !(end + 1 < moments.Count && Gap(end) > 1.5 * Gap(end + 1) && IsReturningRoll(moments, end, rollLimit))) end++;
            if ((end - start) % 2 != 0)
            {
                Add(start++, keepPulse: keepPulse);
                keepPulse = false;
            }
            for (; start < end; start += 2)
            {
                Add(start, roll: true, keepPulse: keepPulse);
                keepPulse = false;
            }
            return end;
        }

        double Gap(int i) => moments[i][0].Time - moments[i - 1][0].Time;

        void Add(int i, bool roll = false, bool keepPulse = false)
        {
            var hit = moments[i][0];
            var connected = keepPulse || hit.Time - lastStrike <= options.ResetWindow + Epsilon;
            var axis = TrackAxis.None;
            axes?.TryGetValue(hit.TileIndex, out axis);
            actions.Add(new TimeAction(i, hit.Time, roll ? 2 : moments[i].Count, roll, axis, connected));
            lastStrike = roll ? moments[i + 1][0].Time : hit.Time;
        }
    }

    // A gradually slowing alternating line should not switch to single-hand taps the
    // instant one gap crosses the reset setting. Give an established slowdown a release
    // margin. Constant gaps, sudden tempo changes, holds and chords keep the normal reset.
    private static void LinkSlowingSingles(List<TimeAction> actions, List<List<TileHit>> moments, double reset)
    {
        var increasing = 0;
        var previousGap = 0d;
        for (var i = 1; i < actions.Count; i++)
        {
            var before = actions[i - 1];
            var current = actions[i];
            if (before.Roll || current.Roll || !IsFreeTap(moments[before.Moment]) || !IsFreeTap(moments[current.Moment]))
            {
                increasing = 0;
                previousGap = 0;
                continue;
            }
            var gap = current.Time - before.Time;
            increasing = gap > previousGap + Epsilon && gap <= previousGap * 1.15 ? increasing + 1 : 0;
            if (!current.ContinuesPhrase && before.ContinuesPhrase && increasing >= 3 && gap <= 1.2 * reset + Epsilon)
                actions[i] = current with { ContinuesPhrase = true };
            previousGap = gap;
        }
    }

    // Doubles with the same intervening single establish a pulse. A change in subdivision
    // can change the required hands even when the doubles themselves are still equally spaced.
    private static void LinkRecurringDoubles(List<TimeAction> actions, double resetWindow)
    {
        for (var i = 4; i < actions.Count; i++)
        {
            if (!actions[i].IsDouble || !actions[i - 2].IsDouble || !actions[i - 4].IsDouble
                || actions[i - 1].Presses != 1 || actions[i - 3].Presses != 1) continue;
            var period = actions[i - 2].Time - actions[i - 4].Time;
            var nextPeriod = actions[i].Time - actions[i - 2].Time;
            if (Math.Min(period, nextPeriod) <= resetWindow + Epsilon || !MatchesInterval(nextPeriod, period)) continue;
            if (!MatchesInterval(actions[i].Time - actions[i - 1].Time, actions[i - 2].Time - actions[i - 3].Time)) continue;
            LinkSingle(i - 3);
            LinkSingle(i - 1);
        }

        void LinkSingle(int single)
        {
            // When either neighbour needs the other hand, keep that single opposite both doubles.
            // With ample recovery on both sides it can still be a dominant-hand tap.
            if (actions[single].ContinuesPhrase == actions[single + 1].ContinuesPhrase) return;
            var gap = actions[single].ContinuesPhrase ? single + 1 : single;
            actions[gap] = actions[gap] with { ContinuesPhrase = true };
        }
    }

    private static int PhraseStartingHand(List<TimeAction> actions, int start, int end, bool oppositeChordHand)
    {
        var defaultHand = !actions[start].Roll && actions[start].Presses > 1 && oppositeChordHand ? 0 : 1;
        // Compare both possible starts for the whole connected phrase. Each roll or double uses
        // an extra finger. A triple adds a pair on one hand, a four-key chord loads both equally.
        var hasChord = false;
        var chordBalance = 0;
        var rollBalance = 0;
        var axisBalance = 0;
        var sign = 1; // +1 means this action falls on the dominant hand when that hand starts.
        for (var i = start; i < end; i++)
        {
            var action = actions[i];
            if (i != start) sign = -sign;
            if (action.Roll) rollBalance += sign;
            else if (action.Presses is 2 or 3)
            {
                hasChord = true;
                chordBalance += oppositeChordHand ? -sign : sign;
            }
            if (i == start) continue;
            var before = actions[i - 1];
            if (before.Presses is not (2 or 3) && action.Presses is not (2 or 3)) continue;
            if (before.Axis == TrackAxis.None || action.Axis == TrackAxis.None || before.Axis == action.Axis) continue;
            axisBalance += action.Axis == TrackAxis.Horizontal ? sign : -sign;
        }
        if (!hasChord) return defaultHand;
        // An uninterrupted burst starting with two fast doubles has to share them. Start
        // on the configured chord hand unless a later run of rolls favours a different start.
        if (rollBalance == 0 && start + 1 < end && actions[start].IsDouble && actions[start + 1].IsDouble) return defaultHand;
        // An explicit choice of the other chord hand takes priority over the usual load preference.
        var loadBalance = oppositeChordHand && chordBalance != 0 ? chordBalance : chordBalance + rollBalance;
        if (loadBalance != 0) return loadBalance > 0 ? 1 : 0;
        if (axisBalance != 0) return axisBalance > 0 ? 1 : 0;
        if (chordBalance != 0) return chordBalance > 0 ? 1 : 0;
        return defaultHand;
    }

    private static bool IsFreeTap(List<TileHit> moment) => moment.Count == 1 && moment[0].HoldSeconds == 0;

    private static bool MatchesInterval(double actual, double expected) => Math.Abs(actual - expected) <= .04 * expected + Epsilon;

    private static bool IsReturningRoll(List<List<TileHit>> moments, int i, double limit)
    {
        if (i + 3 >= moments.Count) return false;
        // Relative tolerance admits a small tempo drift around a repeated subdivision.
        var unit = moments[i + 1][0].Time - moments[i][0].Time;
        if (unit <= Epsilon || (unit > limit && !MatchesInterval(unit, limit))) return false;
        if (!HasReturnSubdivision(moments, i, unit)) return false;
        var pulse = 4 * unit;
        return HasReturnSubdivision(moments, i + 3, unit)
            || (i > 0 && MatchesInterval(moments[i][0].Time - moments[i - 1][0].Time, pulse))
            || (i + 4 < moments.Count && MatchesInterval(moments[i + 4][0].Time - moments[i + 3][0].Time, pulse));
    }

    private static bool HasReturnSubdivision(List<List<TileHit>> moments, int start, double unit)
    {
        if (start + 3 >= moments.Count) return false;
        for (var offset = 0; offset <= 3; offset++)
        {
            var i = start + offset;
            if (!IsFreeTap(moments[i])) return false;
            if (offset > 0 && !MatchesInterval(moments[i][0].Time - moments[i - 1][0].Time, offset == 3 ? 2 * unit : unit))
                return false;
        }
        return true;
    }
}
