using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RhythmHint.Core;

/// <summary>不开游戏从关卡文件算出的砖块。</summary>
/// <param name="Floors">每块砖（含第 0 块起点砖），可直接交给 <see cref="FloorHits.From"/>。</param>
/// <param name="Crotchet">起始 BPM 下一拍的秒数（60 / settings.bpm），即 FloorHits.From 的 crotchet。</param>
public sealed record LevelTimes(IReadOnlyList<FloorInfo> Floors, double Crotchet)
{
    /// <summary>settings.pitch / 100：实际播放比原曲快多少倍（砖块时间不含它）。</summary>
    public double PlaybackRate { get; init; } = 1;

    /// <summary>每块砖出去的方向（度，右为 0、逆时针为正；999 是中旋），第 k 项是第 k 块砖，共 Floors.Count − 1 项。</summary>
    public IReadOnlyList<double> Angles { get; init; } = Array.Empty<double>();

    /// <summary>自动段中同时为中旋的砖。TUF 的不同记录可能将它们归入自动砖或中旋。</summary>
    public int AutomaticMidspins { get; init; }

    /// <summary>用到了、但这里只是近似的事件（自由移动区），有的话这一关的时间可能和游戏里不同。</summary>
    public IReadOnlyCollection<string> Approximated { get; init; } = Array.Empty<string>();
}

/// <summary>
/// 只读 .adofai 关卡文件的文本，复现游戏载入关卡时算出的砖块数据（scrFloor 的 entryTime、angleLength、speed、
/// holdLength、auto、midSpin、tapsNeeded）。游戏内曲库估算没载入过的关卡的难度、离线的难度校准和排键对照都用这一份。
/// 不引用 Unity，可在任意线程调用。
///
/// 依据（反编译的 Assembly-CSharp）：
/// - 读文件：LevelData.Decode。有 pathData 时优先用它：老关卡（version &lt; 5 或 legacySpriteTiles，isOldLevel）走
///   scrLevelMaker.InstantiateStringFloors（见 LevelTiming.Legacy.cs），新关卡先由 FloorHelper.MigratePathData 换成 angleData；
///   没有 pathData 才读 angleData（RDEditorUtils.DecodeFloatArray：逐项 Convert.ToSingle，null 得 0）。没写 version 按 1。
///   9–16 版关卡的 Pause、FreeRoam 时长在读文件时迁移一次（LevelData.Decode 后半段，见 LevelTiming.Legacy.cs）。
/// - 砖块方向：scrLevelMaker.InstantiateFloatFloors（999 为中旋：出角等于入角，这块砖记 midSpin）。
///   出角公式里的 π / 180、取模用的 π、2π 都是单精度常数换成 double（3.1415927410125732、6.2831854820251465），
///   这里照抄，掉头砖（转角接近 0 或 2π）的判定才和游戏一致（见 ExitOf）。
/// - 事件分到砖上：scnGame.ApplyEventsToFloors 里的 ApplyCoreEventsToFloors（只看事件所在的砖，不看 RepeatEvents；"active": false 的不要）；
///   速度、暂停拍数在游戏里是 float，这里也按 float 算。自动砖取自同一方法后半段的逐砖循环（AutoPlayTiles 的 enabled 从这块砖起一直生效）。
/// - 时间和转角：scrLevelMaker.CalculateFloorEntryTimes、CalculateSingleFloorAngleLength、CalculateFloorAngleLengths；
///   角度工具在 scrMisc（GetAngleMoved、GetTimeBetweenAngles、GetInverseAnglePerBeatMultiplanet）。
///
/// 时间起点（CalculateFloorEntryTimes）：第 0 块的 entryTime 为 0；第 1 块 = 起始一拍 × (倒计时拍数 − 1) + 第 0 块转角的时间，
/// 也就是第 1 块起含倒计时（settings.countdownTicks，默认 4；scrConductor.countdownSpeedMultiplier 恒为 1）。
/// 不含 offset；不含 pitch（游戏另存 entryTimePitchAdj = entryTime / pitch，GameReader 读的是 entryTime），所以这里也不管 pitch。
/// 第 0 块上的 Pause、Hold 不计入时间（游戏的累加从第 1 块开始）。
///
/// 只是近似或没做的：
/// - FreeRoam：只照 ApplyCoreEventsToFloors 加上额外拍数（max(转角拍数, duration − 转角拍数)），自由移动区里的砖不是 listFloors，
///   这里和 GameReader 一样不算；转角拍数按载入时的初始状态（顺时针、两颗星球、无长按）算，游戏用的是上一次算出的 angleLength。
///   用到 FreeRoam 的关卡记进 <see cref="LevelTimes.Approximated"/>。
/// - SetSpeed 的 BPM 为 0 或读不出时忽略这一组（游戏会得出无穷大）。
/// - 最后一块砖的转角按事件处理后的状态算（游戏在事件处理之前算一次，第一次载入时都是 180°）；FloorHits 不用它。
/// - 游戏 isFake 砖只在编辑器里出现，这里没有。
/// </summary>
public static partial class LevelTiming
{
    /// <summary>游戏里的单精度 π、2π（MathF.PI 换成 double）；scrMisc 取模、换算时间都用它们。</summary>
    private const double FloatPi = 3.1415927410125732;

