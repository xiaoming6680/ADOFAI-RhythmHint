using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace RhythmHint.Core;

/// <summary>
/// 只在本地比较两个谱面。TUF 砖数不含起点和非自动中旋，自动砖仍计入。保留完整节奏，
/// 不依赖文件路径、歌曲偏移、练习速度、倒计时或玩家的多击偏好。交给后台之前复制游戏的可变列表。
/// </summary>
public sealed class TufChart
{
    public const int MaxTiles = 200000;
    private readonly FloorInfo[] _floors;
    private readonly string _song;
    private readonly string _artist;
    private readonly double _pitch;
    private readonly Lazy<string> _key;

    private TufChart(IReadOnlyList<FloorInfo> floors, int midspins, double bpm, double pitch,
        string song, string artist, string builtIn, int automaticMidspins, bool requiresKeyLimiter)
    {
        _floors = floors.ToArray();
        Midspins = midspins;
        AutomaticMidspins = automaticMidspins;
        RequiresKeyLimiter = requiresKeyLimiter;
        Bpm = bpm;
        _pitch = pitch;
        _song = song;
        _artist = artist;
        BuiltIn = builtIn;
        _key = new Lazy<string>(Fingerprint);
    }

    public int Tiles => _floors.Length - 1 - Midspins;
    public int Midspins { get; }
    public int AutomaticMidspins { get; }
    public bool RequiresKeyLimiter { get; }
    public double Bpm { get; }
    public string BuiltIn { get; }
    public string Key => _key.Value;
    public string? ReadyKey => _key.IsValueCreated ? _key.Value : null;

    public static TufChart? Create(IReadOnlyList<FloorInfo> floors, int midspins, double bpm, double pitch,
        string song, string artist, string builtIn = "", int automaticMidspins = 0, bool requiresKeyLimiter = false)
    {
        if (floors.Count < 3 || floors.Count > MaxTiles + 1 || midspins < 0 || automaticMidspins < 0 ||
            (long)midspins + automaticMidspins > floors.Count - 3 ||
            !(bpm > 0 && bpm <= 1000000 && pitch > 0 && pitch <= 100)) return null;
        return new TufChart(floors, midspins, bpm, pitch, song, artist, builtIn, automaticMidspins, requiresKeyLimiter);
    }

    public static TufChart? FromFile(LevelTimes times, LevelHeader header) =>
        Create(times.Floors, times.Angles.Count(a => a == 999) - times.AutomaticMidspins,
            60 / times.Crotchet, times.PlaybackRate, header.Song, header.Artist,
            automaticMidspins: times.AutomaticMidspins, requiresKeyLimiter: header.RequiresKeyLimiter);

    public static TufChart? Read(string text) => ReadCancellable(text, default);

    public static TufChart? ReadCancellable(string text, System.Threading.CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        var header = LevelHeader.Parse(text, 0);
        if (header == null || header.Tiles > MaxTiles) return null;
        var times = LevelTiming.ReadCancellable(text, stop);
        return times != null ? FromFile(times, header) : null;
    }

    private static string Clean(string value) => CustomFingering.PlainText(value).Trim().ToUpperInvariant();

    private string Fingerprint()
    {
        // 只缓存摘要，不落盘谱面、标题、路径。使用相邻间隔，避开相同时间轴不同的倒计时起点。
        // 保持旧缓存的二进制布局，边写边算摘要，无需为长谱另建与砖数成比例的字节数组。
        using var hash = SHA256.Create();
        using var digest = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write);
        using (var w = new BinaryWriter(new BufferedStream(digest, Math.Min(16384, _floors.Length * 18 + 256)), Encoding.UTF8))
        {
            w.Write(BuiltIn);
            w.Write(Clean(_song));
            w.Write(Clean(_artist));
            w.Write(Midspins);
            w.Write(AutomaticMidspins);
            w.Write(RequiresKeyLimiter);
            w.Write((float)Bpm);
            w.Write((float)_pitch);
            for (var i = 1; i < _floors.Length; i++)
            {
                var f = _floors[i];
                if (f.SeqId != i || double.IsNaN(f.Time) || double.IsInfinity(f.Time) || !(f.Speed > 0 && f.Speed < double.PositiveInfinity))
                    throw new InvalidDataException("Invalid chart timing.");
                w.Write(i == 1 ? 0L : (long)Math.Round((f.Time - _floors[i - 1].Time) * 100000));
                w.Write((float)f.Speed);
                w.Write(f.NoPress);
                w.Write(f.IsHold);
                w.Write(Math.Max(1, f.Taps));
            }
        }
        return Convert.ToBase64String(hash.Hash!);
    }

    internal bool Match(TufChart other, string listedSong, string listedArtist)
    {
        if (Tiles != other.Tiles || Midspins != other.Midspins || AutomaticMidspins != other.AutomaticMidspins ||
            RequiresKeyLimiter != other.RequiresKeyLimiter ||
            !SameBpm(other.Bpm) || Math.Abs(_pitch - other._pitch) > 0.00001) return false;
        // 内置关卡已核对商店来源与编号。自制谱必须再比较歌曲信息。
        if (BuiltIn.Length == 0 && !SameMusic(other, listedSong, listedArtist)) return false;
        for (var i = 1; i < _floors.Length; i++)
        {
            var a = _floors[i];
            var b = other._floors[i];
            if (a.SeqId != b.SeqId || a.NoPress != b.NoPress || a.IsHold != b.IsHold ||
                Math.Max(1, a.Taps) != Math.Max(1, b.Taps)) return false;
            // 同一内置关的公开版本可能用转角抵消倍率变化。商店和关卡编号已核对，仍逐砖核对实际时间。
            if (BuiltIn.Length == 0 && !(Math.Abs(a.Speed - b.Speed) < 0.0001 * Math.Max(1, a.Speed))) return false;
            if (i == 1) continue;
            // 允许 Unity 单精度换算误差。逐砖间隔和累计进度都要对得上。
            if (!(Math.Abs((a.Time - _floors[i - 1].Time) - (b.Time - other._floors[i - 1].Time)) <= 0.00025) ||
                !(Math.Abs((a.Time - _floors[1].Time) - (b.Time - other._floors[1].Time)) <= 0.01)) return false;
        }
        return true;
    }

    private bool SameMusic(TufChart other, string listedSong, string listedArtist)
    {
        var song = Clean(_song);
        var artist = Clean(_artist);
        var publicSong = Clean(other._song);
        var publicArtist = Clean(other._artist);
        // 部分公开谱移除了歌曲信息（例如 #11003），仅用该记录的目录字段补空，不能覆盖已有信息。
        if (song.Length != 0 || artist.Length != 0)
            return (song.Length != 0 && song == (publicSong.Length != 0 ? publicSong : Clean(listedSong))) ||
                (artist.Length != 0 && artist == (publicArtist.Length != 0 ? publicArtist : Clean(listedArtist)));

        // 两边都是匿名的公开谱时，短片段、等间隔练习不足以识别歌曲。仍须通过完整逐砖核对。
        if (publicSong.Length != 0 || publicArtist.Length != 0 || Tiles < 16) return false;
        double? interval = null;
        for (var i = 2; i < _floors.Length; i++)
        {
            var gap = _floors[i].Time - _floors[i - 1].Time;
            if (gap < 0.001) continue;
            interval ??= gap;
            if (Math.Abs(gap - interval.Value) > 0.001) return true;
        }
        return false;
    }

    internal bool SameBpm(double bpm) => Math.Abs(Bpm - bpm) <= Math.Max(0.001, Bpm * 0.00001);
}
