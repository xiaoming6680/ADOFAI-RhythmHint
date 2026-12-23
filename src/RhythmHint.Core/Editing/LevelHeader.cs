using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RhythmHint.Core;

/// <summary>
/// 游戏内手序编辑器曲库里一关的基本信息：只读关卡文件的 settings（曲名、曲师、谱师、BPM、试听图、难度）和砖块方向（数砖、画封面上的轨道），
/// 不读事件、不算砖块时间。打开编辑时由游戏载入关卡，这里只是列表要显示的东西。
/// 关卡文件是游戏写的 JSON，常见尾随逗号、注释；读不出 settings 时 <see cref="Parse"/> 返回 null，曲库不列这一关。
/// </summary>
public sealed class LevelHeader
{
    /// <summary>封面上最多画多少块砖的轨道（更多的只数不画）。</summary>
    public const int MaxCoverTiles = 600;

    /// <summary>pathData 的绝对方向字母（度）；'!' 是中旋。和 Reference 的 AdofaiLevelReader 同一张表。</summary>
    private static readonly Dictionary<char, double> PathAngles = new()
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

    /// <summary>新版 pathData 的相对方向字母（相对上一块的转角，度）。</summary>
    private static readonly Dictionary<char, double> RelativeAngles = new()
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

    /// <summary>曲名（去掉富文本标签）。</summary>
    public string Song { get; private set; } = string.Empty;

    public string Artist { get; private set; } = string.Empty;

    /// <summary>只读谱面声明，不查询玩家安装了哪些 Mod。</summary>
    public bool RequiresKeyLimiter { get; private set; }

    /// <summary>谱师（关卡设置里的 author）。</summary>
    public string Charter { get; private set; } = string.Empty;

    /// <summary>歌曲文件名（相对关卡文件夹）。</summary>
    public string SongFile { get; private set; } = string.Empty;

    /// <summary>试听图（相对关卡文件夹）；没有为空。</summary>
    public string PreviewImage { get; private set; } = string.Empty;

    public double Bpm { get; private set; }

    /// <summary>关卡设置的试听起点和长度（秒，previewSongStart、previewSongDuration）；没写为 0。曲库试听用。</summary>
    public double PreviewStart { get; private set; }

    public bool HasPreviewStart { get; private set; }

    public double PreviewDuration { get; private set; }

    /// <summary>关卡设置的音高（百分比，没写为 100）：估算难度按它换算播放速度。</summary>
    public double Pitch { get; private set; } = 100;

    /// <summary>关卡设置里的难度（1–10）；没有为 0。</summary>
    public int Difficulty { get; private set; }

    /// <summary>砖块数（不算起点砖）。</summary>
    public int Tiles { get; private set; }

    /// <summary>前 <see cref="MaxCoverTiles"/> 块砖的方向（度，999 为中旋），画封面上的轨道用。</summary>
    public IReadOnlyList<double> Angles { get; private set; } = Array.Empty<double>();

    /// <summary>读一份关卡文件的内容；不是关卡（没有 settings 或读不出来）为 null。</summary>
    public static LevelHeader? Parse(string text) => Parse(text, MaxCoverTiles);