    private const double FloatTau = 6.2831854820251465;

    /// <summary>建砖时第 0 块的入角（InstantiateFloatFloors、InstantiateStringFloors）。</summary>
    private const double BuildEntry = 4.71238899230957;

    /// <summary>算时间时第 0 块的入角（scrLevelMaker.CalculateFloorAngleLengths 重设为从左边进来）。</summary>
    private const double StartEntry = 4.71238898038469;

    /// <summary>新关卡 pathData 绝对方向字母（度，逆时针、右为 0）；同 FloorHelper.TryGetPathInDegrees。</summary>
    private static readonly Dictionary<char, float> PathDegrees = new()
    {
        ['R'] = 0,
        ['p'] = 15,
        ['J'] = 30,
        ['E'] = 45,
        ['T'] = 60,
        ['o'] = 75,
        ['U'] = 90,
        ['q'] = 105,
        ['G'] = 120,
        ['Q'] = 135,
        ['H'] = 150,
        ['W'] = 165,
        ['L'] = 180,
        ['x'] = 195,
        ['N'] = 210,
        ['Z'] = 225,
        ['F'] = 240,
        ['V'] = 255,
        ['D'] = 270,
        ['Y'] = 285,
        ['B'] = 300,
        ['C'] = 315,
        ['M'] = 330,
        ['A'] = 345,
        ['!'] = 999,
    };

    /// <summary>新关卡 pathData 相对字母：在上一块的方向上加多少度（FloorHelper.MigratePathData）；别的字母加 0。</summary>
    private static readonly Dictionary<char, float> MigrateDeltas = new()
    {
        ['5'] = 72,
        ['6'] = -72,
        ['7'] = 52,
        ['8'] = -52,
        ['9'] = -30,
        ['h'] = 120,
        ['j'] = -120,
        ['t'] = 60,
        ['y'] = 300,
    };

    /// <summary>只是近似的事件（自由移动区），出现时记进 <see cref="LevelTimes.Approximated"/>。</summary>
    private static readonly HashSet<string> ApproximateEvents = new(StringComparer.Ordinal)
    {
        "FreeRoam", "FreeRoamTwirl", "FreeRoamRemove", "FreeRoamWarning",
    };

    private sealed class Tile
    {
        public double Entry;
        public double Exit;
        public bool MidSpin;
        public bool Ccw;
        public int Planets = 2;
        public int Hold = -1;
        public float ExtraBeats;
        public float Speed = 1;
        public bool Auto;
        public int Taps = 1;
    }

    /// <summary>读出的砖块方向：建好的砖、每块砖的方向（度）、迁移用的逐字符方向和事件砖号上限（LevelData.Decode 的 num）。</summary>
    private sealed record Path(List<Tile> Tiles, List<double> Angles, float[] MigrationAngles);

    /// <summary>读一份关卡文件；读不出来（不是合法关卡、没有砖、BPM 不是正数）时返回 null。</summary>
    public static LevelTimes? Read(string levelText) => ReadCancellable(levelText, default);

