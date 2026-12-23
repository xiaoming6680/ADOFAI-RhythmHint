using System.IO.Compression;
using System.Text;
using Newtonsoft.Json.Linq;
using RhythmHint.Core;
using static RhythmHint.Core.Tests.EditFixture;

namespace RhythmHint.Core.Tests;

public class NativeEditingTests
{
    [Theory]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(8)]
    public void OsuImportsKeepDistinctFilesForSongsEditsAndOffsets(int keys)
    {
        var doc = EditDocument.FromFingering(CustomFingering.From(Hits, Notes(), false, keys));
        (string File, string Audio, string Version) Export(string title, double offset = 0)
        {
            var chart = new ChartExport(doc, [], [], offset, ".ogg", ExportFormat.Mania, title, "Artist", "Mapper");
            using var output = new MemoryStream();
            chart.Write(output, new MemoryStream([4, 5, 6]));
            output.Position = 0;
            using var zip = new ZipArchive(output, ZipArchiveMode.Read);
            var map = zip.Entries.Single(e => e.Name.EndsWith(".osu"));
            using var reader = new StreamReader(map.Open());
            var lines = reader.ReadToEnd().Split("\r\n");
            string Field(string key) => lines.Single(l => l.StartsWith(key + ":"))[(key.Length + 1)..].Trim();
            var audio = Field("AudioFilename");
            Assert.Equal(3, zip.GetEntry(audio)!.Length);
            Assert.Equal("0", Field("BeatmapID"));
            Assert.Equal("-1", Field("BeatmapSetID"));
            Assert.Matches(@"^RhythmHint-\dK-[A-Za-z0-9-]+\.osu$", map.FullName);
            return (map.FullName, audio, Field("Version"));
        }

        var original = Export("One");
        var other = Export("Two");
        var shifted = Export("One", 125);
        var history = new EditHistory(doc);
        Assert.True(history.Apply(EditOps.Mirror(doc, doc.Notes)));
        var changed = Export("One");
        history.Undo();
        Assert.Equal(original, Export("One"));
        var imports = new[] { original, other, shifted, changed };
        Assert.Equal(4, imports.Select(i => i.File).Distinct().Count());
        Assert.Equal(4, imports.Select(i => i.Audio).Distinct().Count());
        Assert.Equal(4, imports.Select(i => i.Version).Distinct().Count());
    }

    [Fact]
    public void TrialRestartOnlyRepairsTheChangedInitialRotation()
    {
        var original = Hits.Select(h => h with { Angle = 180d }).ToArray();
        var live = original.ToList();
        live[0] = live[0] with { Angle = 720.000009 };
        var changed = live.ToList();
        changed[1] = changed[1] with { Time = changed[1].Time + .001 };
        Assert.False(EditDocument.RestoreTrialStart(changed, original));
        Assert.Equal(live[0], changed[0]);
        changed = live.ToList();
        changed[0] = changed[0] with { Taps = 2 };
        Assert.False(EditDocument.RestoreTrialStart(changed, original));
        changed = live.ToList();
        changed[0] = changed[0] with { Angle = 721 };
        Assert.False(EditDocument.RestoreTrialStart(changed, original));
        Assert.True(EditDocument.RestoreTrialStart(live, original));
        Assert.Equal(original, live);
        Assert.Equal(CustomFingering.ChartPrint(original), CustomFingering.ChartPrint(live));
    }

    [Fact]
    public void ClipboardUsesOriginalTilesAcrossLayoutsAndIsASnapshot()
    {
        var four = Doc();
        var clipboard = new EditClipboard(four, new[] { four.Notes[4], four.Notes[0] });
        var source = new EditHistory(four);
        source.Apply(EditOps.Mirror(four, four.Notes));
        var wide = EditDocument.FromFingering(CustomFingering.From(Hits, Notes(), false, 8));
        Assert.Equal(PasteError.None, clipboard.Plan(wide, [], out var ids, out var change));
        Assert.Equal(new[] { 0, 4 }, ids);
        var history = new EditHistory(wide);
        Assert.True(history.Apply(change));
        Assert.Equal(new[] { 4 }, LanesOf(wide.Notes[0]));
        Assert.Equal(new[] { (2, .25), (5, 0d) }, HoldsOf(wide.Notes[4]));
        Assert.Equal(new[] { 1 }, LanesOf(wide.Notes[1]));
        Assert.Equal(ids, history.Undo());
        Assert.False(history.Dirty);
        var outer = new EditClipboard(wide, new[] { wide.Notes[0], wide.Notes[1] });
        Assert.Equal(PasteError.Lane, outer.Plan(four, [], out _, out change));
        Assert.Null(change);
    }

    [Fact]
    public void PasteIsAtomicAndKeepsDestinationHolds()
    {
        var doc = Doc();
        var clip = new EditClipboard(doc, doc.Notes.Take(2));
        Assert.Equal(PasteError.Group, clip.Plan(doc, [1], out _, out var change));
        Assert.Null(change);
        Assert.Equal(PasteError.Selection, clip.Plan(doc, [6], out _, out change));
        Assert.Null(change);
        var different = Hits.ToArray();
        different[0] = different[0] with { Time = .8 };
        Assert.Equal(PasteError.Chart, clip.Plan(Doc(fingering: Fingering(hits: different)), [], out _, out change));
        Assert.Null(change);
        Assert.Equal(PasteError.None, clip.Plan(doc, [1, 3], out var ids, out change));
        Assert.Equal(new[] { 1, 3 }, ids);
        var history = new EditHistory(doc);
        Assert.True(history.Apply(change));
        Assert.Equal(new[] { (1, .5) }, HoldsOf(doc.Notes[3]));
        Assert.Equal(ids, history.Undo());
        Assert.True(doc.Untouched);
    }

    [Fact]
    public void BatchChordIsOneUndoAndKeepsHeldKeys()
    {
        var doc = Doc();
        var chords = doc.Notes.Where(n => n.IsChord);
        var h = new EditHistory(doc);
        Assert.Null(EditOps.Set(doc, doc.Notes, [0, 1]));
        Assert.True(h.Apply(EditOps.Set(doc, chords, [2, 0])));
        Assert.Equal(new[] { (0, .25), (2, 0d) }, HoldsOf(doc.Notes[4]));
        Assert.All(chords, c => Assert.Equal(new[] { 0, 2 }, LanesOf(c)));
        Assert.Equal(new[] { 2, 4 }, h.Undo());
        Assert.True(doc.Untouched);
    }

    [Fact]
    public void DraftReferenceCanBeReplacedByAutomaticWithoutChangingEitherHistory()
    {
        var doc = Doc(new() { ["accentHigh"] = Notes() });
        var other = Doc();
        var history = new EditHistory(other);
        history.Apply(EditOps.Mirror(other, other.Notes));
        doc.UseReferenceDraft("accentHigh", other);
        Assert.True(doc.IsDraftReference("accentHigh"));
        Assert.NotEmpty(EditOps.Reference(doc, doc.Notes, "accentHigh")!);
        doc.ClearReferenceDrafts();
        Assert.Empty(EditOps.Reference(doc, doc.Notes, "accentHigh")!);
        Assert.True(history.CanUndo);
        Assert.True(doc.Untouched);
    }

    [Fact]
    public void MeasurementsRespectTempoChangesAndNonAdjacentSelection()
    {
        BeatLine[] grid = [new(0, true), new(.5, false), new(.75, false)];
        Assert.Equal(1.5, EditMeter.Beats(grid, [], .25, .75));
        Assert.Equal(1.5, EditMeter.Beats([], [(0, 120), (.5, 240)], .25, .75));
        Assert.Equal(.5, EditMeter.Beats([], [], 0, .1875, 160));
        Assert.Equal("1/8", EditTimeline.Fraction(.5, 1));
        var doc = Doc();
        Assert.True(EditMeter.Spacing(doc.Notes).Even);
        Assert.False(EditMeter.Spacing([doc.Notes[0], doc.Notes[2], doc.Notes[3]]).Even);
        Assert.Equal(6, EditMeter.Subdivisions(doc.Notes, 0, 0, 3, 600, 0));
        Assert.Equal(12, EditMeter.Subdivisions(doc.Notes, 0, 0, 3, 600, 48));
    }

    [Fact]
    public void PhiraHonoursCustomLinesCoverAndLevelAtClickTime()
    {
        var doc = Doc();
        var layout = PhiraLayout.Default(doc.Keys);
        var lane = doc.Notes[0].Lanes[0].Lane;
        layout.X[lane] = 345.67;
        layout.Lines[lane] = 23;
        layout.Y[23] = 110.5;
        layout.Speed[23] = 8.75;
        byte[] image = [255, 216, 255, 1, 2, 3, 4];
        var chart = new ChartExport(doc, [], [], 0, ".wav", ExportFormat.Phira, layout: layout, level: "IN 12", cover: image);
        layout.Y[23] = -450;
        image[0] = 0;
        using var bytes = new MemoryStream();
        chart.Write(bytes, new MemoryStream([1, 2]));
        using var zip = new ZipArchive(bytes);
        using var reader = new StreamReader(zip.Entries.Single(f => f.Name.EndsWith(".json")).Open());
        var data = JObject.Parse(reader.ReadToEnd());
        var meta = data["META"]!;
        Assert.Equal("IN 12", (string?)meta["level"]);
        Assert.EndsWith(".jpg", (string?)meta["background"]);
        using var jpg = zip.GetEntry((string)meta["background"]!)!.Open();
        Assert.Equal(255, jpg.ReadByte());
        var lines = data["judgeLineList"]!;
        var layer = lines[23]!["eventLayers"]![0]!;
        Assert.Equal(110.5, (double)layer["moveYEvents"]![0]!["start"]!);
        Assert.Equal(8.75, (double)layer["speedEvents"]![0]!["end"]!);
        Assert.Equal(0, (int)lines[7]!["eventLayers"]![0]!["alphaEvents"]![0]!["start"]!);
        Assert.Equal(345.67, (double)lines[23]!["notes"]![0]!["positionX"]!);
        Assert.Equal(doc.Notes.Sum(n => n.Lanes.Count), lines.Sum(l => (int)l["numOfNotes"]!));
    }

    [Fact]
    public void PhiraUsesWebPresetsAndRejectsInvalidActiveValues()
    {
        Assert.Equal(new[] { -248.68, -106.58, 106.58, 248.68 }, PhiraLayout.Positions(4, 1));
        Assert.Equal(new[] { -400d, -240, -80, 80, 240, 400 }, PhiraLayout.Positions(6, 1));
        Assert.Equal(590.63, PhiraLayout.Positions(8, 2).Last());
        Assert.Equal(new[] { 0, 0, 0, 1, 1, 1 }, PhiraLayout.Assignments(6, 1));
        Assert.Equal(Enumerable.Range(0, 8), PhiraLayout.Assignments(8, 2));
        var layout = PhiraLayout.Default(4);
        layout.Speed[23] = double.NaN;
        Assert.Equal(PhiraLayout.Error.None, layout.Check(4).Error);
        layout.Lines[2] = 23;
        Assert.Equal((PhiraLayout.Error.Speed, 23), layout.Check(4));
        layout.Y[23] = 451;
        Assert.Equal((PhiraLayout.Error.Height, 23), layout.Check(4));
        layout.Lines[2] = 24;
        Assert.Equal((PhiraLayout.Error.Line, 3), layout.Check(4));
        layout.X[2] = double.NaN;
        Assert.Equal((PhiraLayout.Error.Position, 3), layout.Check(4));
        Assert.Throws<ArgumentException>(() => new ChartExport(Doc(), [], [], 0, ".ogg", ExportFormat.Phira, layout: layout));
        Assert.Throws<ArgumentException>(() => new ChartExport(Doc(), [], [], 0, ".ogg", ExportFormat.Phira, cover: [0, 1]));
    }

    [Theory]
    [InlineData(4, -123.5, 319.74)]
    [InlineData(6, 325.3, 390.79)]
    [InlineData(8, -201.25, 532.89)]
    public void PhiraRoundTripKeepsCurrentColumnsTimingAndMusic(int keys, double shift, double edge)
    {
        var f = Fingering();
        f.Keys = keys;
        var doc = Doc(fingering: f);
        var history = new EditHistory(doc);
        history.Apply(EditOps.ToLane(doc, [doc.Notes[0]], keys - 1));
        BeatLine[] beats = [new(1.5, true), new(2, false), new(2.5, false), new(2.75, false), new(3, true)];
        var chart = new ChartExport(doc, beats, [], shift, ".ogg", ExportFormat.Phira, "Song\nPath: spoof", "Artist", "XIAOMING6680", duration: 15.25);
        var expected = doc.Notes.SelectMany(n => n.Lanes.Select(p => (n.Start, p.Hold))).ToArray();
        Assert.Equal(ChartExport.SuggestedName(doc, "Song\nPath: spoof", "Artist", ExportFormat.Phira), chart.FileName);
        Assert.EndsWith(".pez", chart.FileName);
        history.Undo();
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            byte[] music = [79, 103, 103, 83, 7, 8];
            var path = chart.Save(folder.FullName, new MemoryStream(music), "demo.PEZ.osz");
            Assert.Equal("demo.pez", Path.GetFileName(path));
            Assert.EndsWith("demo (2).pez", chart.Save(folder.FullName, new MemoryStream(music), "demo"));
            using var zip = ZipFile.OpenRead(path);
            Assert.Equal(4, zip.Entries.Count);
            byte[] Read(string name)
            {
                using var stream = zip.GetEntry(name)!.Open();
                using var bytes = new MemoryStream();
                stream.CopyTo(bytes);
                return bytes.ToArray();
            }

            var info = Encoding.UTF8.GetString(Read("info.txt")).Split("\r\n")
                .Where(l => l.Contains(": ")).Select(l => l.Split(": ", 2)).ToDictionary(v => v[0], v => v[1]);
            var chartJson = JObject.Parse(Encoding.UTF8.GetString(Read(info["Chart"])));
            var meta = chartJson["META"]!;
            Assert.Equal(160, (int)meta["RPEVersion"]!);
            Assert.Equal(info["Song"], (string?)meta["song"]);
            Assert.Equal(info["Picture"], (string?)meta["background"]);
            Assert.Equal("15.250", info["Length"]);
            Assert.Equal("XIAOMING6680", info["Charter"]);
            Assert.Equal(music, Read(info["Song"]));
            Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, Read(info["Picture"])[..8]);
            Assert.Equal(new[] { 120, 240 }, chartJson["BPMList"]!.Select(p => (int)p["bpm"]!));
            var lines = (JArray)chartJson["judgeLineList"]!;
            Assert.Equal(24, lines.Count);
            Assert.Equal(edge, (double)lines[0]["notes"]![0]!["positionX"]!);
            Assert.All(lines.Skip(1), l => Assert.Equal(0, (int)l["numOfNotes"]!));
            var notes = Reference.RpeChart.Load(path).Notes;
            Assert.Equal(expected.Length, notes.Count);
            var offset = (double)meta["offset"]! / 1000;
            Assert.Equal(Math.Floor(shift + .5) / 1000, offset);
            foreach (var (note, sample) in notes.OrderBy(n => n.Time).ThenBy(n => n.HoldSeconds)
                .Zip(expected.OrderBy(n => n.Start).ThenBy(n => n.Hold)))
            {
                Assert.InRange(Math.Abs(note.Time + offset - sample.Start - shift / 1000), 0, .0006);
                Assert.Equal(sample.Hold, note.HoldSeconds, 6);
            }
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BothFormatsPackUnsavedNotesMusicTempoAndLongNotes(bool malody)
    {
        var doc = Doc();
        var h = new EditHistory(doc);
        h.Apply(EditOps.ToLane(doc, [doc.Notes[0]], 0));
        BeatLine[] beats = [new(1, true), new(1.5, false), new(2, false), new(2.5, false), new(2.75, false), new(3, true)];
        var chart = new ChartExport(doc, beats, [], -123.5, ".ogg", malody, "Title\r\n[Events]", "Artist", "XIAOMING6680");
        Assert.Equal(ChartExport.SuggestedName(doc, "Title\r\n[Events]", "Artist", malody), chart.FileName);
        h.Undo();
        var bytes = Encoding.ASCII.GetBytes("OggS-test");
        using var output = new MemoryStream();
        chart.Write(output, new MemoryStream(bytes));
        output.Position = 0;
        using var zip = new ZipArchive(output, ZipArchiveMode.Read);
        Assert.Equal(2, zip.Entries.Count);
        var audioName = zip.Entries.Single(e => e.Name.EndsWith(".ogg")).Name;
        using var audio = new BinaryReader(zip.GetEntry(audioName)!.Open());
        Assert.Equal(bytes, audio.ReadBytes(100));
        var entry = malody ? "RhythmHint-4K.mc" : Path.ChangeExtension(audioName, ".osu");
        using var reader = new StreamReader(zip.GetEntry(entry)!.Open());
        var text = reader.ReadToEnd();
        if (malody)
        {
            var mc = JObject.Parse(text);
            Assert.Equal(4, (int)mc["meta"]!["mode_ext"]!["column"]!);
            Assert.Equal(new[] { 120, 240 }, mc["time"]!.Select(x => (int)x["bpm"]!));
            Assert.Equal(10, mc["note"]!.Count());
            Assert.Equal(0, (int)mc["note"]![0]!["column"]!);
            Assert.Equal(2, mc["note"]!.Count(n => n["endbeat"] != null));
            Assert.Equal("audio.ogg", (string?)mc["note"]!.Last!["sound"]);
            Assert.InRange(Math.Abs((int)mc["note"]![0]!["beat"]![0]! * 500 - (int)mc["note"]!.Last!["offset"]! - 876.5), 0, 0.5);
        }
        else
        {
            Assert.Contains("Title:Title [Events]\r\n", text);
            Assert.Contains("AudioFilename: " + audioName + "\r\n", text);
            Assert.Contains("CircleSize:4", text);
            Assert.Contains("64,192,877,1,0,", text);
            Assert.Contains("320,192,2377,128,0,2877:", text);
            Assert.Contains("2376.5,250,4,", text);
            Assert.Equal(9, text.Split("[HitObjects]\r\n")[1].Trim().Split("\r\n").Length);
        }
    }

    [Theory]
    [InlineData(4, false)]
    [InlineData(6, false)]
    [InlineData(8, false)]
    [InlineData(4, true)]
    [InlineData(6, true)]
    [InlineData(8, true)]
    public void ReexportedMapContainsTheCurrentColumnsAndADistinctDifficulty(int keys, bool malody)
    {
        var doc = EditDocument.FromFingering(CustomFingering.From(Hits, Notes(), false, keys));
        var history = new EditHistory(doc);
        (string Version, int[] Lanes) Export()
        {
            var chart = new ChartExport(doc, [], [], 0, ".ogg", malody);
            using var output = new MemoryStream();
            chart.Write(output, new MemoryStream([1]));
            output.Position = 0;
            using var zip = new ZipArchive(output, ZipArchiveMode.Read);
            using var reader = new StreamReader(zip.Entries.Single(e => e.Name.EndsWith(malody ? ".mc" : ".osu")).Open());
            var text = reader.ReadToEnd();
            int[] lanes;
            string version;
            if (malody)
            {
                var mc = JObject.Parse(text);
                lanes = mc["note"]!.Where(n => n["column"] != null).Select(n => (int)n["column"]!).ToArray();
                version = (string)mc["meta"]!["version"]!;
            }
            else
            {
                var lines = text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
                lanes = lines.Skip(Array.IndexOf(lines, "[HitObjects]") + 1)
                    .Select(line => int.Parse(line.Split(',')[0]) * keys / 512).ToArray();
                version = lines.Single(l => l.StartsWith("Version:"));
            }
            Assert.Equal(doc.Notes.SelectMany(n => n.Lanes.Select(p => p.Lane)), lanes);
            Assert.EndsWith(" " + version.Split(' ').Last() + (malody ? ".mcz" : ".osz"), chart.FileName);
            return (version, lanes);
        }

        var original = Export();
        Assert.True(history.Apply(EditOps.Mirror(doc, doc.Notes)));
        var edited = Export();
        Assert.NotEqual(original.Lanes, edited.Lanes);
        Assert.NotEqual(original.Version, edited.Version);
        history.Undo();
        Assert.Equal(original.Version, Export().Version);
    }

    [Theory]
    [InlineData("hello.OSZ.mcz", "hello")]
    [InlineData("part.3.mcZ ", "part.3")]
    [InlineData("a.b.osz.2", "a.b.osz.2")]
    public void ExportFormatOwnsTheSuffix(string input, string stem)
    {
        Assert.Equal(stem, EditorExport.EditableStem(input));
    }

    [Theory]
    [InlineData("")]
    [InlineData("..")]
    [InlineData("NUL")]
    [InlineData("bad:name")]
    [InlineData("../escape")]
    [InlineData("C:\\outside")]
    public void InvalidExportNameCannotEscapeTheSelectedDirectory(string stem)
    {
        var chart = new ChartExport(Doc(), [], [], 0, ".ogg", true);
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Assert.Throws<ArgumentException>(() => chart.Save(path, Stream.Null, stem));
        Assert.False(Directory.Exists(path));
    }

    [Fact]
    public void ExportUsesTheChosenNameAndNeverOverwrites()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var chart = new ChartExport(Doc(), [], [], 0, ".ogg", true);
        try
        {
            var first = chart.Save(dir, new MemoryStream([1, 2, 3]), "练习.二.osz");
            var original = File.ReadAllBytes(first);
            var next = chart.Save(dir, Stream.Null, "练习.二");
            Assert.Equal(Path.Combine(dir, "练习.二.mcz"), first);
            Assert.Equal(Path.Combine(dir, "练习.二 (2).mcz"), next);
            Assert.Equal(original, File.ReadAllBytes(first));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void OverlappingHoldsReportTileAndLaneBeforeWriting()
    {
        var notes = Notes();
        notes[0].Lanes[2] = 2;
        var doc = Doc(fingering: Fingering(notes: notes));
        var ex = Assert.Throws<ChartOverlap>(() => new ChartExport(doc, [], [], 0, ".mp3", false));
        Assert.Equal((3, 3), (ex.Tile, ex.Lane));
    }
}
