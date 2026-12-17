using System;
using System.Collections.Generic;

namespace RhythmHint.Core;

public static partial class NotePlanner
{
    // 下标与最终落点一一对应。轮指只在第一音登记，尾音由整组处理。
    private enum StepKind { Fixed, Single, Return, Roll }

    private readonly record struct FourKeyStep(StepKind Kind, int Lane, bool Linked = false)
    {
        public int Hand => Lanes.HandOf(Lane);
        public bool IsTap => Kind is StepKind.Single or StepKind.Return;
    }

    // 强弱拍可能调整单音或整组轮指的分手。只读取最终采纳的结果。
    private static void UpdateAccentedSteps(FourKeyStep[] steps, List<PlannedNote> notes,
        FingeringOptions options, BeatAccent accent)
    {
        for (var i = 0; i < steps.Length; i++)
        {
            var step = steps[i];
            if (step.Kind == StepKind.Fixed) continue;
            var linked = step.Linked || accent.ExtendsAlternation(i);
            foreach (var hit in notes[i].Lanes)
                steps[i] = step with { Lane = hit.Key, Linked = linked };
        }

        // 强弱拍可能把直角段之间的拆拍改成一组新轮指。二号键只能与紧邻的同手一号键成组。
        for (var i = 0; i < steps.Length; i++)
        {
            var step = steps[i];
            if (!step.IsTap || step.Lane == Lanes.IndexLane(step.Hand)) continue;
            var partner = options.OuterRoll ? i + 1 : i - 1;
            if (partner < 0 || partner >= steps.Length || !steps[partner].IsTap
                || steps[partner].Lane != Lanes.Partner(step.Lane))
            {
                steps[i] = default;
                continue;
            }
            var first = Math.Min(i, partner);
            steps[first] = new FourKeyStep(StepKind.Roll, steps[first].Lane);
            steps[first + 1] = default;
        }
    }

    // 只在自动 4K 的完整时间线上换指。此时轨道仍是逻辑编号，用镜像后的手区查设置，
    // 同手互换与最终的左右镜像、整手互换可交换顺序，因而无需再复制一次音符。
    private static void ApplyFourKeyFingering(FourKeyStep[] steps, List<PlannedNote> notes, FingeringOptions options)
    {
        var fingers = options.Fingers4;
        var minimum = fingers.AlternateMin is >= 2 and <= 4 ? fingers.AlternateMin : 3;
        var heldUntil = new[] { double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity };
        for (var i = 0; i < steps.Length;)
        {
            var step = steps[i];
            if (step.Kind == StepKind.Fixed)
            {
                var note = notes[i++];
                foreach (var hit in note.Lanes)
                    if (hit.Value > 0) heldUntil[hit.Key] = Math.Max(heldUntil[hit.Key], note.Time + hit.Value);
            }
            else if (step.Kind == StepKind.Roll)
            {
                var other = Lanes.Partner(step.Lane);
                if (Swap(FourKeyUse.Roll, step.Hand) && Free(other, i) && Free(step.Lane, i + 1))
                {
                    Move(i, other);
                    Move(i + 1, step.Lane);
                }
                i += 2;
            }
            else if (step.Kind == StepKind.Return)
            {
                // [KJ] F [KJ] F J 的三个回拍独立选指，不能把末尾 J 并入下一串交替。
                Tap(i++, fingers.AlternateReturns ? FourKeyUse.Alternate : FourKeyUse.Single);
            }
            else
            {
                var end = i + 1;
                while (end < steps.Length && steps[end].Kind == StepKind.Single && steps[end].Linked
                    && steps[end].Hand != steps[end - 1].Hand) end++;
                var use = end - i >= minimum ? FourKeyUse.Alternate : FourKeyUse.Single;
                while (i < end) Tap(i++, use);
            }
        }

        bool Swap(FourKeyUse use, int hand) => fingers.Swaps(use, options.LeftHanded ? 1 - hand : hand);
        bool Free(int lane, int i) => heldUntil[lane] < notes[i].Time - Epsilon;

        void Tap(int i, FourKeyUse use)
        {
            var target = Lanes.Partner(steps[i].Lane);
            if (Swap(use, steps[i].Hand) && Free(target, i)) Move(i, target);
        }

        void Move(int i, int lane)
        {
            var lanes = notes[i].Lanes;
            lanes.Clear();
            lanes.Add(lane, 0);
        }
    }
}