    public static LevelTimes? ReadCancellable(string levelText, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        if (string.IsNullOrEmpty(levelText))
        {
            return null;
        }

        var spans = LevelHeader.TopLevel(levelText);
        if (!spans.TryGetValue("settings", out var settingsSpan) || Parse(levelText, settingsSpan) is not JObject settings)
        {
            return null;
        }

        var bpm = (float)Num(settings, "bpm", 0);
        if (!(bpm > 0) || float.IsInfinity(bpm))
        {
            return null;
        }

        var version = settings["version"] == null ? 1 : (int)Num(settings, "version", 1);
        stop.ThrowIfCancellationRequested();
        var path = ReadPath(levelText, spans, version, settings, stop);
        if (path == null || path.Tiles.Count < 2)
        {
            return null;
        }

        stop.ThrowIfCancellationRequested();
        var events = ReadEvents(levelText, spans, path.MigrationAngles.Length, stop);
        if (events == null)
        {
            return null;
        }

        if (version >= 9 && version <= 16)
        {
            MigrateLegacyDurations(events, path.MigrationAngles, version);
        }

        var tiles = path.Tiles;
        // 倒序挂到对应砖上，保持同砖事件的文件顺序，不为每块砖另建 List。
        var perFloor = new TimingEvent?[tiles.Count];
        var approximated = new SortedSet<string>(StringComparer.Ordinal);
        for (var i = events.Count - 1; i >= 0; i--)
        {
            var e = events[i];
            if (!e.Active || e.Floor >= tiles.Count) continue;
            e.Next = perFloor[e.Floor];
            perFloor[e.Floor] = e;
            if (ApproximateEvents.Contains(e.Kind)) approximated.Add(e.Kind);
        }

        stop.ThrowIfCancellationRequested();
        var automaticMidspins = ApplyEvents(tiles, perFloor, bpm);
        stop.ThrowIfCancellationRequested();
        var countdown = (int)Num(settings, "countdownTicks", 4);
        var pitch = Num(settings, "pitch", 100);
        return new LevelTimes(Compute(tiles, bpm, countdown), 60.0 / bpm)
        {
            PlaybackRate = pitch > 0 && !double.IsInfinity(pitch) ? pitch / 100 : 1,
            AutomaticMidspins = automaticMidspins,
            Angles = path.Angles,
            Approximated = approximated,
        };
    }

    /// <summary>LevelData.Decode：有 pathData 先用它（老关卡逐字母建砖，新关卡先换成 angleData），否则读 angleData。</summary>
    private static Path? ReadPath(string text, Dictionary<string, (int Start, int Length)> spans, int version, JObject settings, CancellationToken stop)
    {
        if (spans.TryGetValue("pathData", out var pathSpan))
        {
            if (Parse(text, pathSpan) is not JValue { Type: JTokenType.String } pathToken)
            {
                return null;
            }

            var pathData = (string)pathToken!;
            if (version < 5 || Bool((settings["legacySpriteTiles"] as JValue)?.Value, false))
            {
                return BuildOld(pathData);
            }

            var migrated = new float[pathData.Length];
            var last = 0f;
            for (var i = 0; i < pathData.Length; i++)
            {
                var c = pathData[i];
                last = PathDegrees.TryGetValue(c, out var absolute) ? absolute
                    : last + (MigrateDeltas.TryGetValue(c, out var delta) ? delta : 0f);
                migrated[i] = last;
            }

            return Build(migrated);
        }

        if (!spans.TryGetValue("angleData", out var angleSpan)) return null;
        // 逐项读，不复制整段文本，也不为每块砖保留一个 JValue。
        var angles = new List<float>();
        try
        {
            using var input = new SectionReader(text, angleSpan.Start, angleSpan.Length, stop);
            if (!ReadAngles(input, angles)) return null;
        }
        catch (JsonReaderException)
        {
            angles.Clear();
            using var repaired = new StringReader(LevelJson.Repair(text.Substring(angleSpan.Start, angleSpan.Length)));
            try { if (!ReadAngles(repaired, angles)) return null; }
            catch (JsonReaderException) { return null; }
        }

        return Build(angles.ToArray());
    }

