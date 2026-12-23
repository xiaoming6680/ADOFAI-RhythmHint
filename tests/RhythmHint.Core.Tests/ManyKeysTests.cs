using RhythmHint.Core;
using RhythmHint.Reference;

namespace RhythmHint.Core.Tests;

/// <summary>
/// 6K（S D F J K L）、8K（A S D F J K L ;）的自动排键（2026-11-22 用户：不照搬 4K，参考网上多键的手法另写一套）：
/// 慢的右手食指、中速左右食指轮流；快连打先在一只手上从外往内滚，这只手的手指用完了才换另一只手（2026-11-25 用户：轮指少换手、尽量在一边轮完）；
/// 多押手指够就放在一只手上。
/// 4K 保持原分组。6K、8K 允许把紧凑三连合成一行，或在稳定换手段保留递增轮指。
/// </summary>
public class ManyKeysTests
{
    /// <summary>均匀连打。转角写成正常的 180°：读不到转角时 35 ms 以内会按时间合成多押。</summary>
    private static List<TileHit> Run(int count, double gap, double start = 1, int firstTile = 1) =>
        Enumerable.Range(0, count).Select(i => new TileHit(firstTile + i, start + (i * gap), Angle: 180)).ToList();

    /// <summary>几块转角很小、挨得很近的砖：合成一个多押。</summary>
    private static List<TileHit> Chord(int count, double time, int firstTile) =>
        Enumerable.Range(0, count).Select(i => new TileHit(firstTile + i, time + (i * 0.005), Angle: i == 0 ? 180 : 15)).ToList();

    private static int[] LanesOf(IEnumerable<PlannedNote> notes) => notes.Select(n => n.Lanes.Keys.First()).ToArray();

    private static FingeringOptions Options(int keys, int mask = 0, AccentStrength style = AccentStrength.Off) => new()
    {
        Keys = keys,
        Accent = style,
        LeftHanded = (mask & 1) != 0,
        ChordsOnOtherHand = (mask & 2) != 0,
        UseRoll = (mask & 4) == 0,
        OuterRoll = (mask & 8) == 0,
    };

