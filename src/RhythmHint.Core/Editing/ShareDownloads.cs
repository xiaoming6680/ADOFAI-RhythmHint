using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace RhythmHint.Core;

/// <summary>只在曲库空闲时由单个后台任务使用。只检查下载目录的第一层，不移动下载文件。</summary>
public sealed class ShareDownloads
{
    private readonly Dictionary<string, (long Length, long Time)> _seen = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _shown = new(StringComparer.Ordinal);

    public static bool Candidate(string name) =>
        name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || name.EndsWith(FingeringShare.Extension, StringComparison.OrdinalIgnoreCase)
        || (name.IndexOf(".rhythmhint (", StringComparison.OrdinalIgnoreCase) >= 0 && name.EndsWith(").zip", StringComparison.OrdinalIgnoreCase));

    public FingeringShare.Preview? Next(string folder, string hands, string worlds, string ignored)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return null;
        var skip = new HashSet<string>(ignored.Split('|'), StringComparer.Ordinal);
        var paths = new DirectoryInfo(folder).EnumerateFiles()
            .Where(f => Candidate(f.Name) && (f.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) == 0)
            .OrderByDescending(f => f.LastWriteTimeUtc);
        foreach (var file in paths)
        {
            var stamp = (file.Length, file.LastWriteTimeUtc.Ticks);
            if ((_seen.TryGetValue(file.FullName, out var previous) && previous == stamp) || file.Length == 0) continue;
            try
            {
                if (file.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && !LooksLikeHand(file))
                {
                    _seen[file.FullName] = stamp;
                    continue;
                }

                var preview = FingeringShare.Inspect(file.FullName);
                _seen[file.FullName] = stamp;
                if (skip.Contains(preview.ContentKey) || _shown.Contains(preview.ContentKey) || FingeringShare.IsInstalled(preview, hands, worlds)) continue;
                _shown.Add(preview.ContentKey);
                return preview;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 还在下载或文件被占用，下一轮重试。
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException or FormatException or OverflowException
                or Newtonsoft.Json.JsonException or NotSupportedException)
            {
                _seen[file.FullName] = stamp;
            }
        }

        return null;
    }

    public static bool ShowInPicker(FileInfo file)
    {
        try
        {
            if ((file.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0) return false;
            if (file.Extension.Equals(".json", StringComparison.OrdinalIgnoreCase)) return LooksLikeHand(file);
            return file.Extension.Equals(".zip", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static bool LooksLikeHand(FileInfo file)
    {
        if (file.Length > CustomFingering.MaxFileBytes) return false;
        using var input = file.OpenRead();
        var buffer = new byte[4096];
        var count = input.Read(buffer, 0, buffer.Length);
        return Encoding.UTF8.GetString(buffer, 0, count).Contains("rhythmhint-fingering");
    }
}