    internal static LevelHeader? Parse(string text, int previewTiles)
    {
        var spans = TopLevel(text);
        if (!spans.TryGetValue("settings", out var settingsSpan))
        {
            return null;
        }

        JObject settings;
        try
        {
            settings = JObject.Parse(text.Substring(settingsSpan.Start, settingsSpan.Length));
        }
        catch (JsonReaderException)
        {
            return null; // settings 本身坏了：不列这一关
        }

        var header = new LevelHeader
        {
            Song = CustomFingering.PlainText(Str(settings, "song")),
            Artist = CustomFingering.PlainText(Str(settings, "artist")),
            RequiresKeyLimiter = settings["requiredMods"] is JArray mods &&
                mods.Any(m => m.Type == JTokenType.String && string.Equals((string?)m, "KeyLimiter", StringComparison.OrdinalIgnoreCase)),
            Charter = CustomFingering.PlainText(Str(settings, "author")),
            SongFile = Str(settings, "songFilename"),
            PreviewImage = Str(settings, "previewImage"),
            Bpm = Num(settings, "bpm"),
            HasPreviewStart = settings["previewSongStart"]?.Type is JTokenType.Integer or JTokenType.Float,
            PreviewStart = Num(settings, "previewSongStart"),
            PreviewDuration = Num(settings, "previewSongDuration"),
            Pitch = Num(settings, "pitch") is var pitch && pitch > 0 ? pitch : 100,
            Difficulty = (int)Math.Round(Num(settings, "difficulty")),
        };

        var angles = new List<double>();
        if (spans.TryGetValue("angleData", out var angleSpan))
        {
            header.Tiles = ReadAngleArray(text, angleSpan, angles, previewTiles);
        }
        else if (spans.TryGetValue("pathData", out var pathSpan))
        {
            var modern = Num(settings, "version") >= 5 && !(settings["legacySpriteTiles"]?.Type == JTokenType.Boolean && (bool)settings["legacySpriteTiles"]!);
            header.Tiles = ReadPath(text, pathSpan, modern, angles, previewTiles);
        }

        header.Angles = angles;
        return header;
    }

    /// <summary>
    /// 一个关卡文件夹里用哪个文件（同游戏选关界面的做法，AdoPackageInstaller.FindLevelFile）：有 main.adofai 用它；
    /// 否则用第一个不是 backup.adofai、不以点开头的；都没有时用第一个。没有 .adofai 为 null。
    /// </summary>
    public static string? LevelFile(IReadOnlyList<string> files)
    {
        var levels = files.Where(f => string.Equals(Path.GetExtension(f), ".adofai", StringComparison.OrdinalIgnoreCase)).ToList();
        if (levels.Count == 0)
        {
            return null;
        }

        return levels.Find(f => string.Equals(Path.GetFileName(f), "main.adofai", StringComparison.OrdinalIgnoreCase))
            ?? levels.Find(f => !string.Equals(Path.GetFileNameWithoutExtension(f), "backup", StringComparison.OrdinalIgnoreCase)
                && !Path.GetFileName(f).StartsWith(".", StringComparison.Ordinal))
            ?? levels[0];
    }

    /// <summary>
    /// 封面上的轨道：从起点砖开始，每块砖沿上一块的方向走一格（中旋原地掉头），返回各砖的位置（单位一格，y 向上）。
    /// </summary>
    public static IReadOnlyList<(float X, float Y)> PathPoints(IReadOnlyList<double> angles)
    {
        var points = new List<(float X, float Y)>(angles.Count + 1) { (0, 0) };
        double x = 0, y = 0;
        foreach (var a in angles)
        {
            if (a >= 999)
            {
                continue; // 中旋：位置不动
            }

            var rad = a * Math.PI / 180;
            x += Math.Cos(rad);
            y += Math.Sin(rad);
            points.Add(((float)x, (float)y));
        }

        return points;
    }

    private static string Str(JObject o, string key) => o[key]?.Type is JTokenType.String ? (string)o[key]! : string.Empty;

    private static double Num(JObject o, string key) => o[key]?.Type switch
    {
        JTokenType.Integer or JTokenType.Float => (double)o[key]!,
        JTokenType.String when double.TryParse((string)o[key]!, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) => v,
        _ => 0,
    };

