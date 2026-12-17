using RhythmHint.Core;

namespace RhythmHint.Core.Tests.Classic;

using FingeringOptions = RhythmHint.Core.Classic.FingeringOptions;
using NotePlanner = RhythmHint.Core.Classic.NotePlanner;

public class PlannerTests
{
    private const double Beat = 60.0 / 160;
    private static readonly FingeringOptions Fingering = new();

    private static List<TileHit> Run(double start, int count, double gap, int firstIndex = 1) =>
        Enumerable.Range(0, count).Select(i => new TileHit(firstIndex + i, start + (i * gap))).ToList();

    private static int[] LanesOf(IEnumerable<PlannedNote> notes) => notes.Select(n => n.Lanes.Keys.First()).ToArray();

    private static List<TileHit> Gaps(double start, params double[] gaps)
    {
        var t = start;
        var tiles = new List<TileHit> { new(1, t) };
        foreach (var g in gaps)
        {
            tiles.Add(new TileHit(tiles.Count + 1, t += g));
        }

        return tiles;
    }

    [Theory]
    [InlineData(0.2)]
    [InlineData(0.3)]
    [InlineData(0.6)]
    public void SlowNotesStayOnRightIndex(double gap)
    {
        // 原版「全节奏提示」作者和 LaneReader：间隔超过主手重置间隔（165 ms）时一根手指就点得过来，右手食指连点
        var lanes = LanesOf(NotePlanner.Plan(Run(1.0, 12, gap), Fingering));

        Assert.All(lanes, l => Assert.Equal(2, l));
    }

    [Theory]
    [InlineData(0.09)]
    [InlineData(0.12)]
    [InlineData(0.13)]
    public void MediumSpeedAlternatesIndexFingers(double gap)
    {
        // 66–130 ms（重置间隔默认 130 ms 的一半到它）：两只手的食指轮流，从右手开始 J F J F
        var lanes = LanesOf(NotePlanner.Plan(Run(1.0, 12, gap), Fingering));

        Assert.Equal(Enumerable.Range(0, 12).Select(i => i % 2 == 0 ? 2 : 1), lanes);
    }

    [Fact]
    public void VeryFastRunRollsOuterFingerFirst()
    {
        // 82 ms 以内一根手指来不及：同一只手两根手指轮流，外侧手指先落，K J D F（用户习惯的 4312）
        var lanes = LanesOf(NotePlanner.Plan(Run(1.0, 12, 0.06), Fingering));

        Assert.Equal(Enumerable.Range(0, 12).Select(i => new[] { 3, 2, 0, 1 }[i % 4]), lanes);
    }

    [Fact]
    public void InnerRollPutsIndexFingerFirst()
    {
        var lanes = LanesOf(NotePlanner.Plan(Run(1.0, 8, 0.06), new FingeringOptions { OuterRoll = false }));

        Assert.Equal(Enumerable.Range(0, 8).Select(i => new[] { 2, 3, 1, 0 }[i % 4]), lanes);
    }

    [Fact]
    public void RollCanBeTurnedOff()
    {
        // 关掉轮指：再快也只用两根食指交替
        var lanes = LanesOf(NotePlanner.Plan(Run(1.0, 12, 0.04), new FingeringOptions { UseRoll = false }));

        Assert.Equal(Enumerable.Range(0, 12).Select(i => i % 2 == 0 ? 2 : 1), lanes);
    }

    [Fact]
    public void BurstInsideSlowRunAlternatesInsteadOfRolling()
    {
        // 复现：Machinegun 30.0s，188 ms 一下中间夹着两下 94 ms，旧规则排成「右左左右」。
        // 现在 94 ms 只是两根食指轮流：慢的单指、快的交替、停下回右手
        var lanes = LanesOf(NotePlanner.Plan(Gaps(1.0, 0.188, 0.094, 0.094, 0.188, 0.188), Fingering));

        Assert.Equal(new[] { 2, 2, 1, 2, 2, 2 }, lanes);
    }

