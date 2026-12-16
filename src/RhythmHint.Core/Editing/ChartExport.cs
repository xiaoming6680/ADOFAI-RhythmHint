using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;

namespace RhythmHint.Core;

public sealed class ChartOverlap : Exception
{
    public ChartOverlap(int tile, int lane) => (Tile, Lane) = (tile, lane);
    public int Tile { get; }
    public int Lane { get; }
}

/// <summary>导出编辑列的快照。原谱秒 + 音乐偏移 = 音频文件内的秒，不使用试听倍率和画面校准。</summary>
public sealed class ChartExport
{
    private const int Ticks = 2304;
    private readonly record struct Point(double At, double Length, long Tick = 0);
    private readonly record struct Key(int Lane, long Start, long? End);

    private readonly string _chart;
    private readonly string _audio;
    private readonly string _entry;

    public string FileName { get; }

    // 同一首歌的多份改稿在选曲列表里也要能分辨。只看实际轨道、时间和长按，撤销后得到相同的编号。
    private static string Revision(EditDocument doc)
    {
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data);
        writer.Write(doc.Keys);
        foreach (var n in doc.Notes)
        {
            writer.Write(Round(n.Start * 1000));
            writer.Write((byte)n.Lanes.Count);
            foreach (var p in n.Lanes)
            {
                writer.Write((byte)p.Lane);
                writer.Write(Round(p.Hold * 1000));
            }
        }
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(data.GetBuffer(), 0, (int)data.Length), 0, 4).Replace("-", "");
    }

    public static string SuggestedName(EditDocument doc, string title, string artist, bool malody) =>
        SuggestedName(doc, title, artist, malody, Revision(doc));

    private static string SuggestedName(EditDocument doc, string title, string artist, bool malody, string revision)
    {
        var name = new CustomFingering
        {
            Song = Field(title, doc.Song, Path.GetFileNameWithoutExtension(doc.FileName), "RhythmHint"),
            Artist = Field(artist, doc.Artist, "Unknown"),
        }.SuggestedFileName();
        return Path.GetFileNameWithoutExtension(name) + " [" + doc.Keys + "K] " + revision + (malody ? ".mcz" : ".osz");
    }

    public ChartExport(EditDocument doc, IReadOnlyList<BeatLine> beats, IReadOnlyList<(double Time, double Bpm)> tempo,
        double offsetMs, string audioExtension, bool malody, string title = "", string artist = "", string creator = "", double fallbackBpm = 120)
    {
        if (doc.Notes.Count == 0 || !(Math.Abs(offsetMs) < int.MaxValue) || !(fallbackBpm >= 20 && fallbackBpm <= 1000))
            throw new ArgumentException(nameof(offsetMs));
        if (audioExtension is not (".ogg" or ".mp3" or ".wav")) throw new ArgumentException(nameof(audioExtension));

        title = Field(title, doc.Song, Path.GetFileNameWithoutExtension(doc.FileName), "RhythmHint");
        artist = Field(artist, doc.Artist, "Unknown");
        creator = Field(creator, doc.Author, doc.Charter, "RhythmHint");
        var keys = doc.Keys;
        var revision = Revision(doc);
        var version = keys + "K RhythmHint " + revision;
        FileName = SuggestedName(doc, title, artist, malody, revision);
        _audio = "audio" + audioExtension;
        _entry = "RhythmHint-" + keys + "K" + (malody ? ".mc" : ".osu");
        var first = doc.Notes[0].Start * 1000 + offsetMs;
        var map = Map(beats, tempo, offsetMs, first, fallbackBpm);
        if (malody) Quantize(map);
        var presses = new List<Key>();
        var busy = Enumerable.Repeat(long.MinValue, keys).ToArray();
        long Locate(double at)
        {
            if (!(Math.Abs(at) <= int.MaxValue)) throw new ArgumentOutOfRangeException(nameof(at));
            if (!malody) return Round(at);
            int lo = 0, hi = map.Count;
            while (lo + 1 < hi)
            {
                var mid = (lo + hi) / 2;
                if (map[mid].At <= at) lo = mid;
                else hi = mid;
            }

            return TickAt(map[lo], at);
        }

        foreach (var n in doc.Notes)
        {
            var at = n.Start * 1000 + offsetMs;
            var start = Locate(at);
            foreach (var p in n.Lanes)
            {
                if (start < busy[p.Lane]) throw new ChartOverlap(n.Tile, p.Lane + 1);
                long? end = p.Hold > 0 ? Math.Max(start + 1, Locate(at + p.Hold * 1000)) : null;
                busy[p.Lane] = end ?? start + 1;
                presses.Add(new Key(p.Lane, start, end));
            }
        }

        if (malody)
        {
            var note = new List<object>();
            foreach (var p in presses)
            {
                if (p.End is long end) note.Add(new { beat = Beat(p.Start), column = p.Lane, endbeat = Beat(end) });
                else note.Add(new { beat = Beat(p.Start), column = p.Lane });
            }

            note.Add(new { beat = Beat(0), sound = _audio, vol = 100, offset = Round(-map[0].At), type = 1 });
            var meta = new Dictionary<string, object>
            {
                ["$ver"] = 0,
                ["creator"] = creator,
                ["version"] = version,
                ["background"] = "",
                ["preview"] = 0,
                ["id"] = 0,
                ["mode"] = 0,
                ["time"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                ["song"] = new { title, artist, id = 0 },
                ["mode_ext"] = new { column = keys, bar_begin = 0 },
            };
            var time = map.Select(p => new { beat = Beat(p.Tick), bpm = Math.Round(60000 / p.Length, 8) });
            _chart = JsonConvert.SerializeObject(new { meta, time, effect = Array.Empty<object>(), note });
        }
        else
        {
            var lines = new List<string>
            {
                "osu file format v14", "", "[General]", "AudioFilename: " + _audio, "AudioLeadIn: " + Math.Max(0, 1000 - Round(first)),
                "PreviewTime: -1", "Countdown: 0", "SampleSet: Normal", "Mode: 3", "", "[Metadata]",
                "Title:" + title, "TitleUnicode:" + title, "Artist:" + artist, "ArtistUnicode:" + artist, "Creator:" + creator,
                "Version:" + version, "Source:A Dance of Fire and Ice", "Tags:RhythmHint ADOFAI", "BeatmapID:0", "BeatmapSetID:-1",
                "", "[Difficulty]", "HPDrainRate:5", "CircleSize:" + keys, "OverallDifficulty:7", "ApproachRate:5",
                "SliderMultiplier:1.4", "SliderTickRate:1", "", "[Events]", "", "[TimingPoints]",
            };
            foreach (var p in map)
                lines.Add(FormattableString.Invariant($"{p.At:0.######},{p.Length:0.#########},4,1,0,100,1,0"));
            lines.Add("");
            lines.Add("[HitObjects]");
            foreach (var p in presses)
            {
                var x = (p.Lane * 2 + 1) * 256 / keys;
                lines.Add(x + ",192," + p.Start + (p.End.HasValue ? ",128,0," + p.End + ":" : ",1,0,") + "0:0:0:0:");
            }

            _chart = string.Join("\r\n", lines) + "\r\n";
        }
    }

    public static string Field(params string[] choices) => choices.Select(s =>
        Regex.Replace(CustomFingering.PlainText(s), @"[\p{Cc}\u2028\u2029]+", " ").Trim()).First(s => s.Length > 0);

    private static long Round(double value) => checked((long)Math.Floor(value + 0.5));
    private static long TickAt(Point p, double at) => p.Tick + Round((at - p.At) * Ticks / p.Length);

    private static long[] Beat(long tick)
    {
        long a = Ticks, b = tick % Ticks;
        while (b != 0) (a, b) = (b, a % b);
        return new[] { tick / Ticks, (tick % Ticks) / a, Ticks / a };
    }

    // 每段按上一个已经量化的点折算，防止多次变速累加误差。
    private static void Quantize(List<Point> map)
    {
        var count = 1;
        for (var i = 1; i < map.Count; i++)
        {
            var prev = map[count - 1];
            var tick = TickAt(prev, map[i].At);
            var at = prev.At + (tick - prev.Tick) * prev.Length / Ticks;
            if (tick == prev.Tick) count--;
            map[count++] = new Point(at, map[i].Length, tick);
        }

        map.RemoveRange(count, map.Count - count);
    }

    private static List<Point> Map(IReadOnlyList<BeatLine> beats, IReadOnlyList<(double Time, double Bpm)> tempo,
        double shift, double first, double bpm)
    {
        var map = new List<Point>();
        var downbeat = 0;
        for (var i = 0; i + 1 < beats.Count;)
        {
            var j = i + 1;
            var step = beats[j].Time - beats[i].Time;
            if (!(step > 0)) { map.Clear(); break; }
            while (j + 1 < beats.Count && Math.Abs(beats[j + 1].Time - beats[j].Time - step) < 0.0000021) j++;
            var span = (beats[j].Time - beats[i].Time) * 1000;
            var rounded = Math.Round(60000 * (j - i) / span);
            var length = rounded > 0 && Math.Abs(span - 60000 * (j - i) / rounded) <= 0.001001 ? 60000 / rounded : span / (j - i);
            map.Add(new Point(beats[i].Time * 1000 + shift, length));
            i = j;
        }

        if (map.Count == 0)
        {
            foreach (var p in tempo.OrderBy(t => t.Time))
            {
                if (!(p.Bpm >= 20 && p.Bpm <= 1000)) continue;
                var at = p.Time * 1000 + shift;
                if (map.Count > 0 && map[map.Count - 1].At == at) map.RemoveAt(map.Count - 1);
                map.Add(new Point(at, 60000 / p.Bpm));
            }
            if (map.Count == 0) map.Add(new Point(shift, 60000 / bpm));
        }
        else
        {
            for (var i = 0; i < beats.Count; i++)
                if (beats[i].IsMeasure) { downbeat = i; break; }
        }

        var p0 = map[0];
        var pad = Math.Max(0, Math.Ceiling((p0.At - Math.Min(0, first - 1000)) / p0.Length));
        map[0] = new Point(p0.At - (Math.Ceiling((pad + downbeat) / 4) * 4 - downbeat) * p0.Length, p0.Length);
        if (map.Any(p => !(Math.Abs(p.At) <= int.MaxValue && p.Length > 0 && p.Length < int.MaxValue)))
            throw new ArgumentOutOfRangeException(nameof(beats));
        return map;
    }

    public void Write(Stream output, Stream music)
    {
        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        using (var writer = new StreamWriter(zip.CreateEntry(_entry).Open(), new UTF8Encoding(false))) writer.Write(_chart);
        using var audio = zip.CreateEntry(_audio, CompressionLevel.NoCompression).Open();
        music.CopyTo(audio);
    }

    public string Save(string folder, Stream music, string? fileStem = null)
    {
        var stem = fileStem ?? Path.GetFileNameWithoutExtension(FileName);
        return EditorExport.WriteNew(folder, stem, Path.GetExtension(FileName), output => Write(output, music));
    }
}