    [Theory]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(8)]
    public void MovingBothHandZonesPreservesEachHoldAndTheFullTileRange(int keys)
    {
        var tiles = new List<TileHit>
        {
            new(1, 1, 0.12, 180), new(2, 1.005, 0.27, 15),
            new(3, 1.11, 0.07, 180, 3, true), new(4, 1.16, 0, 180),
            new(5, 2, 0.31, 180, 8, true),
        };
        var before = NotePlanner.Plan(tiles, Options(keys));
        var options = Options(keys, mask: 1);
        options.Roles = new HandRoles(true, true, true, true, true, true);
        var layout = KeyLayout.Of(keys);
        var after = NotePlanner.Plan(tiles, options);
        Assert.Equal(4, after.Count);
        Assert.Equal(2, after[0].LastTileIndex);
        Assert.Equal(new[] { 0.12, 0.27 }, after[0].Lanes.Values.Order());
        Assert.Equal(keys, after[3].Lanes.Count);
        Assert.All(after[3].Lanes.Values, duration => Assert.Equal(0.31, duration));
        for (var i = 0; i < before.Count; i++)
            foreach (var (lane, duration) in before[i].Lanes)
                Assert.Equal(duration, after[i].Lanes[options.Roles.MapLane(layout, layout.Mirror(lane))]);
    }

    [Fact]
    public void LayoutPutsFourKeysInTheMiddle()
    {
        // 每只手从中间往外：食指、中指、无名指、小指。4K 的 D F J K 在 6K、8K 里还是 D F J K
        Assert.Equal(new[] { 1, 0, 0, 1 }, Enumerable.Range(0, 4).Select(KeyLayout.Four.Finger));
        Assert.Equal(new[] { 2, 1, 0, 0, 1, 2 }, Enumerable.Range(0, 6).Select(KeyLayout.Six.Finger));
        Assert.Equal(new[] { 3, 2, 1, 0, 0, 1, 2, 3 }, Enumerable.Range(0, 8).Select(KeyLayout.Eight.Finger));
        Assert.Equal(new[] { 1, 2, 3, 4 }, Enumerable.Range(0, 4).Select(l => KeyLayout.Six.FromLayout(KeyLayout.Four, l)));
        Assert.Equal(new[] { 2, 3, 4, 5 }, Enumerable.Range(0, 4).Select(l => KeyLayout.Eight.FromLayout(KeyLayout.Four, l)));
        Assert.Equal(new[] { 0, 0, 0, 1, 1, 1 }, Enumerable.Range(0, 6).Select(KeyLayout.Six.HandOf));
        Assert.Equal(7, KeyLayout.Eight.Lane(1, 3));
        Assert.Equal(0, KeyLayout.Eight.Lane(0, 3));
        Assert.Throws<ArgumentOutOfRangeException>(() => KeyLayout.Of(5));
        Assert.Throws<ArgumentOutOfRangeException>(() => NotePlanner.Plan(Run(4, 0.1), new FingeringOptions { Keys = 5 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => NotePlanner.Plan(Run(4, 0.1), new FingeringOptions { Keys = 2 }));
    }

    /// <summary>
    /// 多键布局保留时间分组的左右手顺序，均匀轮指按两音一组交替。
    /// </summary>
    [Theory]
    [InlineData(6, 0.2, new[] { 3 })]
    [InlineData(8, 0.2, new[] { 4 })]
    [InlineData(6, 0.1, new[] { 3, 2 })]
    [InlineData(8, 0.1, new[] { 4, 3 })]
    [InlineData(6, 0.06, new[] { 4, 3, 1, 2 })]
    [InlineData(6, 0.02, new[] { 4, 3, 1, 2 })]
    [InlineData(8, 0.06, new[] { 5, 4, 2, 3 })]
    [InlineData(8, 0.02, new[] { 5, 4, 2, 3 })]
    public void LongRunsPreserveGroupedHandOrder(int keys, double gap, int[] cycle)
    {
        var lanes = LanesOf(NotePlanner.Plan(Run(24, gap), Options(keys)));

        Assert.Equal(Enumerable.Range(0, 24).Select(i => cycle[i % cycle.Length]), lanes);
    }

    /// <summary>
    /// 不足一组的尾音回到下一只手的主指。
    /// </summary>
    [Theory]
    [InlineData(6, 2, new[] { 4, 3 })]
    [InlineData(6, 3, new[] { 4, 3, 2 })]
    [InlineData(6, 4, new[] { 4, 3, 1, 2 })]
    [InlineData(6, 5, new[] { 4, 3, 1, 2, 3 })]
    [InlineData(6, 7, new[] { 4, 3, 1, 2, 4, 3, 2 })]
    [InlineData(8, 2, new[] { 5, 4 })]
    [InlineData(8, 3, new[] { 5, 4, 3 })]
    [InlineData(8, 4, new[] { 5, 4, 2, 3 })]
    [InlineData(8, 5, new[] { 5, 4, 2, 3, 4 })]
    [InlineData(8, 6, new[] { 5, 4, 2, 3, 5, 4 })]
    [InlineData(8, 7, new[] { 5, 4, 2, 3, 5, 4, 3 })]
    public void ShortRunsKeepPairsTogether(int keys, int count, int[] expected)
    {
        Assert.Equal(expected, LanesOf(NotePlanner.Plan(Run(count, 0.04), Options(keys))));
    }

    [Fact]
    public void RunStartsOnTheOtherHandAfterARecentNote()
    {
        // 右手食指刚按过（R 以内）：快连打从左手起，两下后交给右手
        var tiles = Run(1, 0.1).Concat(Run(4, 0.04, start: 1.1, firstTile: 2)).ToList();

        Assert.Equal(new[] { 3, 1, 2, 4, 3 }, LanesOf(NotePlanner.Plan(tiles, Options(6))));
    }

    [Fact]
    public void OuterRollOffRollsInnerFingerFirst()
    {
        var lanes = LanesOf(NotePlanner.Plan(Run(12, 0.03), Options(6, mask: 8)));

        Assert.Equal(Enumerable.Range(0, 12).Select(i => new[] { 3, 4, 2, 1 }[i % 4]), lanes);
    }

    [Fact]
    public void WithoutRollingOnlyIndexFingersAlternate()
    {
        // 轮指关掉：只用两根食指，6K、8K 也一样
        var lanes = LanesOf(NotePlanner.Plan(Run(12, 0.02), Options(8, mask: 4)));

        Assert.Equal(Enumerable.Range(0, 12).Select(i => i % 2 == 0 ? 4 : 3), lanes);
    }

    [Fact]
    public void AccentsNeverChangeTheSixKeyShortRun()
    {
        var tiles = Run(4, 0.062);
        var baseline = LanesOf(NotePlanner.Plan(tiles, Options(6)));
        foreach (var mode in Enum.GetValues<AccentStrength>())
            Assert.Equal(baseline, LanesOf(NotePlanner.Plan(tiles, Options(6, style: mode))));
    }

    /// <summary>原生多押先用时间分组确定两只手各按几键，再映射到多键布局。</summary>
    [Theory]
    [InlineData(6, 2, 0, new[] { 3, 4 })]
    [InlineData(6, 3, 0, new[] { 2, 3, 4 })]
    [InlineData(6, 4, 0, new[] { 1, 2, 3, 4 })]
    [InlineData(8, 3, 0, new[] { 3, 4, 5 })]
    [InlineData(8, 4, 0, new[] { 2, 3, 4, 5 })]
    [InlineData(6, 2, 2, new[] { 1, 2 })]
    [InlineData(6, 3, 2, new[] { 1, 2, 3 })]
    [InlineData(8, 4, 2, new[] { 2, 3, 4, 5 })]
    public void NativeChordsUseTheMappedPairs(int keys, int count, int mask, int[] expected)
    {
        var notes = NotePlanner.Plan(new[] { new TileHit(1, 1, Taps: count, Multitap: true) }, Options(keys, mask));

        Assert.Equal(expected, Assert.Single(notes).Lanes.Keys);
    }

    [Fact]
    public void NotesNextToAChordUseTheOtherHand()
    {
        // 紧挨着多押的单押放另一只手的食指，让按多押的手专心按多押
        var tiles = Run(1, 0, start: 0.95).Concat(Chord(2, 1, 2)).Concat(Run(1, 0, start: 1.08, firstTile: 4)).ToList();
        var notes = NotePlanner.Plan(tiles, Options(6));

        Assert.Equal(new[] { 2 }, notes[0].Lanes.Keys);
        Assert.Equal(new[] { 3, 4 }, notes[1].Lanes.Keys);
        Assert.Equal(new[] { 2 }, notes[2].Lanes.Keys);
    }

    /// <summary>
    /// 复现（2026-11-22 用户截图，Hello (BPM) 2023 第 34–53 秒）：双押后 15、15、30、30、30 ms 各一下再接双押，
    /// 时间分组下检查每根手指的最短休息时间，避免隔一下（30 ms）又要按 J。
    /// </summary>
    [Theory]
    [InlineData(6, 0.045)]
    [InlineData(8, 0.060)]
    public void FingersRestBetweenChordsAndShortRuns(int keys, double minRest)
    {
        var tiles = new List<TileHit>();
        for (var cycle = 0; cycle < 12; cycle++)
        {
            var t = 1 + (cycle * 0.12);
            tiles.AddRange(Chord(2, t, tiles.Count + 1));
            foreach (var dt in new[] { 0.015, 0.03, 0.06, 0.09 })
            {
                tiles.Add(new TileHit(tiles.Count + 1, t + dt, Angle: 180));
            }
        }

        tiles.AddRange(Chord(2, 1 + (12 * 0.12), tiles.Count + 1)); // 和谱里一样以双押收尾
        var notes = NotePlanner.Plan(tiles, Options(keys));
        var free = new Dictionary<int, double>();
        foreach (var note in notes)
        {
            foreach (var lane in note.Lanes.Keys)
            {
                Assert.True(!free.TryGetValue(lane, out var t0) || note.Time - t0 >= minRest - 1e-6,
                    $"{keys}K 轨道 {lane} 在 {note.Time:F3}s 只歇了 {(note.Time - t0) * 1000:F0} ms");
                free[lane] = note.Time;
            }
        }

        Assert.Empty(LayoutStats.LoneNotes(notes, LayoutStats.DefaultLinkGap));
        Assert.All(notes.Where(n => n.Lanes.Count == 2), n => Assert.Single(n.Lanes.Keys.Select(KeyLayout.Of(keys).HandOf).Distinct()));
    }

    [Fact]
    public void MultitapTileGetsAllItsKeys()
    {
        // 一块要按 6 下的双押砖：4K 只有四个键按不过；6K 六个键全按，8K 左右手各三指
        var tiles = new List<TileHit> { new(1, 1, Angle: 180), new(2, 2, Angle: 180, Taps: 6, Multitap: true), new(3, 3, Angle: 180, Taps: 8, Multitap: true) };

        Assert.Equal(new[] { 0, 1, 2, 3 }, NotePlanner.Plan(tiles, Options(4))[1].Lanes.Keys);
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5 }, NotePlanner.Plan(tiles, Options(6))[1].Lanes.Keys);
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6 }, NotePlanner.Plan(tiles, Options(8))[1].Lanes.Keys);
        Assert.Equal(Enumerable.Range(0, 8), NotePlanner.Plan(tiles, Options(8))[2].Lanes.Keys);
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5 }, NotePlanner.Plan(tiles, Options(6))[2].Lanes.Keys);
    }

    [Theory]
    [InlineData(6)]
    [InlineData(8)]
    public void LeftHandedIsTheMirror(int keys)
    {
        foreach (var hits in RandomCharts(12))
        {
            foreach (var mask in new[] { 0, 2, 8 })
            {
                var right = NotePlanner.Plan(hits, Options(keys, mask));
                var left = NotePlanner.Plan(hits, Options(keys, mask | 1));
                Assert.Equal(right.Count, left.Count);
                for (var i = 0; i < right.Count; i++)
                {
                    Assert.Equal(right[i].Lanes.Select(kv => (keys - 1 - kv.Key, kv.Value)).OrderBy(x => x.Item1), left[i].Lanes.Select(kv => (kv.Key, kv.Value)));
                }
            }
        }
    }

    /// <summary>
    /// 硬约束：每砖恰好覆盖一次，合并仅限已验证的普通砖；按键数、长按与原谱一致。
    /// 连按、孤立音符加起来不比 4K 多（排法不同，个别谱上会多几个，整体要少）。
    /// </summary>
    [Theory]
    [InlineData(6)]
    [InlineData(8)]
    public void KeepsTheHardConstraints(int keys)
    {
        var total = new Tally();
        foreach (var hits in RandomCharts(40))
        {
            foreach (var style in Enum.GetValues<AccentStrength>())
            {
                for (var mask = 0; mask < 16; mask++)
                {
                    total.Add(AssertConstraints(hits, Options(4, mask, style), Options(keys, mask, style)));
                }
            }
        }

        total.AssertNotWorse(keys);
    }

    /// <summary>本机的真实谱面（不进仓库）：工坊全部、TUF 校准谱 U10 以上，6K、8K 都守住硬约束。</summary>
    [Fact]
    public void RealChartsKeepTheHardConstraints()
    {
        var paths = new List<string>();
        var workshop = Environment.GetEnvironmentVariable("RHYTHMHINT_WORKSHOP");
        if (!string.IsNullOrEmpty(workshop) && Directory.Exists(workshop))
        {
            paths.AddRange(Directory.EnumerateFiles(workshop, "*.adofai", SearchOption.AllDirectories));
        }

        var tuf = Environment.GetEnvironmentVariable("RHYTHMHINT_TUF");
        if (!string.IsNullOrEmpty(tuf) && File.Exists(Path.Combine(tuf, "index.json")))
        {
            var index = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(Path.Combine(tuf, "index.json")));
            paths.AddRange(index.Properties()
                .Where(p => DifficultyTiers.Parse((string?)p.Value["tier"]) >= DifficultyTiers.Parse("U10"))
                .Select(p => Path.Combine(tuf, "levels", p.Name + ".adofai"))
                .Where(File.Exists));
        }

        Assert.SkipWhen(paths.Count == 0, "需要本机谱面：未设置 RHYTHMHINT_WORKSHOP / RHYTHMHINT_TUF");
        foreach (var keys in new[] { 6, 8 })
        {
            var total = new Tally();
            foreach (var path in paths)
            {
                var hits = AdofaiLevelReader.Parse(File.ReadAllText(path)).Hits();
                foreach (var mask in new[] { 0, 1, 2, 8 })
                {
                    total.Add(AssertConstraints(hits, Options(4, mask), Options(keys, mask)));
                }
            }

            total.AssertNotWorse(keys);
        }
    }

    /// <summary>连按、孤立音符的个数：多键和 4K 各一份。</summary>
    private sealed class Tally
    {
        private int _jacks;
        private int _fourJacks;
        private int _lone;
        private int _fourLone;

        public void Add(Tally t)
        {
            _jacks += t._jacks;
            _fourJacks += t._fourJacks;
            _lone += t._lone;
            _fourLone += t._fourLone;
        }

        public void Count(List<PlannedNote> many, List<PlannedNote> four, FingeringOptions o)
        {
            _jacks += Jacks(many, o);
            _fourJacks += Jacks(four, o);
            _lone += LayoutStats.LoneNotes(many, LayoutStats.DefaultLinkGap).Count;
            _fourLone += LayoutStats.LoneNotes(four, LayoutStats.DefaultLinkGap).Count;
        }

        public void AssertNotWorse(int keys)
        {
            Assert.True(_jacks <= _fourJacks, $"{keys}K 的连按 {_jacks} 个，比 4K 的 {_fourJacks} 个多");
            Assert.True(_lone <= _fourLone, $"{keys}K 的孤立音符 {_lone} 个，比 4K 的 {_fourLone} 个多");
        }
    }

    private static Tally AssertConstraints(List<TileHit> hits, FingeringOptions fourOptions, FingeringOptions options)
    {
        var layout = KeyLayout.Of(options.Keys);
        var four = NotePlanner.Plan(hits, fourOptions);
        var many = NotePlanner.Plan(hits, options);
        var index = 0;
        var reference = 0;
        foreach (var note in many)
        {
            var first = index;
            Assert.Equal(hits[first].TileIndex, note.TileIndex);
            Assert.Equal(hits[first].Time, note.Time);
            while (index < hits.Count && hits[index].TileIndex <= note.LastTileIndex) index++;
            Assert.Equal(hits[index - 1].TileIndex, note.LastTileIndex);
            var size = index - first;
            Assert.InRange(size, 1, 3);
            Assert.All(note.Lanes.Keys, lane => Assert.InRange(lane, 0, options.Keys - 1));
            if (size == 1)
            {
                Assert.Equal(Math.Min(options.Keys, Math.Max(1, hits[first].Taps)), note.Lanes.Count);
                Assert.All(note.Lanes.Values, hold => Assert.Equal(hits[first].HoldSeconds, hold));
            }
            else
            {
                Assert.Equal(size, note.Lanes.Count);
                Assert.Equal(hits.GetRange(first, size).Select(h => h.HoldSeconds).Order(), note.Lanes.Values.Order());
                Assert.Single(note.Lanes.Keys.Select(layout.HandOf).Distinct());
            }

            var original = four[reference];
            if (size == 3)
            {
                // 三押只可替换三个独立普通砖，完整跨度以及两个内角和间隔都须合格。
                var a = hits[first + 1].Time - hits[first].Time;
                var b = hits[first + 2].Time - hits[first + 1].Time;
                Assert.True(a > 0 && b > 0 && a + b <= .030002 && Math.Max(a, b) <= 1.35 * Math.Min(a, b) + .000002);
                for (var j = 0; j < 3; j++)
                {
                    var h = hits[first + j];
                    Assert.True(!h.Multitap && h.Taps == 1 && h.HoldSeconds == 0);
                    if (j > 0) Assert.True(h.Angle > 0 && h.Angle <= Math.Min(30, options.ChordAngle) + .1);
                    Assert.Equal((h.TileIndex, h.TileIndex), (four[reference + j].TileIndex, four[reference + j].LastTileIndex));
                }
            }
            else if (original.TileIndex != note.TileIndex || original.LastTileIndex != note.LastTileIndex)
            {
                // 只允许递增三轮把原先的首对拆开，第二个音也须按原砖时间单独出现。
                var start = original.TileIndex == note.TileIndex ? first : first - 1;
                Assert.True(options.UseRoll && size == 1 && original.IsChord);
                Assert.Equal((hits[start].TileIndex, hits[start + 1].TileIndex), (original.TileIndex, original.LastTileIndex));
                Assert.True(hits[start + 1].Angle > 0 && hits[start + 1].Angle <= 30.1);
                Assert.InRange(Math.Abs(hits[start + 2].Angle - 2 * hits[start + 1].Angle), 0, .1);
                var twice = 2 * (hits[start + 1].Time - hits[start].Time);
                Assert.InRange(Math.Abs(hits[start + 2].Time - hits[start + 1].Time - twice), 0, twice * .04 + 1e-6);
            }
            if (note.Lanes.Count == 2) Assert.Single(note.Lanes.Keys.Select(layout.HandOf).Distinct());
            while (reference < four.Count && four[reference].LastTileIndex <= note.LastTileIndex) reference++;
        }
        Assert.Equal(hits.Count, index);
        Assert.Equal(four.Count, reference);

        var tally = new Tally();
        tally.Count(many, four, options);
        return tally;
    }

    private static int Jacks(List<PlannedNote> notes, FingeringOptions o) =>
        Enumerable.Range(1, Math.Max(0, notes.Count - 1))
            .Count(i => notes[i].Time - notes[i - 1].Time < o.JackWindow - 1e-6 && notes[i].Lanes.Keys.Any(notes[i - 1].Lanes.ContainsKey));

    /// <summary>随机谱：各种间隔（含 R/4、R/2 两侧的快连打）、伪多押、长按、双押砖、读不到转角的砖。</summary>
    private static IEnumerable<List<TileHit>> RandomCharts(int count)
    {
        var gaps = new[] { 0.012, 0.018, 0.0216, 0.022, 0.025, 0.03, 0.0325, 0.033, 0.047, 0.06, 0.065, 0.066, 0.094, 0.12, 0.188, 0.3, 0.5 };
        for (var round = 0; round < count; round++)
        {
            var rng = new Random(2211 + round);
            var t = 0.0;
            var tiles = new List<TileHit>();
            var gap = gaps[rng.Next(gaps.Length)];
            for (var i = 0; i < 300; i++)
            {
                if (rng.Next(8) == 0)
                {
                    gap = gaps[rng.Next(gaps.Length)];
                }

                t += gap;
                var angle = rng.Next(4) == 0 ? double.NaN : 180.0;
                var hold = rng.Next(25) == 0 ? gap : 0;
                var taps = rng.Next(30) == 0 ? rng.Next(2, 9) : 1;
                tiles.Add(new TileHit(tiles.Count + 1, t, hold, angle, taps, taps > 1));
                if (rng.Next(12) == 0)
                {
                    tiles.Add(new TileHit(tiles.Count + 1, t + 0.01, 0, 15));
                }
            }

            yield return tiles;
        }
    }
}
