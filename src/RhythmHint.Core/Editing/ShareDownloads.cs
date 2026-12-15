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

    public sealed class ScanResult
    {
        private readonly List<FingeringShare.Item> _items = new();
        public IReadOnlyList<FingeringShare.Item> Items => _items;
        public FingeringShare.Preview? Single { get; private set; }

        internal void Add(FingeringShare.Preview preview)
        {
            Single = _items.Count == 0 ? preview : null;
            _items.Add(new FingeringShare.Item(preview));
        }

        public static ScanResult One(FingeringShare.Preview preview)
        {
            var result = new ScanResult();
            result.Add(preview);
            return result;
        }
    }

    internal static bool FileError(Exception ex) => ex is IOException or UnauthorizedAccessException or InvalidDataException
        or ArgumentException or FormatException or OverflowException or Newtonsoft.Json.JsonException or NotSupportedException;

    /// <summary>每次返回全部新文件，先按修改时间、再按文件名排序。手动扫描使用独立实例，不受“稍后”和忽略记录影响。</summary>
    public ScanResult Scan(string folder, string hands, string worlds, string ignored)
    {
        var result = new ScanResult();
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return result;
        var skip = new HashSet<string>(ignored.Split('|'), StringComparer.Ordinal);
        var index = new FingeringShare.HandIndex(hands);
        var paths = new DirectoryInfo(folder).EnumerateFiles()
            .Where(f => Candidate(f.Name) && (f.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) == 0)
            .OrderByDescending(f => f.LastWriteTimeUtc).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase);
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
                var key = preview.ContentKey;
                if (!skip.Contains(key) && !_shown.Contains(key) && !FingeringShare.IsInstalled(preview, index, worlds))
                {
                    result.Add(preview);
                    _shown.Add(key);
                }

                _seen[file.FullName] = stamp;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 还在下载或文件被占用，下一轮重试。
            }
            catch (Exception ex) when (FileError(ex))
            {
                _seen[file.FullName] = stamp;
            }
        }

        return result;
    }

    public sealed class ImportResult
    {
        public int Completed { get; internal set; }
        public List<FingeringShare.Item> Failed { get; } = new();
    }

    public static ImportResult InstallSelected(IReadOnlyList<FingeringShare.Item> selected, string hands, string worlds, Action<int>? progress = null)
    {
        var result = new ImportResult();
        var index = new FingeringShare.HandIndex(hands);
        foreach (var item in selected)
        {
            try
            {
                FingeringShare.Install(item, index, worlds);
                result.Completed++;
            }
            catch (Exception ex) when (FileError(ex))
            {
                result.Failed.Add(item);
            }
            progress?.Invoke(result.Completed + result.Failed.Count);
        }
        return result;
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
