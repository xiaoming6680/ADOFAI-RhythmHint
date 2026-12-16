using System;
using System.Collections.Generic;

namespace RhythmHint.Core;

// 按原谱时间给主副手分拍打分。输出是候选落点，交由强弱拍检查上下文，不能直接当作手序。
internal sealed partial class BeatAccent
{
    private const int Left = 0, Main = 1, Unassigned = -1;
    private const double Epsilon = 1e-6;

    private readonly record struct Attack(TileHit Hit, int Presses, bool DuringHold)
    {
        public bool IsChord => Presses > 1;
        public bool Double => Presses == 2;
    }

    private static int[] SuggestPhase(List<List<TileHit>> moments, List<PlannedNote> notes, FingeringOptions options, int[] original)
    {
        var attacks = new Attack[notes.Count];
        var held = double.NegativeInfinity;
        for (var i = 0; i < attacks.Length; i++)
        {
            var hit = moments[i][0];
            foreach (var part in moments[i])
                if (part.HoldSeconds > 0) held = Math.Max(held, hit.Time + part.HoldSeconds);
            attacks[i] = new Attack(hit, moments[i].Count, held >= hit.Time - Epsilon);
        }
        var phase = (int[])original.Clone();
        var rolls = new int[notes.Count];
        for (var i = 0; i < rolls.Length; i++) rolls[i] = Unassigned;
        if (options.UseRoll) AssignRolls(attacks, rolls, options.OuterRoll);

        // Near a hold or a multi-hand chord, keep the grouped notes and its release handling.
        var blockedUntil = double.NegativeInfinity;
        var start = 0;
        for (var i = 0; i < notes.Count; i++)
        {
            var attack = attacks[i];
            if (attack.DuringHold || attack.Presses > 2)
                foreach (var hold in notes[i].Lanes.Values)
                    blockedUntil = Math.Max(blockedUntil, attack.Hit.Time + hold + options.JackWindow);
            if (attack.Hit.Time <= blockedUntil || (i + 1 < notes.Count &&
                (attacks[i + 1].DuringHold || attacks[i + 1].Presses > 2) && Gap(attacks, i + 1) <= options.JackWindow))
            {
                Arrange(start, i);
                start = i + 1;
            }
            else if (i > start && Gap(attacks, i) > 4 * Math.Max(options.JackWindow, options.ResetWindow))
            {
                Arrange(start, i);
                start = i;
            }
        }
        Arrange(start, notes.Count);
        return phase;

        void Arrange(int first, int end)
        {
            if (end - first < 2) return;
            var parents = new int[end - first, 2];
            var dotted = FindDottedPulse(attacks, first, end);
            var left = 0.0;
            var right = 0.0;
            var tieHand = Main;
            var alternatingLimit = Math.Max(options.ResetWindow, .85 * options.JackWindow);
            for (var i = first; i < end; i++)
            {
                var before = i == first ? double.PositiveInfinity : Gap(attacks, i);
                var after = i + 1 == end ? double.PositiveInfinity : Gap(attacks, i + 1);
                var steps = dotted[i - first];
                var change = steps == 0 ? ChangeScore(i, before, alternatingLimit, first, end)
                    : steps % 2 == 0 ? -5 : 5;
                var fromRight = right + change > left;
                var fromLeft = left + change > right;
                parents[i - first, Left] = fromRight ? Main : Left;
                parents[i - first, Main] = fromLeft ? Left : Main;
                var nextLeft = fromRight ? right + change : left;
                var nextRight = fromLeft ? left + change : right;
                // A break and a slower pulse both anchor the main hand. Between
                // anchors the better phase is chosen using both ends of the phrase.
                var preference = before > alternatingLimit && after > alternatingLimit ? 1.5 : .05;
                if (steps != 0) preference = .05;
                if (before > 1.5 * alternatingLimit) preference += .6;
                if (after > 1.5 * alternatingLimit) preference += .35;
                if (attacks[i].Double) preference += 1;
                // 两手得分接近时，在恢复窗口内优先继续交替。只作为弱偏好，
                // 避免时间分组先选的主手压过另一相位前后都能接上的主拍。
                tieHand = i > first && before < options.JackWindow - Epsilon
                    && original[i - 1] is J or F && original[i] is J or F
                    ? 1 - tieHand : notes[i].PairHand;
                preference += tieHand == Main ? .04 : -.04;
                var forced = rolls[i] >= 0 ? Lanes.HandOf(rolls[i]) : Unassigned;
                if (attacks[i].Double && options.ChordsOnOtherHand) forced = notes[i].PairHand;
                left = forced == Main ? double.NegativeInfinity : nextLeft;
                right = forced == Left ? double.NegativeInfinity : nextRight + preference;
            }

            var hand = right >= left ? Main : Left;
            for (var i = end - 1; i >= first; i--)
            {
                var lane = rolls[i] >= 0 ? rolls[i] : Lanes.IndexLane(hand);
                phase[i] = 1 << lane;
                if (attacks[i].Double) phase[i] |= 1 << Lanes.Partner(lane);
                hand = parents[i - first, hand];
            }
        }

        double ChangeScore(int i, double gap, double limit, int first, int end)
        {
            if (gap <= limit) return 5;
            // A skipped subdivision advances the same alternating clock. E.g.
            // 75, 150, 75 ms gives switch, stay, switch; 225 spans three ticks.
            for (var distance = 1; distance <= 4; distance++)
            {
                var prior = i - distance > first ? Gap(attacks, i - distance) : double.PositiveInfinity;
                var next = i + distance < end ? Gap(attacks, i + distance) : double.PositiveInfinity;
                var tick = Math.Min(prior, next);
                if (tick <= Epsilon || tick > limit || tick < gap / 4.1) continue;
                var steps = (int)Math.Round(gap / tick);
                if (steps >= 2 && Similar(gap, steps * tick)) return steps % 2 == 0 ? -3 : 3;
            }
            return 0;
        }

    }

