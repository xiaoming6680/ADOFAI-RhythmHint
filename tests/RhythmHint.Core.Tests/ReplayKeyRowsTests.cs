using System.Linq;
using RhythmHint.Core;
using Xunit;

namespace RhythmHint.Core.Tests;

/// <summary>回放的按键面板：本局按过的每个键一行（2026-12-14 用户），不和提示的键对照。</summary>
public class ReplayKeyRowsTests
{
    [Fact]
    public void VisibleRangeKeepsHoldsAndExactBoundariesAcrossSeeks()
    {
        var segments = Enumerable.Range(0, 5000)
            .Select(i => new ReplayKeySegment(i, i + 0.75, null, 0, i, true)).ToArray();
        var row = new ReplayKeyRow("D", segments.Length, null, segments);
        foreach (var start in new[] { -5, 2000.5, 2088.75, 0, 4999, 8000, 0.9 })
        {
            var (first, end) = row.Candidates(start, start + 3);
            Assert.Equal(segments.Where(x => x.Up >= start && x.Down <= start + 3), segments[first..end]);
        }

        segments[1] = segments[1] with { Up = 4000 };
        var mixed = new ReplayKeyRow("D", segments.Length, null, segments);
        Assert.Equal((0, segments.Length), mixed.Candidates(3999, 4000));
    }

    private static ReplayRecording Recording()
    {
        var r = new ReplayRecording { Result = "died", EndT = 4 };
        r.Keys.AddRange(new[]
        {
            new ReplayKey { T = 1.00, Down = true, Key = 10, Label = "K" },   // 0
            new ReplayKey { T = 1.06, Down = false, Key = 10, Label = "K" },
            new ReplayKey { T = 1.20, Down = true, Key = 20, Label = "D" },   // 2
            new ReplayKey { T = 1.30, Down = true, Key = 30, Label = "Space" }, // 3：没有判定
            new ReplayKey { T = 1.32, Down = false, Key = 20, Label = "D" },
            new ReplayKey { T = 1.35, Down = false, Key = 30, Label = "Space" },
            new ReplayKey { T = 1.50, Down = true, Key = 10, Label = "K" },   // 6：太快、没前进
            new ReplayKey { T = 1.55, Down = false, Key = 10, Label = "K" },
            new ReplayKey { T = 3.90, Down = true, Key = 20, Label = "D" },   // 8：到最后都没松开
        });
        r.Hits.AddRange(new[]
        {
            new ReplayHit { Floor = 5, T = 1.00, Ms = -12, Margin = "Perfect", Advanced = true, KeyIndex = 0 },
            new ReplayHit { Floor = 6, T = 1.20, Ms = 30, Margin = "LatePerfect", Advanced = true, KeyIndex = 2 },
            new ReplayHit { Floor = 7, T = 1.50, Ms = -80, Margin = "VeryEarly", Advanced = false, KeyIndex = 6 },
            new ReplayHit { Floor = 7, T = 3.90, Ms = 10, Margin = "Perfect", Advanced = true, KeyIndex = 8 },
        });
        return r;
    }

    [Fact]
    public void RowsFollowKeyboardOrderWithHoldsAndJudgments()
    {
        var rows = ReplayKeyRows.Build(Recording());
        Assert.Equal(new[] { "D", "K", "Space" }, rows.Select(r => r.Label));
        var d = rows[0];
        Assert.Equal(2, d.Presses);
        Assert.Equal(1.20, d.Segments[0].Down, 6);
        Assert.Equal(1.32, d.Segments[0].Up, 6);
        Assert.Equal(Judgment.LatePerfect, d.Segments[0].Judgment);
        Assert.Equal(4.0, d.Segments[1].Up, 6); // 没松开：画到这一局结束
        Assert.Equal(20, d.Mean!.Value, 6); // 让星球前进的两下：30、10

        var k = rows[1];
        Assert.False(k.Segments[1].Advanced); // 太快，没让星球前进
        Assert.Equal(Judgment.VeryEarly, k.Segments[1].Judgment);
        Assert.Equal(-12, k.Mean!.Value, 6);

        var space = rows[2];
        Assert.Null(space.Segments[0].Judgment); // 没有判定的一下
        Assert.Null(space.Mean);
    }

    [Fact]
    public void TooManyKeysKeepTheMostPressed()
    {
        var r = new ReplayRecording { EndT = 10 };
        string[] labels = { "Q", "W", "E", "R", "T" };
        for (var i = 0; i < labels.Length; i++)
        {
            for (var n = 0; n <= i; n++)
            {
                r.Keys.Add(new ReplayKey { T = n + (i * 0.01), Down = true, Key = i, Label = labels[i] });
                r.Keys.Add(new ReplayKey { T = n + (i * 0.01) + 0.02, Down = false, Key = i, Label = labels[i] });
            }
        }

        var rows = ReplayKeyRows.Build(r, maxRows: 3);
        Assert.Equal(new[] { "E", "R", "T" }, rows.Select(x => x.Label)); // 按得最多的三个，按键盘位置排
    }
}
