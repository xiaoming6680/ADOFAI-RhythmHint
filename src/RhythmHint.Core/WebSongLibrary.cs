using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RhythmHint.Core;

/// <summary>
/// 网页曲库的本机索引。file:// 页面不能遍历游戏文件夹，只在打开网页时写出元数据，
/// 选中某份手序才加载对应的 JSON 字符串。实际文件路径只作展示，永远不拿它当脚本地址。
/// </summary>
public static class WebSongLibrary
{
    public const string Folder = "catalog";
    public const string Format = "rhythmhint-web-library";
    public const string Prefix = "window.RHYTHMHINT_LIBRARY = ";

    /// <summary>游戏内编辑器离开关卡、保存时记一份副本，不把未提交的修改放入 Fingerings。</summary>
    public static void RememberNative(string editor, string draftId, EditorSession session, DateTimeOffset now)
    {
        var folder = Path.Combine(editor, Folder);
        var native = Path.Combine(folder, "native");
        Directory.CreateDirectory(native);
        var id = Hash("native|" + session.LevelPath + "|" + draftId);
        var entry = Describe(id, session.Fingering, session.FileName, now);
        entry["levelPath"] = session.LevelPath;
        entry["native"] = true;
        WriteData(folder, id, session.ToJson());
        AtomicFile.WriteAllText(Path.Combine(native, id + ".json"), entry.ToString(Formatting.None));
    }

    /// <summary>只收录游戏已校验的手序和明确的编辑记录，不扫描用户其他目录。</summary>
    public static void Publish(string editor, string fingeringFolder, IEnumerable<FingeringCandidate> files,
        IEnumerable<RecentLevel> recent, Action<string>? warn = null)
    {
        var folder = Path.Combine(editor, Folder);
        Directory.CreateDirectory(folder);
        var rows = new JArray();
        foreach (var candidate in files)
        {
            var name = candidate.Name;
            if (string.IsNullOrEmpty(name) || name.IndexOfAny(new[] { '/', '\\', ':' }) >= 0
                || !name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                var source = new FileInfo(Path.Combine(fingeringFolder, name));
                if (!source.Exists || source.Length > CustomFingering.MaxFileBytes)
                {
                    continue;
                }

                var id = Hash("file|" + source.FullName);
                var row = Describe(id, candidate.File, name, source.LastWriteTimeUtc);
                row["path"] = source.FullName;
                // 直接保留手序的原始文本（包括未来版本增加的字段），不把它当 JavaScript 拼接。
                var cache = new FileInfo(Path.Combine(folder, id + ".js"));
                if (!cache.Exists || cache.LastWriteTimeUtc != source.LastWriteTimeUtc)
                {
                    WriteData(folder, id, File.ReadAllText(source.FullName));
                    File.SetLastWriteTimeUtc(cache.FullName, source.LastWriteTimeUtc);
                }

                rows.Add(row);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                warn?.Invoke(ex.Message);
            }
        }

        var native = Path.Combine(folder, "native");
        if (Directory.Exists(native))
        {
            foreach (var path in Directory.EnumerateFiles(native, "*.json"))
            {
                try
                {
                    var item = JObject.Parse(File.ReadAllText(path));
                    if (item["id"]?.Type == JTokenType.String && (string?)item["id"] == Path.GetFileNameWithoutExtension(path)
                        && File.Exists(Path.Combine(folder, Path.GetFileNameWithoutExtension(path) + ".js")))
                    {
                        rows.Add(item);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    warn?.Invoke(ex.Message);
                }
            }
        }

        var index = new JObject
        {
            ["format"] = Format,
            ["files"] = rows,
            ["levels"] = new JArray(recent.Select(level => new JObject
            {
                ["levelPath"] = level.LevelPath,
                ["song"] = level.Song,
                ["artist"] = level.Artist,
                ["time"] = level.Time.ToUnixTimeMilliseconds(),
            })),
        };
        AtomicFile.WriteAllText(Path.Combine(folder, "index.js"), Prefix + index.ToString(Formatting.None) + ";\n");
        // 旧网页会话的迁移清单与游戏索引分开。刷新不覆盖此前已恢复的会话。
        var imported = Path.Combine(folder, "imports.js");
        if (!File.Exists(imported))
        {
            AtomicFile.WriteAllText(imported, "window.RHYTHMHINT_IMPORTS = null;\n");
        }
    }

    private static JObject Describe(string id, CustomFingering file, string name, DateTimeOffset when) => new()
    {
        ["id"] = id,
        ["fileName"] = name,
        ["song"] = file.Song,
        ["artist"] = file.Artist,
        ["charter"] = file.Charter,
        ["keys"] = file.Keys,
        ["notes"] = file.Notes.Count,
        ["charts"] = new JArray(file.Charts),
        ["time"] = when.ToUnixTimeMilliseconds(),
    };

    private static string Hash(string key)
    {
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(key)), 0, 16).Replace("-", string.Empty).ToLowerInvariant();
    }

    private static void WriteData(string folder, string id, string text)
    {
        var data = JsonConvert.ToString(text, '"', StringEscapeHandling.EscapeHtml);
        AtomicFile.WriteAllText(Path.Combine(folder, id + ".js"), $"window.RHYTHMHINT_CHARTS[\"{id}\"] = {data};\n");
    }
}