    // Look for recurring ratios of 2:3 or 3:4 to establish a slower subdivision.
    // Extend it only over single taps that stay on this grid, up to a change in cadence.
    private static int[] FindDottedPulse(Attack[] attacks, int first, int end)
    {
        var steps = new int[end - first];
        for (var i = first + 1; i + 1 < end; i++)
        {
            var a = Gap(attacks, i);
            var b = Gap(attacks, i + 1);
            var small = Math.Min(a, b);
            var large = Math.Max(a, b);
            if (!Similar(large, 1.5 * small) && !Similar(large, 4 * small / 3)) continue;
            var tick = Similar(large, 1.5 * small) ? small / 2 : small / 3;
            if (tick < .1 || tick > .20 || Count(i) == 0 || Count(i + 1) == 0) continue;
            var lo = i;
            while (lo > first + 1 && Count(lo - 1) > 0 && steps[lo - first - 1] == 0) lo--;
            var hi = i + 2;
            while (hi < end && Count(hi) > 0) hi++;
            var dotted = 0;
            var even = 0;
            for (var j = lo; j < hi; j++)
            {
                var n = Count(j);
                if (n == 3) dotted++;
                if (n % 2 == 0) even++;
            }
            if (dotted >= 2 && even >= 2)
                for (var j = lo; j < hi; j++) steps[j - first] = Count(j);
            i = hi - 2;

            int Count(int j)
            {
                if (attacks[j - 1].IsChord || attacks[j].IsChord) return 0;
                var gap = Gap(attacks, j);
                var n = (int)Math.Round(gap / tick);
                return n >= 1 && n <= 4 && Similar(gap, n * tick) ? n : 0;
            }
        }
        return steps;
    }

