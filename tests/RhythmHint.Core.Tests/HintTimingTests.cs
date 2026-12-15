using RhythmHint.Core;

namespace RhythmHint.Core.Tests;

/// <summary>不论键数、自动排法或专属手序，多押都在首砖同时提示。</summary>
public class HintTimingTests
{
    private static readonly FingeringOptions Fingering = new();

    [Fact]
    public void PseudoDoubleHintUsesTheFirstTile()
    {
        var tiles = new[] { new TileHit(1, 1.0), new TileHit(2, 1.025), new TileHit(3, 1.2125), new TileHit(4, 1.4) };
        var notes = NotePlanner.Plan(tiles, Fingering);

        var times = HintTiming.Times(notes, tiles);

        Assert.Equal(3, times.Length);
        Assert.Equal(1.0, times[0], 6);
        Assert.Equal(2, notes[0].LastTileIndex);
        Assert.Equal(1.2125, times[1], 6);
        Assert.Equal(1.4, times[2], 6);
        Assert.Equal(1.0, notes[0].Time, 6); // 排键用的时间不变
    }

    [Fact]
    public void SavedTripleHintUsesTheFirstTile()
    {
        var tiles = new[] { new TileHit(1, 2.0, Angle: 10), new TileHit(2, 2.025, Angle: 10), new TileHit(3, 2.05, Angle: 10), new TileHit(4, 2.5, Angle: 180) };
        var notes = new List<PlannedNote>
        {
            new(1, 2) { LastTileIndex = 3, Lanes = { [1] = 0, [2] = 0, [3] = 0 } },
            new(4, 2.5) { Lanes = { [2] = 0 } },
        };

        var times = HintTiming.Times(notes, tiles);

        Assert.Equal(3, notes[0].Lanes.Count);
        Assert.Equal(2, times[0], 6);
        Assert.Equal(3, notes[0].LastTileIndex);
    }

    [Fact]
    public void MultitapTileKeepsItsOwnTime()
    {
        var tiles = new[] { new TileHit(1, 1.0, Taps: 2, Multitap: true), new TileHit(2, 1.5) };
        var notes = NotePlanner.Plan(tiles, Fingering);

        var times = HintTiming.Times(notes, tiles);

        Assert.True(notes[0].IsChord);
        Assert.Equal(1.0, times[0], 6);
    }

    [Fact]
    public void MissingLastTileFallsBackToNoteTime()
    {
        var note = new PlannedNote(5, 3.0) { LastTileIndex = 6 };

        var times = HintTiming.Times(new[] { note }, new[] { new TileHit(5, 3.0) });

        Assert.Equal(3.0, times[0], 6);
    }
}
