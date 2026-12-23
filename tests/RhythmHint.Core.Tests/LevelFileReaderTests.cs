using System.Text;
using RhythmHint.Core;

namespace RhythmHint.Core.Tests;

public sealed class LevelFileReaderTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory().FullName;
    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void RootMainAndNestedMainTakePrecedenceOverBackupsAndOtherFiles()
    {
        Assert.Null(LevelFileReader.Find(_folder, TestContext.Current.CancellationToken));
        var backup = Path.Combine(_folder, "backup.adofai");
        File.WriteAllText(backup, "");
        Assert.Equal(backup, LevelFileReader.Find(_folder, TestContext.Current.CancellationToken));
        var ordinary = Path.Combine(_folder, "other.adofai");
        File.WriteAllText(ordinary, "");
        Assert.Equal(ordinary, LevelFileReader.Find(_folder, TestContext.Current.CancellationToken));
        var child = Directory.CreateDirectory(Path.Combine(_folder, "child")).FullName;
        var nested = Path.Combine(child, "main.adofai");
        File.WriteAllText(nested, "");
        Assert.Equal(nested, LevelFileReader.Find(_folder, TestContext.Current.CancellationToken));
        var main = Path.Combine(_folder, "main.adofai");
        File.WriteAllText(main, "");
        Assert.Equal(main, LevelFileReader.Find(_folder, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void CancelledScanAndReadDoNotAccessDisk()
    {
        var token = new CancellationToken(true);
        Assert.Throws<OperationCanceledException>(() => LevelTiming.ReadCancellable("{}", token));
        Assert.Throws<OperationCanceledException>(() => TufChart.ReadCancellable("{}", token));
        Assert.Throws<OperationCanceledException>(() => LevelFileReader.Find(_folder, token));
        Assert.Throws<OperationCanceledException>(() => LevelFileReader.RatingText("missing.adofai", token));
        Assert.Throws<OperationCanceledException>(() => LevelFileReader.Header("missing.adofai", stop: token));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void LargeDecorationsMayPrecedeTimingOrSettings(bool path, bool headerFirst)
    {
        var file = Path.Combine(_folder, "main.adofai");
        var route = path ? "\"pathData\":\"RURRRR\"" : "\"angleData\":[0,90,0,0,0,0]";
        var header = route + ",\"settings\":{\"bpm\":120,\"version\":15,\"song\":\"歌 ] \\\" // }\",\"requiredMods\":[\"KeyLimiter\"]}";
        const string timing = "\"actions\":[{\"floor\":2,\"eventType\":\"SetSpeed\",\"beatsPerMinute\":180}]";
        var decor = "\"decorations\":[ /* ]} */ {\"text\":\"" + new string('x', 204800) +
            "\\\" \\\\ [ ] } //\", \"anim\":[0,1]}, // ] }\n {}]";
        var text = "{" + (headerFirst ? header + "," + decor + "," + timing : decor + "," + timing + "," + header) + "}";
        File.WriteAllText(file, text, path ? Encoding.Unicode : Encoding.UTF8);

        var preview = LevelFileReader.Header(file, 2, TestContext.Current.CancellationToken)!;
        var full = LevelHeader.Parse(text)!;
        Assert.Equal(full.Song, preview.Song);
        Assert.Equal(6, preview.Tiles);
        Assert.Equal(full.Angles.Take(2), preview.Angles);
        Assert.True(preview.RequiresKeyLimiter);

        var projected = LevelFileReader.RatingText(file, TestContext.Current.CancellationToken);
        Assert.True(projected.Length < 1024);
        var chart = TufChart.Read(text);
        Assert.NotNull(chart);
        Assert.Equal(chart.Key, TufChart.Read(projected)?.Key);
        Assert.Equal(LevelTiming.Read(text)!.Floors, LevelTiming.Read(projected)!.Floors);
    }

    [Fact]
    public void OldFingerprintIsPreservedAcrossSeveralBufferFlushes()
    {
        var floors = Enumerable.Range(0, 10001).Select(i =>
            new FloorInfo(i, i * 0.5, i % 3 == 0, i % 7 == 0, Speed: 1.5, Taps: 2)).ToArray();
        var chart = TufChart.Create(floors, 0, 120, 1, "Song", "Artist")!;
        using var bytes = new MemoryStream();
        using (var writer = new BinaryWriter(bytes, Encoding.UTF8, true))
        {
            writer.Write("");
            writer.Write("SONG");
            writer.Write("ARTIST");
            writer.Write(0);
            writer.Write(0);
            writer.Write(false);
            writer.Write(120f);
            writer.Write(1f);
            foreach (var floor in floors.Skip(1))
            {
                writer.Write(floor.SeqId == 1 ? 0L : 50000L);
                writer.Write(1.5f);
                writer.Write(floor.NoPress);
                writer.Write(floor.IsHold);
                writer.Write(2);
            }
        }
        Assert.Equal(Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(bytes.ToArray())), chart.Key);
    }
}
