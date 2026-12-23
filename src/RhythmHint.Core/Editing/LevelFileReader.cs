using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace RhythmHint.Core;

/// <summary>只供本地曲库索引和评级使用。原谱面和游戏加载流程不变。</summary>
public static class LevelFileReader
{
    // 常见的主文件就在根目录，避免为寻找它再遍历全部素材文件夹。
    // 允许玩家主动选中的目录是联接，不沿子目录里的联接递归回去。
    public static string? Find(string folder, CancellationToken stop = default)
    {
        stop.ThrowIfCancellationRequested();
        var main = Path.Combine(folder, "main.adofai");
        if (File.Exists(main)) return main;
        var dirs = new Queue<string>();
        dirs.Enqueue(folder);
        string? first = null, normal = null;
        while (dirs.Count > 0)
        {
            stop.ThrowIfCancellationRequested();
            var dir = dirs.Dequeue();
            try
            {
                foreach (var file in Directory.EnumerateFiles(dir, "*.adofai"))
                {
                    stop.ThrowIfCancellationRequested();
                    if (!string.Equals(Path.GetExtension(file), ".adofai", StringComparison.OrdinalIgnoreCase)) continue;
                    var name = Path.GetFileName(file);
                    if (string.Equals(name, "main.adofai", StringComparison.OrdinalIgnoreCase)) return file;
                    first ??= file;
                    if (!string.Equals(name, "backup.adofai", StringComparison.OrdinalIgnoreCase) && name[0] != '.')
                        normal ??= file;
                }
                foreach (var child in new DirectoryInfo(dir).EnumerateDirectories())
                {
                    stop.ThrowIfCancellationRequested();
                    if ((child.Attributes & FileAttributes.ReparsePoint) == 0) dirs.Enqueue(child.FullName);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // 下载或解压途中某个目录消失，保留已找到的候选。
            }
        }
        return normal ?? first;
    }

    public static LevelHeader? Header(string file, int previewTiles = LevelHeader.MaxCoverTiles, CancellationToken stop = default)
        => LevelHeader.Parse(Read(file, false, stop), Math.Max(0, Math.Min(previewTiles, LevelHeader.MaxCoverTiles)));

    public static string RatingText(string file, CancellationToken stop = default) => Read(file, true, stop);

    // 小谱沿用原解析。大谱按块跳过不参与评级的顶层数组，不能假定 actions 在 decorations 前面。
    // 不重排、转换或舍入任何保留的字段，也不为每个装饰对象创建 JSON token。
    private static string Read(string file, bool timing, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        using var reader = File.OpenText(file);
        if (reader.BaseStream.Length <= 65536) return reader.ReadToEnd();
        var output = new StringBuilder(8192);
        var buffer = new char[8192];
        var depth = 0;
        var quote = false;
        var escaped = false;
        var comment = Comment.None;
        var previous = '\0';
        var keyStart = -1;
        var key = "";
        var skip = false;
        var hasAngles = false;
        var hasSettings = false;
        while (true)
        {
            stop.ThrowIfCancellationRequested();
            var count = reader.Read(buffer, 0, buffer.Length);
            if (count == 0) return output.ToString();
            for (var i = 0; i < count; i++)
            {
                var c = buffer[i];
                if (!skip) output.Append(c);
                var last = previous;
                previous = c;
                if (comment != Comment.None)
                {
                    if ((comment == Comment.Line && c == '\n') || (comment == Comment.Block && last == '*' && c == '/'))
                    {
                        comment = Comment.None;
                        previous = '\0';
                    }
                    continue;
                }
                if (quote)
                {
                    if (escaped) escaped = false;
                    else if (c == '\\') escaped = true;
                    else if (c == '"')
                    {
                        quote = false;
                        if (keyStart >= 0)
                        {
                            key = output.ToString(keyStart, output.Length - keyStart - 1);
                            keyStart = -1;
                        }
                    }
                    continue;
                }
                if (last == '/' && (c == '/' || c == '*'))
                {
                    comment = c == '/' ? Comment.Line : Comment.Block;
                    previous = '\0';
                }
                else if (c == '"')
                {
                    quote = true;
                    if (depth == 1 && key.Length == 0) keyStart = output.Length;
                }
                else if (c == ',' && depth == 1) key = "";
                else if (c == '[' || c == '{')
                {
                    if (depth == 1 && c == '[' && (key == "decorations" || (!timing && key == "actions"))) skip = true;
                    depth++;
                }
                else if (c == ']' || c == '}')
                {
                    depth--;
                    if (depth != 1) continue;
                    if (skip)
                    {
                        output.Append(c);
                        skip = false;
                    }
                    if (timing) continue;
                    if (key == "angleData" && c == ']') hasAngles = true;
                    if (key == "settings" && c == '}') hasSettings = true;
                    if (hasAngles && hasSettings) return output.Append('}').ToString();
                }
            }
        }
    }

    private enum Comment { None, Line, Block }
}