    [Fact]
    public void EveryPauseReturnsToRightHand()
    {
        // 用户：优先右手起手。停顿之后（超过主手重置间隔）不管上一下是谁，都回到右手
        // （轮指段外侧手指先落，所以是 K J …；其余都是右手食指 J）
        var tiles = new List<TileHit>();
        var starts = new List<int>();
        var t = 1.0;
        foreach (var (count, gap) in new[] { (2, 0.12), (3, 0.12), (4, 0.06), (5, 0.06), (6, 0.094), (7, 0.045), (3, 0.05) })
        {
            starts.Add(tiles.Count);
            tiles.AddRange(Run(t, count, gap, tiles.Count + 1));
            t += ((count - 1) * gap) + 0.4;
        }

        var lanes = LanesOf(NotePlanner.Plan(tiles, Fingering));

        Assert.All(starts, s => Assert.Equal(1, Lanes.HandOf(lanes[s])));
        Assert.All(starts.Take(2).Append(starts[4]), s => Assert.Equal(2, lanes[s]));
    }

    [Fact]
    public void IsolatedNotesStartOnRightHand()
    {
        var tiles = new[] { new TileHit(1, 0.0), new TileHit(2, 0.75 * 4), new TileHit(3, (0.75 * 4) + (Beat * 1.5)) };

        Assert.Equal(new[] { 2, 2, 2 }, LanesOf(NotePlanner.Plan(tiles, Fingering)));
    }

