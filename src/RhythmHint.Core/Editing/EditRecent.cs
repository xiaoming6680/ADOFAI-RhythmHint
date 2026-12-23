using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RhythmHint.Core;

/// <summary>曲库「最近编辑」里的一关：关卡文件（官方关卡是编号）、曲名、曲师、上次打开编辑的时间。</summary>
public sealed record RecentLevel(string LevelPath, string Song, string Artist, DateTimeOffset Time);

/// <summary>
/// 游戏内手序编辑器最近编辑过的关卡（曲库第一栏）：一个 JSON 文件，最新的在前，最多 <see cref="MaxEntries"/> 条，
/// 同一关只留最新一条（路径不分大小写）。文件坏了当作空的，下次打开编辑时重写。
/// </summary>
public sealed class EditRecent
{
    public const int MaxEntries = 40;

    private const string Format = "rhythmhint-editor-recent";

    private readonly string _file;

    public EditRecent(string file) => _file = file;

    public IReadOnlyList<RecentLevel> Load()
    {
        try
        {
            return ReadExisting();
        }
        catch (IOException)
        {
            return Array.Empty<RecentLevel>(); // 正被别的程序写着：这次当作没有
        }
        catch (UnauthorizedAccessException)
        {
            return Array.Empty<RecentLevel>();
        }
    }

    // 显示列表时可以暂时留空，更新时只有文件确实不存在才能从空列表开始。
    private IReadOnlyList<RecentLevel> ReadExisting()
    {
        try
        {
            return Parse(File.ReadAllText(_file));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return Array.Empty<RecentLevel>();
        }
    }

    /// <summary>记下打开了这一关（放到最前面），写回文件；写不了时抛 IOException / UnauthorizedAccessException。</summary>
    public IReadOnlyList<RecentLevel> Touch(RecentLevel level)
    {
        var list = ReadExisting().Where(r => !string.Equals(r.LevelPath, level.LevelPath, StringComparison.OrdinalIgnoreCase)).ToList();
        list.Insert(0, level);
        if (list.Count > MaxEntries)
        {
            list.RemoveRange(MaxEntries, list.Count - MaxEntries);
        }

        if (Path.GetDirectoryName(_file) is { Length: > 0 } folder) Directory.CreateDirectory(folder);
        AtomicFile.WriteAllText(_file, ToJson(list));
        return list;
    }

    public static string ToJson(IEnumerable<RecentLevel> list)
    {
        var levels = new JArray();
        foreach (var r in list)
        {
            levels.Add(new JObject
            {
                ["path"] = r.LevelPath,
                ["song"] = r.Song,
                ["artist"] = r.Artist,
                ["time"] = r.Time.ToUnixTimeMilliseconds(),
            });
        }

        return new JObject { ["format"] = Format, ["levels"] = levels }.ToString(Formatting.Indented);
    }

    /// <summary>读文件内容；不认识的、缺路径的条目跳过，整份读不出来为空。</summary>
    public static IReadOnlyList<RecentLevel> Parse(string json)
    {
        var root = EditorJson.Read(json);
        if (root == null || EditorJson.Text(root["format"]) != Format || root["levels"] is not JArray levels)
        {
            return Array.Empty<RecentLevel>();
        }

        var result = new List<RecentLevel>();
        foreach (var item in levels.OfType<JObject>())
        {
            var path = EditorJson.Text(item["path"]) ?? string.Empty;
            if (path.Length == 0)
            {
                continue;
            }

            result.Add(new RecentLevel(path, EditorJson.Text(item["song"]) ?? string.Empty, EditorJson.Text(item["artist"]) ?? string.Empty,
                EditorJson.Time(item["time"])));
            if (result.Count == MaxEntries) break;
        }

        return result;
    }
}