    private static bool ReadAngles(TextReader input, List<float> angles)
    {
        using var reader = new JsonTextReader(input);
        if (!reader.Read() || reader.TokenType != JsonToken.StartArray) return false;
        while (reader.Read())
        {
            float angle;
            switch (reader.TokenType)
            {
                case JsonToken.EndArray: return true;
                case JsonToken.Comment: continue;
                case JsonToken.Integer or JsonToken.Float:
                    angle = reader.Value switch
                    {
                        long n => n,
                        double d => (float)d,
                        _ => (float)new JValue(reader.Value),
                    };
                    break;
                case JsonToken.Null:
                    angle = 0f; // Convert.ToSingle(null) 得 0
                    break;
                case JsonToken.String when float.TryParse((string)reader.Value!, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed):
                    angle = parsed;
                    break;
                default:
                    return false;
            }

            if (float.IsNaN(angle) || float.IsInfinity(angle)) return false;
            angles.Add(angle);
        }

        return false;
    }

    /// <summary>scrLevelMaker.InstantiateFloatFloors：出角按单精度算，999 时出角等于入角；下一块入角 = 出角 + π（取模 2π）。</summary>
    private static Path Build(float[] degrees)
    {
        var tiles = new List<Tile>(degrees.Length + 1) { new() { Entry = BuildEntry } };
        var angles = new List<double>(degrees.Length);
        foreach (var a in degrees)
        {
            var current = tiles[tiles.Count - 1];
            current.MidSpin = a == 999f;
            current.Exit = current.MidSpin ? (float)current.Entry : ExitOf(a);
            tiles.Add(new Tile { Entry = (current.Exit + FloatPi) % FloatTau });
            angles.Add(a);
        }

        Close(tiles);
        return new Path(tiles, angles, degrees);
    }

    /// <summary>
    /// 方向（度）换成游戏的出角（弧度，上为 0、顺时针为正）：InstantiateFloatFloors 的 (0f − 方向 + 90f) × (MathF.PI / 180f)。
    /// 操作数是单精度（方向、π / 180f），乘法按双精度算：游戏跑在 Mono 上，中间结果不截成单精度。
    /// 依据是真实关卡：方向写成 −900、−1080 这类大角度的掉头砖（TUF 11741 第 106 块、工坊 2965703047 第 4362 块），
    /// 按单精度乘会差出约 2e-6 弧度、不再算掉头，转角变成 0；按双精度仍是掉头、转满一圈，和谱面的节奏对得上。
    /// </summary>
    private static double ExitOf(float degrees) => (90.0 - degrees) * PiOver180;

    /// <summary>MathF.PI / 180f（单精度常数）。</summary>
    private const double PiOver180 = (float)Math.PI / 180f;

    /// <summary>建完砖：最后一块砖的出角是入角 + π；第 0 块的入角按 CalculateFloorAngleLengths 重设。</summary>
    private static void Close(List<Tile> tiles)
    {
        var last = tiles[tiles.Count - 1];
        last.Exit = last.Entry + FloatPi;
        tiles[0].Entry = StartEntry;
    }

    /// <summary>
    /// LevelData.Decode：留下砖号在 0 到 limit（含）之间的事件，按文件里的顺序；"active": false 的也留着（9–16 版迁移时照样算），
    /// 分到砖上时再去掉。没有事件照常算；事件读不出来时返回 null（变速、长按都不知道，算出来的时间不可信）。
    /// </summary>
    private static List<TimingEvent>? ReadEvents(string text, Dictionary<string, (int Start, int Length)> spans, int limit, CancellationToken stop)
    {
        var result = new List<TimingEvent>();
        if (!spans.TryGetValue("actions", out var actionsSpan))
        {
            return result;
        }

        try
        {
            using var input = new SectionReader(text, actionsSpan.Start, actionsSpan.Length, stop);
            return ReadTimingEvents(input, limit, result);
        }
        catch (JsonReaderException)
        {
            // 旧关卡的漏逗号、重复逗号跟 LevelJson.TryParse 走相同的修复。先清掉异常之前读到的事件。
            result.Clear();
            using var repaired = new StringReader(LevelJson.Repair(text.Substring(actionsSpan.Start, actionsSpan.Length)));
            try { return ReadTimingEvents(repaired, limit, result); }
            catch (JsonReaderException) { return null; }
        }
    }