    [Fact]
    public void SameRhythmGetsSameShape()
    {
        // 只看间隔：节奏相同的两段排出来完全一样，方便记
        var first = Gaps(1.0, 0.1, 0.05, 0.05, 0.2, 0.1, 0.06);
        var second = Gaps(5.0, 0.1, 0.05, 0.05, 0.2, 0.1, 0.06).Select(x => x with { TileIndex = x.TileIndex + 7 });
        var notes = NotePlanner.Plan(first.Concat(second).ToList(), Fingering);

        Assert.Equal(LanesOf(notes.Take(7)), LanesOf(notes.Skip(7)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NoSameLaneTwiceInARowWhenFast(bool chordsOnOtherHand)
    {
        // 同一条轨道连续按两下（中间没有别的音符）至少隔 JackWindow
        var options = new FingeringOptions { ChordsOnOtherHand = chordsOnOtherHand };
        var rng = new Random(11);
        for (var round = 0; round < 50; round++)
        {
            var t = 0.0;
            var tiles = new List<TileHit>();
            for (var i = 0; i < 150; i++)
            {
                t += 0.04 + (rng.NextDouble() * 0.35);
                tiles.Add(new TileHit(tiles.Count + 1, t));
                if (rng.Next(5) == 0)
                {
                    tiles.Add(new TileHit(tiles.Count + 1, t + 0.01)); // 夹一些双押
                }
            }

            var notes = NotePlanner.Plan(tiles, options);

            for (var i = 1; i < notes.Count; i++)
            {
                var shared = notes[i].Lanes.Keys.Intersect(notes[i - 1].Lanes.Keys).Any();
                Assert.False(shared && notes[i].Time - notes[i - 1].Time < options.JackWindow,
                    $"第 {round} 轮，{notes[i].Time:F3}s 和上一下用了同一条轨道");
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ChordsAreAlwaysOneHand(bool chordsOnOtherHand)
    {
        // 复现：出现过左右手各一个的双押（轨道 0 + 3）。冰与火玩家的双押只能是同一只手：12 或 34（轨道 0+1 或 2+3）
        var options = new FingeringOptions { ChordsOnOtherHand = chordsOnOtherHand };
        var rng = new Random(5);
        for (var round = 0; round < 50; round++)
        {
            var t = 0.0;
            var tiles = new List<TileHit>();
            for (var i = 0; i < 150; i++)
            {
                t += 0.045 + (rng.NextDouble() * 0.3);
                tiles.Add(new TileHit(tiles.Count + 1, t));
                for (var extra = rng.Next(4) == 0 ? 1 + rng.Next(2) : 0; extra > 0; extra--)
                {
                    tiles.Add(new TileHit(tiles.Count + 1, t + 0.012 * extra)); // 双押 / 三押（伪双押）
                }
            }

            foreach (var n in NotePlanner.Plan(tiles, options).Where(n => n.IsChord))
            {
                var lanes = n.Lanes.Keys.ToArray();
                // 三押必然用到两只手：按双押的那只手两个键，另一只手一个键（用户：三押跟着双押用手走）
                var ok = lanes.Length == 3
                    ? lanes.Count(l => Lanes.HandOf(l) == n.PairHand) == 2
                    : lanes.SequenceEqual(new[] { 0, 1 }) || lanes.SequenceEqual(new[] { 2, 3 });
                Assert.True(ok, $"第 {round} 轮 {n.Time:F3}s 按轨道 {string.Join("+", lanes)}");
            }
        }
    }

    [Fact]
    public void ChordsPreferRightHand()
    {
        // 用户：有双押的歌优先右手双押（J K），不要总是左右换
        foreach (var (gap, every) in new[] { (0.25, 4), (0.2, 3), (0.1, 4), (0.15, 2) })
        {
            var tiles = new List<TileHit>();
            for (var i = 0; i < 24; i++)
            {
                var time = 1.0 + (i * gap);
                tiles.Add(new TileHit(tiles.Count + 1, time));
                if (i % every == 0)
                {
                    tiles.Add(new TileHit(tiles.Count + 1, time + 0.01));
                }
            }

            var notes = NotePlanner.Plan(tiles, Fingering);

            Assert.All(notes.Where(n => n.IsChord), n => Assert.Equal(new[] { 2, 3 }, n.Lanes.Keys.ToArray()));
        }
    }

    [Fact]
    public void ChordsCanPreferTheOtherHand()
    {
        // 玩家反馈：双押用手和惯用手分开设置。右手为主手、双押选另一只手：双押优先左手 D+F
        var options = new FingeringOptions { ChordsOnOtherHand = true };
        foreach (var (gap, every) in new[] { (0.25, 4), (0.2, 3), (0.1, 4), (0.15, 2) })
        {
            var tiles = new List<TileHit>();
            for (var i = 0; i < 24; i++)
            {
                var time = 1.0 + (i * gap);
                tiles.Add(new TileHit(tiles.Count + 1, time));
                if (i % every == 0)
                {
                    tiles.Add(new TileHit(tiles.Count + 1, time + 0.01));
                }
            }

            var notes = NotePlanner.Plan(tiles, options);

            Assert.All(notes.Where(n => n.IsChord), n => Assert.Equal(new[] { 0, 1 }, n.Lanes.Keys.ToArray()));
        }
    }

    [Fact]
    public void SinglesNextToLeftChordMoveToRightHand()
    {
        // 双押在左手时反过来：双押前后的单押放右手，让左手专心按双押
        var tiles = new List<TileHit> { new(1, 1.0), new(2, 1.11), new(3, 1.135), new(4, 1.33) };

        var notes = NotePlanner.Plan(tiles, new FingeringOptions { ChordsOnOtherHand = true });

        Assert.Equal(new[] { 0, 1 }, notes[1].Lanes.Keys.ToArray());
        Assert.Equal(2, notes[0].Lanes.Keys.Single());
        Assert.Equal(2, notes[2].Lanes.Keys.Single());
    }

    [Fact]
    public void NoteBeforeYieldingToRightIndexStartsOnOuterFinger()
    {
        // 下一下要让给右手食指 J（后面是左手双押）、又挨得太近：这一下先用 K，K→J 从外向内；
        // 不然这一下 J、下一下只能改 K，成了 J→K（用户：不要有 21 式）。
        // 两下隔 140 ms：超过 R 不算连打（R 以内时双押跟着轮到的手、不让手，见 ChordsInAStreamFollowTheAlternation），又不到 JackWindow
        var tiles = new List<TileHit> { new(1, 1.0), new(2, 1.14), new(3, 1.3), new(4, 1.31) };

        var notes = NotePlanner.Plan(tiles, new FingeringOptions { ChordsOnOtherHand = true });

        Assert.Equal(new[] { 3, 2 }, LanesOf(notes.Take(2)));
        Assert.Equal(new[] { 0, 1 }, notes[2].Lanes.Keys.ToArray());
    }

    [Fact]
    public void SinglesNextToRightChordMoveToLeftHand()
    {
        // 复现（用户截图）：J 单押 → J+K 双押 → J 单押，右手食指、中指配合不过来。
        // 双押前后的单押放左手，让右手专心按双押
        var tiles = new List<TileHit> { new(1, 1.0), new(2, 1.11), new(3, 1.135), new(4, 1.33) };

        var notes = NotePlanner.Plan(tiles, Fingering);

        Assert.Equal(new[] { 2, 3 }, notes[1].Lanes.Keys.ToArray());
        Assert.Equal(1, notes[0].Lanes.Keys.Single());
        Assert.Equal(1, notes[2].Lanes.Keys.Single());
    }

    /// <summary>同一只手先食指后外侧手指（F→D、J→K，用户说的「21 式」「从内向外的楼梯」），间隔不超过 ResetWindow 的。</summary>
    private static List<string> IndexToOuterSteps(List<PlannedNote> notes) =>
        notes.Zip(notes.Skip(1), (a, b) => (a, b))
            .Where(p => !p.a.IsChord && !p.b.IsChord && p.b.Time - p.a.Time <= Fingering.ResetWindow + 1e-6)
            .Where(p => (p.a.Lanes.Keys.Single(), p.b.Lanes.Keys.Single()) is (1, 0) or (2, 3))
            .Select(p => $"{p.b.Time:F3}s {p.a.Lanes.Keys.Single()}→{p.b.Lanes.Keys.Single()}")
            .ToList();

    [Theory]
    [InlineData(0.047, false)]
    [InlineData(0.1, false)]
    [InlineData(0.15, false)]
    [InlineData(0.2, false)]
    [InlineData(0.047, true)]
    [InlineData(0.1, true)]
    [InlineData(0.15, true)]
    [InlineData(0.2, true)]
    public void ChordNeighboursMoveToOtherHand(double gap, bool chordsOnOtherHand)
    {
        // 双押 单 单 单 双押 …：紧挨着右手双押的单押放左手，不和双押共用一个键；中间的照常排，
        // 不要整串都压在左手 F D 轮流（用户：不要有 21 式、从内向外的楼梯）。双押在左手时反过来
        var options = new FingeringOptions { ChordsOnOtherHand = chordsOnOtherHand };
        var chordHand = chordsOnOtherHand ? 0 : 1;
        var tiles = new List<TileHit>();
        for (var i = 0; i < 17; i++)
        {
            var time = 1.0 + (i * gap);
            tiles.Add(new TileHit(tiles.Count + 1, time));
            if (i % 4 == 0)
            {
                tiles.Add(new TileHit(tiles.Count + 1, time + 0.01));
            }
        }

        var notes = NotePlanner.Plan(tiles, options);

        Assert.All(notes.Where(n => n.IsChord), n => Assert.Equal(chordHand, Lanes.HandOf(n.Lanes.Keys.First())));
        for (var i = 1; i < notes.Count; i++)
        {
            if (notes[i].IsChord != notes[i - 1].IsChord)
            {
                var single = notes[i].IsChord ? notes[i - 1] : notes[i];
                Assert.Equal(1 - chordHand, Lanes.HandOf(single.Lanes.Keys.Single()));
            }
        }

        Assert.Empty(IndexToOuterSteps(notes));
    }

    [Fact]
    public void StreamBetweenChordsHasNoLoneNotes()
    {
        // 复现：Machinegun 71.97s，两个双押之间一长串 94 ms 的连打，中间冒出一下右手 J，成了孤立音符
        var tiles = new List<TileHit> { new(1, 1.0), new(2, 1.01) };
        tiles.AddRange(Run(1.094, 13, 0.094, firstIndex: 3));
        tiles.Add(new TileHit(16, 2.316));
        tiles.Add(new TileHit(17, 2.326));

        var notes = NotePlanner.Plan(tiles, Fingering);

        Assert.Empty(LayoutStats.LoneNotes(notes, LayoutStats.DefaultLinkGap));
        Assert.Empty(IndexToOuterSteps(notes));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NoIndexToOuterStepsInRandomCharts(bool chordsOnOtherHand)
    {
        // 用户：不要有 21 式（F→D），尽量避免从内向外的楼梯（J→K 同理）
        var options = new FingeringOptions { ChordsOnOtherHand = chordsOnOtherHand };
        var rng = new Random(23);
        for (var round = 0; round < 30; round++)
        {
            var t = 0.0;
            var tiles = new List<TileHit>();
            for (var i = 0; i < 200; i++)
            {
                t += new[] { 0.047, 0.06, 0.094, 0.12, 0.188, 0.3 }[rng.Next(6)];
                tiles.Add(new TileHit(tiles.Count + 1, t));
                if (rng.Next(8) == 0)
                {
                    tiles.Add(new TileHit(tiles.Count + 1, t + 0.01));
                }
            }

            var steps = IndexToOuterSteps(NotePlanner.Plan(tiles, options));
            Assert.True(steps.Count == 0, $"第 {round} 轮：{string.Join("；", steps.Take(5))}");
        }
    }

    [Fact]
    public void SinglesFarFromChordsKeepTheirUsualFinger()
    {
        // 离双押超过 ChordFocusWindow 的单押照常排：慢的右手食指连点
        var tiles = new List<TileHit> { new(1, 1.0), new(2, 1.01) };
        tiles.AddRange(Run(1.6, 4, 0.6, firstIndex: 3));

        var lanes = LanesOf(NotePlanner.Plan(tiles, Fingering));

        Assert.All(lanes.Skip(1), l => Assert.Equal(2, l));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FastChordStreamStillAlternatesWhenItMust(bool chordsOnOtherHand)
    {
        // 双押一个接一个且快到同一只手来不及（< JackWindow）：只能左右手轮流，不能连按；第一个放在偏好的那只手
        var tiles = new List<TileHit>();
        for (var i = 0; i < 8; i++)
        {
            tiles.Add(new TileHit(tiles.Count + 1, 1.0 + (i * 0.1)));
            tiles.Add(new TileHit(tiles.Count + 1, 1.0 + (i * 0.1) + 0.01));
        }

        var notes = NotePlanner.Plan(tiles, new FingeringOptions { ChordsOnOtherHand = chordsOnOtherHand });

        Assert.Equal(chordsOnOtherHand ? new[] { 0, 1 } : new[] { 2, 3 }, notes[0].Lanes.Keys.ToArray());
        Assert.True(notes.Zip(notes.Skip(1), (a, b) => Lanes.HandOf(a.Lanes.Keys.First()) != Lanes.HandOf(b.Lanes.Keys.First())).All(x => x));
    }

    /// <summary>一串 gap 一下的音符：S 是单押，D 是双押（两块砖相隔 15 ms）。第一下在 1 秒处，前面没有别的砖。</summary>
    private static List<TileHit> SinglesAndDoubles(string pattern, double gap)
    {
        var tiles = new List<TileHit>();
        for (var i = 0; i < pattern.Length; i++)
        {
            var t = 1.0 + (i * gap);
            tiles.Add(new TileHit(tiles.Count + 1, t));
            if (pattern[i] == 'D')
            {
                tiles.Add(new TileHit(tiles.Count + 1, t + 0.015));
            }
        }

        return tiles;
    }

    private static string KeyNames(IEnumerable<PlannedNote> notes) =>
        string.Join(" ", notes.Select(n => string.Concat(n.Lanes.Keys.OrderBy(k => k).Select(k => "DFJK"[k]))));

    [Theory]
    [InlineData(false, false, "F JK F J D F JK DF J F")]
    [InlineData(true, false, "F JK F J F J DF JK F J")]
    [InlineData(true, true, "J DF J F J F JK DF J F")]
    public void ChordsInAStreamFollowTheAlternation(bool follow, bool chordsOnOtherHand, string expected)
    {
        // 复现（fallingCB，Feral [Hard]）：125 ms 一下的单押、双押交替（单 双 单 单 单 单 双 双 单 单）。原来双押固定优先右手，
        // 紧挨在前面的单押被挪去左手，排成 F JK F J D F JK DF J F，D F 连着两下左手。连打里的双押跟着轮到的那只手，
        // 左右严格交替；停顿后起手的第一个双押仍放偏好的手，单押和双押仍不在同一只手
        var options = new FingeringOptions { ChordsOnOtherHand = chordsOnOtherHand, ChordsFollowAlternation = follow };

        var notes = NotePlanner.Plan(SinglesAndDoubles("SDSSSSDDSS", 0.125), options);

        Assert.Equal(expected, KeyNames(notes));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SlowingDownAfterAStreamChordDoesNotOverlap(bool chordsOnOtherHand)
    {
        // 全库统计（TUF 10057）：97 ms 的连打里双押跟着轮到的手放到了另一只手，紧接着节奏慢到 194 ms 的「双 单 双 单 双」。
        // 中间的单押两头都挨着双押，按原来的规则让给后面偏好手上的双押，就和前面的双押同手（叠键）；
        // 现在让给刚按的双押，后面的双押跟着这个单押换手
        var tiles = new List<TileHit>();
        foreach (var (time, chord) in new[] { (1.0, true), (1.194, false), (1.291, false), (1.388, false), (1.485, false), (1.582, true),
            (1.776, false), (1.97, true), (2.164, false), (2.358, true), (2.552, false) })
        {
            tiles.Add(new TileHit(tiles.Count + 1, time));
            if (chord)
            {
                tiles.Add(new TileHit(tiles.Count + 1, time + 0.015));
            }
        }

        var options = new FingeringOptions { ChordsOnOtherHand = chordsOnOtherHand, ChordsFollowAlternation = true };
        var notes = NotePlanner.Plan(tiles, options);

        for (var i = 1; i < notes.Count; i++)
        {
            if (notes[i].IsChord != notes[i - 1].IsChord && notes[i].Time - notes[i - 1].Time <= options.ChordFocusWindow)
            {
                var (single, chord) = notes[i].IsChord ? (notes[i - 1], notes[i]) : (notes[i], notes[i - 1]);
                Assert.NotEqual(chord.PairHand, Lanes.HandOf(single.Lanes.Keys.Single()));
            }
        }
    }

    [Theory]
    [InlineData(6)]
    [InlineData(8)]
    public void ManyKeysChordsInAStreamFollowTheAlternation(int keys)
    {
        // 同上，6K、8K 也一样：每一下左右手轮流
        var layout = KeyLayout.Of(keys);
        var notes = NotePlanner.Plan(SinglesAndDoubles("SDSSSSDDSS", 0.125), new FingeringOptions { Keys = keys, ChordsFollowAlternation = true });

        var hands = notes.Select(n => n.Lanes.Keys.Count(l => layout.HandOf(l) == 1) * 2 > n.Lanes.Count ? 'R' : 'L');
        Assert.Equal("LRLRLRLRLR", string.Concat(hands));
    }

    [Fact]
    public void Planner_MergesSimultaneousTilesIntoChord()
    {
        var tiles = new[] { new TileHit(1, 1.0), new TileHit(2, 1.005), new TileHit(3, 1.5) };

        var notes = NotePlanner.Plan(tiles, Fingering);

        Assert.Equal(2, notes.Count);
        Assert.True(notes[0].IsChord);
        Assert.Equal(2, notes[0].Lanes.Count);
    }

    [Fact]
    public void Planner_DrawsPseudoDoubleAsOneChord()
    {
        // 官方 CE-TX 的伪双押是两块相隔约 25 ms 的砖，要画成一个双押，两块都按过后才消失
        var tiles = new[] { new TileHit(1, 1.0), new TileHit(2, 1.025), new TileHit(3, 1.2125), new TileHit(4, 1.4) };

        var notes = NotePlanner.Plan(tiles, Fingering);

        Assert.Equal(3, notes.Count);
        Assert.True(notes[0].IsChord);
        Assert.Equal(1.0, notes[0].Time, 6);
        Assert.Equal(1, notes[0].TileIndex);
        Assert.Equal(2, notes[0].LastTileIndex);
    }

    [Fact]
    public void Planner_EveryTileIsCoveredByExactlyOneNote()
    {
        var rng = new Random(3);
        var t = 0.0;
        var tiles = Enumerable.Range(1, 300).Select(i => new TileHit(i, t += 0.01 + (rng.NextDouble() * 0.4))).ToList();

        var notes = NotePlanner.Plan(tiles, Fingering);

        var covered = notes.SelectMany(n => Enumerable.Range(n.TileIndex, n.LastTileIndex - n.TileIndex + 1)).ToList();
        Assert.Equal(tiles.Select(x => x.TileIndex), covered);
    }

    [Fact]
    public void DisplayClock_FreezesWhenPlayerFails()
    {
        // 复现：死后谱面还在继续流动
        var clock = new DisplayClock();

        Assert.Equal(10.0, clock.Advance(10.0, failed: false));
        Assert.Equal(10.5, clock.Advance(10.5, failed: true));
        Assert.Equal(10.5, clock.Advance(11.5, failed: true));
        Assert.Equal(10.5, clock.Advance(12.0, failed: true));

        // 重开或回检查点后恢复跟随歌曲进度
        Assert.Equal(3.0, clock.Advance(3.0, failed: false));
    }

    [Fact]
    public void BeatGrid_MusicalTempoIgnoresPowerOfTwoSpeedChanges()
    {
        // ×2、×0.5 只是砖块疏密变化，拍子不变；×1.5 才是真的换了 BPM
        var tempo = BeatGrid.MusicalTempo(new[] { (0.0, 1.0), (5.0, 2.0), (8.0, 1.0), (10.0, 1.5), (12.0, 3.0) }, 0.375);

        Assert.Equal(new[] { (0.0, 0.375), (10.0, 0.25) }, tempo);
    }

    [Fact]
    public void BeatGrid_DetectsOnBeatTimes()
    {
        var lines = BeatGrid.Build(new[] { (0.0, 0.375) }, 0, 3);

        Assert.True(BeatGrid.IsOnBeat(lines, 0.75));
        Assert.True(BeatGrid.IsOnBeat(lines, 0.755));
        Assert.False(BeatGrid.IsOnBeat(lines, 0.9375)); // 半拍
        Assert.False(BeatGrid.IsOnBeat(lines, 0.84));   // 1/4 拍
    }

    [Fact]
    public void BeatGrid_RestartsAtTempoChange()
    {
        var lines = BeatGrid.Build(new[] { (0.0, 0.5), (1.25, 0.25) }, 0, 2);

        Assert.Equal(new[] { 0.0, 0.5, 1.0, 1.25, 1.5, 1.75, 2.0 }, lines.Select(l => Math.Round(l.Time, 6)));
        Assert.True(lines[0].IsMeasure);
        Assert.True(lines[3].IsMeasure);
    }

    [Fact]
    public void LeftHandedUsesLeftIndexForSlowNotesAndLeftHandForChords()
    {
        // 用户：加左右撇子的设置。左撇子以左手为主手：慢的左手食指 F 连点，双押优先左手 D+F
        var leftHanded = new FingeringOptions { LeftHanded = true };
        var slow = Run(1.0, 8, 0.3);
        slow.Add(new TileHit(9, 4.0));
        slow.Add(new TileHit(10, 4.01));

        var notes = NotePlanner.Plan(slow, leftHanded);

        Assert.All(notes.Take(8), n => Assert.Equal(1, n.Lanes.Keys.Single()));
        Assert.Equal(new[] { 0, 1 }, notes[8].Lanes.Keys);
    }

    [Fact]
    public void LeftHandedWithChordsOnOtherHandKeepsLeftIndexAndPutsChordsOnRight()
    {
        // 惯用手和双押用手分开设：左撇子、双押用另一只手 = 慢的左手食指 F 连点，双押优先右手 J+K
        var options = new FingeringOptions { LeftHanded = true, ChordsOnOtherHand = true };
        var slow = Run(1.0, 8, 0.3);
        slow.Add(new TileHit(9, 4.0));
        slow.Add(new TileHit(10, 4.01));

        var notes = NotePlanner.Plan(slow, options);

        Assert.All(notes.Take(8), n => Assert.Equal(1, n.Lanes.Keys.Single()));
        Assert.Equal(new[] { 2, 3 }, notes[8].Lanes.Keys);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LeftHandedIsTheMirrorOfRightHanded(bool chordsOnOtherHand)
    {
        // 左撇子就是整套排法左右镜像（D↔K、F↔J）：轮指变成 D F K J，双押旁边的单押换到右手，
        // 双押同手、不出现食指→外侧手指这些约束镜像后照样成立；双押用另一只手时也一样
        var rng = new Random(31);
        for (var round = 0; round < 30; round++)
        {
            var t = 0.0;
            var tiles = new List<TileHit>();
            for (var i = 0; i < 200; i++)
            {
                t += new[] { 0.047, 0.06, 0.094, 0.12, 0.188, 0.3, 0.5 }[rng.Next(7)];
                tiles.Add(new TileHit(tiles.Count + 1, t, rng.Next(10) == 0 ? 0.2 : 0));
                if (rng.Next(6) == 0)
                {
                    tiles.Add(new TileHit(tiles.Count + 1, t + 0.01));
                }
            }

            var right = NotePlanner.Plan(tiles, new FingeringOptions { ChordsOnOtherHand = chordsOnOtherHand });
            var left = NotePlanner.Plan(tiles, new FingeringOptions { LeftHanded = true, ChordsOnOtherHand = chordsOnOtherHand });

            Assert.Equal(right.Count, left.Count);
            for (var i = 0; i < right.Count; i++)
            {
                Assert.Equal(right[i].TileIndex, left[i].TileIndex);
                Assert.Equal(right[i].LastTileIndex, left[i].LastTileIndex);
                Assert.Equal(
                    right[i].Lanes.Select(kv => (Lane: Lanes.Count - 1 - kv.Key, Hold: kv.Value)).OrderBy(x => x.Lane),
                    left[i].Lanes.Select(kv => (Lane: kv.Key, Hold: kv.Value)));
            }
        }
    }

    /// <summary>
    /// 一串连着的长按：每块按住到下一块，下一块要新按一下（工坊 DoG Nonstop Mix 的 1488–1492，五块各 0.158 秒）。
    /// 复现（2026-11-20 用户实测）：原来间隔长于 130 毫秒全排在 J 上，同一个键要掐着最后一点松开再按，单手几乎按不了。
    /// 现在上一下还按着就换另一只手接：J F J F J，长按留在各自的键上；长按松开以后的单押照常回右手食指。
    /// </summary>
    [Theory]
    [InlineData(false, new[] { 2, 2, 1, 2, 1, 2, 2, 2 })]
    [InlineData(true, new[] { 1, 1, 2, 1, 2, 1, 1, 1 })]
    public void HoldChainsHandOverToTheOtherHand(bool leftHanded, int[] expected)
    {
        var tiles = new List<TileHit> { new(1, 0.5, 0, 180) };
        for (var i = 0; i < 5; i++)
        {
            tiles.Add(new TileHit(2 + i, 1.0 + (i * 0.158), 0.158, 180));
        }

        tiles.Add(new TileHit(8, 2.3, 0, 180)); // 1.79 秒松开，隔一会儿再按
        tiles.Add(new TileHit(9, 2.8, 0, 180));

        var notes = NotePlanner.Plan(tiles, new FingeringOptions { LeftHanded = leftHanded });

        Assert.Equal(expected, LanesOf(notes));
        Assert.All(notes.Skip(1).Take(5), n => Assert.Equal(0.158, n.Lanes.Values.Single(), 6));
    }

    /// <summary>
    /// 长按到这一下还按着时，多押也放到另一只手：双押本来优先右手 J K，右手按着 J 就放左手 D F；
    /// 三押的另一只手补键避开按着的 J，补外侧 K。长按在这一下之前就松开了的不受影响。
    /// 双押在 0.6 秒后（超过 ChordFocusWindow），长按那下照常排在 J，不先让给左手。
    /// </summary>
    [Fact]
    public void ChordsAfterAHeldKeyAvoidIt()
    {
        List<PlannedNote> After(double hold, int chordSize)
        {
            var tiles = new List<TileHit> { new(1, 1.0, hold, 180) };
            for (var k = 0; k < chordSize; k++)
            {
                tiles.Add(new TileHit(2 + k, 1.6 + (k * 0.02), 0, k == 0 ? 180 : 10));
            }

            return NotePlanner.Plan(tiles, Fingering);
        }

        int[] ChordLanes(List<PlannedNote> notes) => notes[1].Lanes.Keys.OrderBy(l => l).ToArray();

        Assert.Equal(new[] { 2 }, After(0.6, 2)[0].Lanes.Keys);
        Assert.Equal(new[] { 0, 1 }, ChordLanes(After(0.6, 2)));
        Assert.Equal(new[] { 0, 1, 3 }, ChordLanes(After(0.6, 3)));
        Assert.Equal(new[] { 2, 3 }, ChordLanes(After(0.5, 2)));     // 1.5 秒就松开了：照常右手
        Assert.Equal(new[] { 1, 2, 3 }, ChordLanes(After(0.5, 3)));
    }

    /// <summary>
    /// 外轮（OuterFirst）为了不连按把轮指那一下换到另一只手时，不能换到接它长按的那只手上。
    /// 复现（TUF 校准谱 3303 的 3253–3263，时间照抄）：快速连打后接一个 2.24 秒的长按，长按先排在左手 D、接力的下一下排在 J；
    /// 外轮把长按换到 J，变成 J 按着、J 再接，同一个键松开再按。
    /// </summary>
    [Fact]
    public void OuterRollNeverMovesAHoldOntoTheHandTakingItOver()
    {
        var tiles = new List<TileHit>
        {
            new(3253, 131.0399012125343, 0, 150),
            new(3254, 131.0719012125343, 0, 180),
            new(3256, 131.07279010142318, 0, 5),
            new(3257, 131.0772345458676, 0, 25),
            new(3259, 131.10390121253428, 0, 150),
            new(3260, 131.1359012125343, 2.2399993690142708, 180),
            new(3261, 133.37590058154856, 0.1279999999999859, 12780),
            new(3263, 133.50390058154855, 0, 360),
        };

        var notes = NotePlanner.Plan(tiles, Fingering);

        for (var i = 1; i < notes.Count; i++)
        {
            var (prev, cur) = (notes[i - 1], notes[i]);
            var held = prev.Lanes.Where(kv => kv.Value > 0 && prev.Time + kv.Value > cur.Time - 1e-6).Select(kv => Lanes.HandOf(kv.Key));
            Assert.DoesNotContain(Lanes.HandOf(cur.Lanes.Keys.First()), held);
        }
    }
}