    /// <summary>angleData 数组：数出有几项，前 <see cref="MaxCoverTiles"/> 项读成数字（读不出的沿用上一项）。</summary>
    private static int ReadAngleArray(string text, (int Start, int Length) span, List<double> angles, int previewTiles)
    {
        var count = 0;
        var previous = 0.0;
        var end = span.Start + span.Length - 1; // 最后的 ]
        var i = span.Start + 1;
        while (i < end)
        {
            while (i < end && (char.IsWhiteSpace(text[i]) || text[i] == ','))
            {
                i++;
            }

            if (i >= end)
            {
                break;
            }

            var start = i;
            while (i < end && text[i] != ',' && !char.IsWhiteSpace(text[i]))
            {
                i++;
            }

            count++;
            if (angles.Count < previewTiles)
            {
                if (double.TryParse(text.Substring(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
                {
                    previous = v;
                }

                angles.Add(previous);
            }
        }

        return count;
    }

    /// <summary>pathData 字符串：每个字母一块砖。</summary>
    private static int ReadPath(string text, (int Start, int Length) span, bool modern, List<double> angles, int previewTiles)
    {
        string path;
        try
        {
            path = JToken.Parse(text.Substring(span.Start, span.Length)).ToString();
        }
        catch (JsonReaderException)
        {
            return 0;
        }

        var previous = 0.0;
        foreach (var c in path)
        {
            if (PathAngles.TryGetValue(c, out var absolute))
            {
                previous = absolute;
            }
            else if (modern && RelativeAngles.TryGetValue(c, out var delta))
            {
                previous = (previous >= 999 ? 0 : previous) + delta;
            }

            if (angles.Count < previewTiles)
            {
                angles.Add(previous);
            }
        }

        return path.Length;
    }

    /// <summary>
    /// 顶层对象里每个键的值在文本里的位置（不解析值本身：angleData、actions 可能有几十万项）。
    /// 认字符串和转义、// 和 /* */ 注释；文本不是对象时返回空。
    /// </summary>
    internal static Dictionary<string, (int Start, int Length)> TopLevel(string text)
    {
        var result = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
        var i = SkipSpace(text, 0);
        if (i >= text.Length || text[i] != '{')
        {
            return result;
        }

        i++;
        while (true)
        {
            i = SkipSpace(text, i);
            if (i >= text.Length || text[i] == '}')
            {
                return result;
            }

            if (text[i] == ',')
            {
                i++;
                continue;
            }

            if (text[i] != '"')
            {
                return result; // 不认识的写法：到此为止，前面读到的照用
            }

            var keyEnd = StringEnd(text, i);
            if (keyEnd < 0)
            {
                return result;
            }

            var key = text.Substring(i + 1, keyEnd - i - 1);
            i = SkipSpace(text, keyEnd + 1);
            if (i >= text.Length || text[i] != ':')
            {
                return result;
            }

            i = SkipSpace(text, i + 1);
            var valueEnd = ValueEnd(text, i);
            if (valueEnd < 0)
            {
                return result;
            }

            result[key] = (i, valueEnd - i);
            i = valueEnd;
        }
    }

    private static int SkipSpace(string text, int i)
    {
        while (i < text.Length)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c) || c == '﻿')
            {
                i++;
            }
            else if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                i = text.IndexOf('\n', i);
                if (i < 0)
                {
                    return text.Length;
                }
            }
            else if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                i = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (i < 0)
                {
                    return text.Length;
                }

                i += 2;
            }
            else
            {
                break;
            }
        }

        return i;
    }

    /// <summary>从开头的引号起，结尾引号的位置；没有结尾为 -1。</summary>
    private static int StringEnd(string text, int i)
    {
        for (var j = i + 1; j < text.Length; j++)
        {
            if (text[j] == '\\')
            {
                j++;
            }
            else if (text[j] == '"')
            {
                return j;
            }
        }

        return -1;
    }

    /// <summary>一个值结束后的位置（对象、数组按括号配对，字符串按引号，别的到逗号或右括号为止）；不完整为 -1。</summary>
    private static int ValueEnd(string text, int i)
    {
        if (i >= text.Length)
        {
            return -1;
        }

        if (text[i] == '"')
        {
            var end = StringEnd(text, i);
            return end < 0 ? -1 : end + 1;
        }

        if (text[i] is '{' or '[')
        {
            var depth = 0;
            for (var j = i; j < text.Length; j++)
            {
                var c = text[j];
                if (c == '"')
                {
                    j = StringEnd(text, j);
                    if (j < 0)
                    {
                        return -1;
                    }
                }
                else if (c == '/' && j + 1 < text.Length && text[j + 1] is '/' or '*')
                {
                    j = SkipSpace(text, j) - 1;
                }
                else if (c is '{' or '[')
                {
                    depth++;
                }
                else if (c is '}' or ']')
                {
                    depth--;
                    if (depth == 0)
                    {
                        return j + 1;
                    }
                }
            }

            return -1;
        }

        var k = i;
        while (k < text.Length && text[k] is not (',' or '}' or ']'))
        {
            k++;
        }

        return k;
    }
}