    // 直接读原字符串里的 angleData 或 actions 范围。正常关卡不用再复制一份几 MB 的字符串。
    private sealed class SectionReader : TextReader
    {
        private readonly string _text;
        private readonly int _end;
        private int _at;

        private readonly CancellationToken _stop;
        public SectionReader(string text, int start, int length, CancellationToken stop) =>
            (_text, _at, _end, _stop) = (text, start, start + length, stop);
        public override int Peek() => _at < _end ? _text[_at] : -1;
        public override int Read() => _at < _end ? _text[_at++] : -1;
        public override int Read(char[] buffer, int index, int count)
        {
            _stop.ThrowIfCancellationRequested();
            var n = Math.Min(count, _end - _at);
            _text.CopyTo(_at, buffer, index, n);
            _at += n;
            return n;
        }
    }

    // 只复用固定的常用属性名，不把谱面内容加入共享表。初始化后只读。
    private static readonly JsonNameTable ActionNames = CreateActionNames();

    private static JsonNameTable CreateActionNames()
    {
        var table = new DefaultJsonNameTable();
        foreach (var name in new[] { "floor", "eventType", "angleOffset", "eventTag", "duration", "ease", "positionOffset",
            "startTile", "endTile", "gapLength", "opacity", "tag", "scale", "depth", "rotationOffset", "active", "speedType",
            "beatsPerMinute", "bpmMultiplier", "enabled", "taps", "planets" }) table.Add(name);
        return table;
    }

    // 只保留影响时间的字段。Order 用于同角度变速的稳定排序，Next 串起同一块砖上的事件。
    private sealed class TimingEvent
    {
        public string Kind = string.Empty;
        public int Floor;
        public int Order;
        public bool Active;
        public double Duration;
        public double DurationOrZero => double.IsNaN(Duration) ? 0 : Duration;
        public float Offset;
        public bool Multiplier;
        public float Speed;
        public bool Enabled;
        public int Taps;
        public int? Planets;
        public TimingEvent? Next;
    }

    // 公开谱和曲库文件常有几万条镜头、装饰事件。逐条读顶层属性，只为影响时间的事件建对象。
    // eventType 可以在最后一个属性，重复属性取最后的值。保留原顺序和停用项，供旧谱时长迁移。
    private static List<TimingEvent>? ReadTimingEvents(TextReader input, int limit, List<TimingEvent> result)
    {
        using var reader = new JsonTextReader(input) { PropertyNameTable = ActionNames };
        if (!reader.Read() || reader.TokenType != JsonToken.StartArray) return null;
        var fields = new Dictionary<string, object?>(StringComparer.Ordinal);
        while (reader.Read())
        {
            if (reader.TokenType == JsonToken.EndArray && reader.Depth == 0) return result;
            if (reader.TokenType != JsonToken.StartObject)
            {
                reader.Skip();
                continue;
            }

            fields.Clear();
            while (reader.Read() && reader.TokenType != JsonToken.EndObject)
            {
                if (reader.TokenType != JsonToken.PropertyName) continue;
                var key = (string)reader.Value!;
                do { if (!reader.Read()) return null; } while (reader.TokenType == JsonToken.Comment);
                if (key is "eventType" or "floor" or "active" or "duration" or "angleOffset" or "speedType"
                    or "beatsPerMinute" or "bpmMultiplier" or "enabled" or "taps" or "planets")
                    fields[key] = reader.Value;
                reader.Skip();
            }

            if (!fields.TryGetValue("eventType", out var value) || value is not string kind ||
                (kind is not ("SetSpeed" or "Twirl" or "Pause" or "Hold" or "MultiPlanet" or "Multitap" or "AutoPlayTiles")
                 && !ApproximateEvents.Contains(kind))) continue;
            var floor = Number(Field("floor"), -1);
            if (!(floor >= 0 && floor <= limit && floor == Math.Floor(floor))) continue;
            var item = new TimingEvent
            {
                Kind = kind,
                Floor = (int)floor,
                Order = result.Count,
                Active = Bool(Field("active"), true),
            };
            switch (kind)
            {
                case "SetSpeed":
                    item.Offset = (float)Number(Field("angleOffset"), 0);
                    if (float.IsNaN(item.Offset) || float.IsInfinity(item.Offset)) continue;
                    item.Multiplier = Field("speedType") is 1L ||
                        string.Equals(Field("speedType") as string, "Multiplier", StringComparison.OrdinalIgnoreCase);
                    item.Speed = item.Multiplier ? (float)Number(Field("bpmMultiplier"), 1)
                        : (float)Number(Field("beatsPerMinute"), 0);
                    break;
                case "Hold" or "Pause" or "FreeRoam":
                    // 旧版迁移要区分缺失和数字 0。
                    item.Duration = Number(Field("duration"), double.NaN);
                    if (float.IsInfinity((float)item.Duration)) continue;
                    break;
                case "MultiPlanet":
                    item.Planets = Field("planets") switch
                    {
                        null => null,
                        "ThreePlanets" => 3,
                        "TwoPlanets" => 2,
                        var v => (int)Number(v, 2),
                    };
                    break;
                case "Multitap":
                    item.Taps = (int)Number(Field("taps"), 1);
                    break;
                case "AutoPlayTiles":
                    item.Enabled = Bool(Field("enabled"), false);
                    break;
            }
            result.Add(item);
        }
        return null;

        object? Field(string key) => fields.TryGetValue(key, out var field) ? field : null;
    }

