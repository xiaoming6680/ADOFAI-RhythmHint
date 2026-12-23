using System;
using System.IO;
using System.Text;

namespace RhythmHint.Core;

/// <summary>
/// 整份换掉一个文件：先写临时文件，旧文件在时用 File.Replace 一步换上（不会出现旧的已删、新的还没移进来的空档），
/// 不在时直接移进来。中途被打断（退出游戏、断电）时旧文件还在，至多留下一个 .tmp。
/// 复现（2026-12-14 主会话审查）：手序、编辑进度、最近编辑原来都是先删旧文件再移临时文件，删完被打断就只剩 .tmp。
/// </summary>
public static class AtomicFile
{
    /// <summary>把 <paramref name="text"/> 写进 <paramref name="path"/>（UTF-8，不带 BOM）。</summary>
    public static void WriteAllText(string path, string text, bool replace = true)
        => Write(path, stream => WriteText(stream, text), replace);

    internal static void WriteAllLines(string path, System.Collections.Generic.IEnumerable<string> lines)
        => Write(path, stream =>
        {
            using var writer = new StreamWriter(stream, new UTF8Encoding(false), 16384, leaveOpen: true);
            foreach (var line in lines) writer.WriteLine(line);
        }, true);

    internal static void WriteText(Stream stream, string text)
    {
        using var writer = new StreamWriter(stream, new UTF8Encoding(false), 4096, leaveOpen: true);
        writer.Write(text);
    }

    internal static void WriteAllBytes(string path, byte[] bytes, bool replace = true) =>
        Write(path, stream => stream.Write(bytes, 0, bytes.Length), replace);

    internal static void Copy(FileStream input, string path, bool replace)
    {
        input.Position = 0;
        Write(path, stream => input.CopyTo(stream), replace, File.GetLastWriteTimeUtc(input.Name));
    }

    /// <summary>先写好临时文件，再取得目标文件的独占写权限核对旧内容。外部改写或删除时保留新版。</summary>
    internal static bool TryReplaceText(string path, string previous, Action<Stream> writeTemp, DateTime? modified = null)
    {
        return Publish(Path.GetDirectoryName(path) ?? string.Empty, writeTemp, temp =>
        {
            if (modified.HasValue) File.SetLastWriteTimeUtc(temp, modified.Value);
            FileStream current;
            try
            {
                // 允许原子换名，持有句柄期间别的写入者不能同时取得写权限。
                current = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete);
            }
            catch (FileNotFoundException) { return null; }
            using (current)
            {
                using var reader = new StreamReader(current, Encoding.UTF8, true, 4096, leaveOpen: true);
                var buffer = new char[4096];
                var offset = 0;
                int n;
                while ((n = reader.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (n > previous.Length - offset) return null;
                    for (var i = 0; i < n; i++) if (previous[offset++] != buffer[i]) return null;
                }
                if (offset != previous.Length) return null;
                File.Replace(temp, path, null);
                return path;
            }
        }) != null;
    }

    private static void Write(string path, Action<Stream> writeTemp, bool replace, DateTime? modified = null)
    {
        Publish(Path.GetDirectoryName(path) ?? string.Empty, writeTemp, temp =>
        {
            if (modified.HasValue) File.SetLastWriteTimeUtc(temp, modified.Value);
            if (replace && File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
            return path;
        });
    }

    /// <summary>导出和回放都只写新文件。选好的名字恰好被占用时，已经生成的文件只改名，不重新打包。</summary>
    internal static string WriteNumbered(string folder, Func<int, string> nameAt, Action<Stream> write, int limit = int.MaxValue)
    {
        Directory.CreateDirectory(folder);
        return Publish(folder, write, temp =>
        {
            for (var i = 0; i < limit; i++)
            {
                var path = Path.Combine(folder, nameAt(i + 1));
                if (File.Exists(path) || Directory.Exists(path)) continue;
                try
                {
                    File.Move(temp, path);
                    return path;
                }
                catch (IOException) when (File.Exists(path) || Directory.Exists(path)) { }
            }
            throw new IOException($"同名文件过多，未写入 {nameAt(1)}");
        })!;
    }

    private static string? Publish(string folder, Action<Stream> writeTemp, Func<string, string?> move)
    {
        // 同一个目标可能同时有两次写入。每次只认自己独占创建的临时文件，失败也不能清理别人的。
        var temp = Path.Combine(folder, Path.GetRandomFileName() + ".tmp");
        var owned = false;
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                owned = true;
                writeTemp(stream);
            }
            var path = move(temp);
            owned = path == null;
            return path;
        }
        finally
        {
            if (owned)
            {
                try { File.Delete(temp); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // 保留写入的原始错误
            }
        }
    }
}