    // 外轮是内轮整串倒过来（见 NotePlanner.BuildTimeActions）：奇数下时多出来的一下在开头，落在主手一号键。
    private static void AssignRolls(Attack[] attacks, int[] lanes, bool outerFirst)
    {
        var cycle = outerFirst ? new[] { 3, 2, 0, 1 } : new[] { 2, 3, 1, 0 };
        int Outward(int step, int count) => count % 2 == 0 ? cycle[step % 4] : step == 0 ? cycle[0] : cycle[(step + 1) % 4];
        for (var start = 0; start + 1 < attacks.Length;)
        {
            var end = start;
            var interval = Gap(attacks, start + 1);
            if (interval > .071 || interval <= Epsilon || IsHeldOrDouble(attacks[start]))
            {
                start++;
                continue;
            }

            while (end + 1 < attacks.Length && !IsHeldOrDouble(attacks[end + 1]) && Similar(interval, Gap(attacks, end + 1)))
                end++;

            var count = end - start + 1;
            var veryDense = interval <= .064;
            if (count >= 4 && (veryDense || count >= 12))
            {
                for (var i = start; i <= end; i++) lanes[i] = outerFirst ? cycle[(i - start) % cycle.Length] : Outward(i - start, count);
                if (!outerFirst)
                {
                    if (count == 4 && interval > .055)
                    {
                        lanes[start + 1] = Lanes.IndexLane(Left);
                        lanes[end - 1] = Lanes.IndexLane(Main);
                        lanes[end] = Lanes.Partner(lanes[end - 1]);
                    }
                }
                else if (count == 4 && interval > .055)
                {
                    lanes[end - 1] = Lanes.IndexLane(Left);
                    lanes[end] = Lanes.IndexLane(Main);
                }
                else if (Gap(attacks, end + 1) >= interval * 1.97 && (lanes[end] == 0 || lanes[end] == 3))
                {
                    lanes[end] = Lanes.Partner(lanes[end]);
                }
            }
            else if (count == 3)
            {
                // In the borderline speed range, a three-tap fill can either lead
                // back onto the main pulse or finish before a rest. Read its exit.
                var pulse = 4 * interval;
                var onMainPulse = !veryDense && start > 0 && end + 1 < attacks.Length
                    && Similar(pulse, Gap(attacks, start - 1))
                    && Similar(pulse, Gap(attacks, start))
                    && !attacks[start - 1].IsChord && !attacks[start].DuringHold
                    && !attacks[end + 1].IsChord && !attacks[end + 1].DuringHold;
                var exitGap = Gap(attacks, end + 1);
                var returnsOnPulse = onMainPulse && Similar(pulse, attacks[end + 1].Hit.Time - attacks[start].Hit.Time)
                    && Similar(pulse, Gap(attacks, end + 2));
                if (veryDense || returnsOnPulse)
                {
                    lanes[start] = cycle[0];
                    lanes[start + 1] = outerFirst ? cycle[1] : cycle[2];
                    lanes[end] = outerFirst ? Lanes.IndexLane(Left) : cycle[3];
                    if (returnsOnPulse) lanes[end + 1] = Lanes.IndexLane(Main);
                }
                else if (onMainPulse && exitGap >= pulse - Epsilon)
                {
                    lanes[start] = Lanes.IndexLane(Main);
                    lanes[start + 1] = Lanes.IndexLane(Left);
                    lanes[end] = Lanes.IndexLane(Main);
                }
            }

            // A cadence change can leave the same onset at the edge of both runs.
            start = Math.Max(start + 1, end);
        }
    }

    private static bool IsHeldOrDouble(Attack attack) => attack.IsChord || attack.Hit.HoldSeconds > 0;
    private static double Gap(Attack[] attacks, int i) => i > 0 && i < attacks.Length
        ? attacks[i].Hit.Time - attacks[i - 1].Hit.Time : double.PositiveInfinity;
    private static bool Similar(double first, double second) => Math.Abs(first - second) <= Math.Max(.001, first * .035);
}