    private static double Number(object? value, double fallback) => value switch
    {
        long n => n,
        double d => d,
        string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) => n,
        null or string or bool => fallback,
        _ => Num(new JValue(value), fallback), // 超过 Int64 范围的 JSON 整数等
    };

    /// <summary>
    /// scnGame.ApplyEventsToFloors 的 ApplyCoreEventsToFloors：逐砖处理这块砖上的事件，旋转方向、速度、星球数、自动砖往后一直生效；
    /// 长按、多押、暂停只管这一块。速度、倍率按 float 算（游戏的 scrFloor.speed、extraBeats 是 float）。
    /// </summary>
    private static int ApplyEvents(List<Tile> tiles, TimingEvent?[] events, float bpm)
    {
        var automaticMidspins = 0;
        var multiplier = 1f; // 相对起始 BPM 的倍率
        var ccw = false;
        var planets = 2;
        var auto = false;
        var speeds = new List<TimingEvent>();
        for (var i = 0; i < tiles.Count; i++)
        {
            var tile = tiles[i];
            var hasNext = i + 1 < tiles.Count;
            speeds.Clear();
            for (var e = events[i]; e != null; e = e.Next)
            {
                switch (e.Kind)
                {
                    case "Twirl":
                        ccw = !ccw; // 这块砖本身就反向
                        break;
                    case "SetSpeed":
                        speeds.Add(e);
                        break;
                    case "Pause":
                        if (hasNext && !tile.MidSpin)
                        {
                            tile.ExtraBeats += (float)e.DurationOrZero;
                        }

                        break;
                    case "FreeRoam":
                        var duration = (int)e.DurationOrZero;
                        if (hasNext && duration >= 2)
                        {
                            var beats = InitialAngle(tile) / FloatPi;
                            tile.ExtraBeats += (float)Math.Max(beats, duration - beats);
                        }

                        break;
                    case "Hold":
                        var hold = (int)e.DurationOrZero;
                        tile.Hold = hasNext && hold >= 0 ? hold : -1;
                        break;
                    case "MultiPlanet":
                        planets = Math.Min(Math.Max(e.Planets ?? 2, 2), 3);
                        if (i > 0 && tiles[i - 1].MidSpin)
                        {
                            tiles[i - 1].Planets = planets; // 中旋砖上切换星球数时，中旋那块也算新的星球数
                        }

                        break;
                    case "Multitap":
                        tile.Taps = e.Taps;
                        break;
                    case "AutoPlayTiles":
                        auto = e.Enabled;
                        break;
                }
            }

            tile.Speed = speeds.Count > 0 ? Speed(tile, speeds, bpm, ccw, ref multiplier) : multiplier;
            tile.Ccw = ccw;
            tile.Planets = planets;
            tile.Auto = auto;
            if (auto && tile.MidSpin) automaticMidspins++;
        }
        return automaticMidspins;
    }

    /// <summary>
    /// 一块砖上的 SetSpeed（ApplyCoreEventsToFloors，全部 float）：按 angleOffset 分组，每组最后一个是 Bpm 时直接取 beatsPerMinute，
    /// 否则从头依次套用（Multiplier 在当前 BPM 上乘 bpmMultiplier）。全都在砖的起点（angleOffset 0）时这块砖的速度就是新倍率；
    /// 有砖中途变速时，这块砖的速度取走完它的平均速度。之后的砖沿用最后的倍率。
    /// </summary>
    private static float Speed(Tile tile, List<TimingEvent> events, float bpm, bool ccw, ref float multiplier)
    {
        // 谱面大多已按偏移排好序。只在逆序时排序，同一偏移依文件顺序依次应用。
        for (var i = 1; i < events.Count; i++)
        {
            if (events[i - 1].Offset <= events[i].Offset) continue;
            events.Sort((a, b) => a.Offset == b.Offset ? a.Order.CompareTo(b.Order) : a.Offset.CompareTo(b.Offset));
            break;
        }

        var tileDegrees = Math.Abs(tile.Entry - tile.Exit) < 0.001 ? 360f : (float)GetAngleMoved(tile.Entry, tile.Exit, !ccw) * 57.29578f;
        var seconds = events[0].Offset / 180f * (60f / (bpm * multiplier));
        var midway = false;
        for (var i = 0; i < events.Count;)
        {
            var offset = events[i].Offset;
            var start = i;
            var newBpm = 0f;
            do
            {
                var e = events[i];
                // Unity Mono 在存入 float 局部变量时舍入。第一项沿用游戏的一次连乘，
                // 否则先存 bpm * multiplier 会改变后续砖的速度及旧版评级指纹。
                newBpm = e.Multiplier ? (i == start ? bpm * multiplier : newBpm) * e.Speed : e.Speed;
                i++;
            }
            while (i < events.Count && events[i].Offset == offset);

            var next = i < events.Count ? events[i].Offset : 0f; // 游戏用 List.Find，找不到得 0
            if (next == 0f) next = tileDegrees;

            // 极端倍率在换算成相对速度时也可能下溢成 0 或上溢成无穷大。
            var ratio = newBpm / bpm;
            if (!(ratio > 0) || float.IsInfinity(ratio) || float.IsInfinity(newBpm))
            {
                continue; // 游戏里会除以 0；这里当作没有这一组
            }

            seconds += (next - offset) / 180f * (60f / newBpm);
            midway |= offset > 0 && offset <= tileDegrees;
            multiplier = ratio;
        }

        if (!midway) return multiplier;
        var average = 60f / seconds * (tileDegrees / 180f) / bpm;
        return average > 0 && !float.IsInfinity(average) ? average : multiplier;
    }

    /// <summary>
    /// scrLevelMaker.CalculateFloorEntryTimes 和 CalculateSingleFloorAngleLength、CalculateFloorAngleLengths。
    /// </summary>
    private static List<FloorInfo> Compute(List<Tile> tiles, float bpm, int countdownTicks)
    {
        var crotchet = 60.0 / bpm;
        var floors = new List<FloorInfo>(tiles.Count);
        var first = tiles[0];

        // 第 0 块：倒计时减一拍 + 第 0 块的转角（不按星球数、中旋修正，也没有转满一圈的特例）
        var ticks = countdownTicks - 1f;
        var firstMoved = GetAngleMoved(first.Entry, first.Exit, !first.Ccw);
        var time = (crotchet * ticks) + (firstMoved / FloatPi * (crotchet / first.Speed));
        floors.Add(Info(0, 0, first, (ticks * Math.PI) + firstMoved));

        for (var i = 1; i < tiles.Count; i++)
        {
            var tile = tiles[i];
            var previousMidSpin = tiles[i - 1].MidSpin;

            // 转角（CalculateSingleFloorAngleLength）：上一块中旋时退一圈用的是 Math.PI * 2
            var moved = Moved(tile, previousMidSpin, Math.PI * 2.0);
            var angle = moved;
            if (moved <= 1E-06 || moved >= 6.283184307179586)
            {
                angle = tile.MidSpin ? 0 : FloatTau; // 发夹弯：转满一圈
            }

            if (tile.Hold > 0)
            {
                angle += (tile.Hold * 2f) * (float)Math.PI; // 长按 n：多转 n 圈
            }

            floors.Add(Info(i, time, tile, angle));
            if (i + 1 >= tiles.Count)
            {
                break;
            }

            // 时间（CalculateFloorEntryTimes）：退一圈用单精度 2π，掉头的阈值也和转角不同，照抄
            var beat = crotchet / tile.Speed; // 这块砖上一拍几秒（GetTimeBetweenAngles(0, π)）
            var timeMoved = Moved(tile, previousMidSpin, FloatTau);
            var span = timeMoved <= 1E-06 || timeMoved >= 6.283184482025146 ? (tile.MidSpin ? 0 : 2 * beat) : timeMoved / FloatPi * beat;
            time += span;
            if (tile.Hold > 0)
            {
                time += tile.Hold * 2.0 * beat;
            }

            time += tile.ExtraBeats * beat;
        }

        return floors;
    }

    private static FloorInfo Info(int seq, double time, Tile tile, double radians) =>
        new(seq, time, tile.Hold > -1, tile.Auto || tile.MidSpin, radians * 180 / Math.PI, tile.Speed, tile.Taps);

    /// <summary>
    /// 星球在这块砖上转过的角度（弧度，未处理转满一圈）：三颗星球时少转 60°（GetInverseAnglePerBeatMultiplanet）；
    /// 中旋砖不修正；上一块是中旋且三颗星球时再退一圈（fullTurn，算转角和算时间时游戏用的常数不同）加 60°。
    /// </summary>
    private static double Moved(Tile tile, bool previousMidSpin, double fullTurn)
    {
        double sign = tile.Ccw ? -1 : 1;
        var shift = InverseAnglePerBeat(tile.Planets) * sign;
        if (tile.MidSpin)
        {
            shift = 0;
        }

        if (previousMidSpin && tile.Planets > 2)
        {
            shift -= (fullTurn + InverseAnglePerBeat(tile.Planets)) * sign;
        }

        return GetAngleMoved(tile.Entry + shift, tile.Exit + (tile.MidSpin ? shift : 0), !tile.Ccw);
    }

    /// <summary>FreeRoam 用的转角：载入时砖块的初始状态（顺时针、两颗星球、无长按）下的 angleLength。</summary>
    private static double InitialAngle(Tile tile)
    {
        var moved = GetAngleMoved(tile.Entry, tile.Exit, true);
        return moved <= 1E-06 || moved >= 6.283184307179586 ? (tile.MidSpin ? 0 : FloatTau) : moved;
    }

    private static double InverseAnglePerBeat(int planets) => 3.1415926 * (planets - 2.0) / planets;

    /// <summary>scrMisc.GetAngleMoved：按单精度 2π 取模。</summary>
    private static double GetAngleMoved(double entry, double exit, bool clockwise) => Mod((exit - entry) * (clockwise ? 1 : -1), FloatTau);

    private static double Mod(double x, double m) => ((x % m) + m) % m;

    /// <summary>容错地解析一段 JSON（游戏写的文件常有尾随逗号、注释，老谱还有漏写的逗号，见 <see cref="LevelJson"/>）；解析失败为 null。</summary>
    private static JToken? Parse(string text, (int Start, int Length) span) => LevelJson.TryParse(text.Substring(span.Start, span.Length));

    private static double Num(JObject o, string key, double fallback) => Num(o[key], fallback);

    private static double Num(JToken? token, double fallback) => token?.Type switch
    {
        JTokenType.Integer or JTokenType.Float => (double)token,
        JTokenType.String when double.TryParse((string)token!, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) => v,
        _ => fallback,
    };

    /// <summary>布尔值：true / false，或老关卡的 "Enabled" / "Disabled"、"true" / "false"。</summary>
    private static bool Bool(object? token, bool fallback) => token switch
    {
        bool b => b,
        string text => text switch
        {
            var s when s.Equals("Enabled", StringComparison.OrdinalIgnoreCase) || s.Equals("true", StringComparison.OrdinalIgnoreCase) => true,
            var s when s.Equals("Disabled", StringComparison.OrdinalIgnoreCase) || s.Equals("false", StringComparison.OrdinalIgnoreCase) => false,
            _ => fallback,
        },
        _ => fallback,
    };
}
