using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;

namespace RhythmHint.Core;

/// <summary>游戏原生关卡与手序。只打包关卡明确引用的媒体，接收端按同一份清单逐项核对。</summary>
public static class FingeringShare
{
    public const string Extension = ".rhythmhint.zip";
    private const string ChartEntry = "Level/main.adofai";
    private const string HandEntry = "RhythmHint.json";
    private const int MaxLevelBytes = 48 * 1024 * 1024;
    private const int MaxAssets = 8192;
    private const long MaxBytes = 2L * 1024 * 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly HashSet<string> Media = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ogg", ".mp3", ".wav", ".flac", ".m4a", ".aac", ".opus", ".aif", ".aiff",
        ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".tga", ".tif", ".tiff",
        ".mp4", ".m4v", ".webm", ".mov", ".avi", ".ogv", ".mkv", ".mpg", ".mpeg",
    };

    public static bool CanPackage(string path) =>
        !string.IsNullOrEmpty(path) && Path.IsPathRooted(path) && path.EndsWith(".adofai", StringComparison.OrdinalIgnoreCase);

    private static InvalidDataException Invalid() => new("Invalid RhythmHint level package.");

    private static string Relative(string value)
    {
        var name = value.Replace('\\', '/');
        while (name.StartsWith("./", StringComparison.Ordinal)) name = name.Substring(2);
        var parts = name.Split('/');
        if (parts.Length > 32 || name.Length > 768 ||
            parts.Any(p => p.Length == 0 || p == "." || p == ".." || p.EndsWith(".", StringComparison.Ordinal)
                || p != p.Trim() || !EditDraft.UsableFileName(p + ".json")))
            throw Invalid();
        return name;
    }

    private static HashSet<string> Assets(byte[] level)
    {
        if (LevelJson.TryParse(Utf8.GetString(level)) is not JObject root || root["settings"] is not JObject settings
            || (root["pathData"] == null && root["angleData"] == null) || settings["songFilename"]?.Type != JTokenType.String)
            throw Invalid();

        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in root.Descendants().OfType<JProperty>())
        {
            if (p.Value?.Type != JTokenType.String) continue;
            var name = p.Name.ToLowerInvariant();
            if (!(name.Contains("image") || name.Contains("texture") || name.Contains("video")
                || name.Contains("filename") || name.Contains("sound") || name.Contains("audio")
                || name is "previewicon" or "vidfile" or "decorationicon" or "sprite")) continue;
            var value = (string?)p.Value ?? string.Empty;
            if (string.IsNullOrWhiteSpace(value)) continue;
            var dot = value.LastIndexOf('.');
            if (dot < 0 || !Media.Contains(value.Substring(dot)))
            {
                if (name == "songfilename" || value.Contains("://") || value.Contains("..") || value.Contains("\\") || value.Contains("/"))
                    throw Invalid();
                continue;
            }

            files.Add(Relative(value));
            if (files.Count > MaxAssets) throw Invalid();
        }

        if (string.IsNullOrWhiteSpace((string?)settings["songFilename"])) throw Invalid();
        return files;
    }

    private static string AssetPath(string root, string name)
    {
        var current = root;
        foreach (var component in name.Split('/'))
        {
            current = Path.Combine(current, component);
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) throw Invalid();
        }
        return current;
    }

    private static void Copy(Stream input, Stream output, long length)
    {
        var buffer = new byte[65536];
        while (length > 0)
        {
            var read = input.Read(buffer, 0, (int)Math.Min(length, buffer.Length));
            if (read == 0) throw Invalid();
            output.Write(buffer, 0, read);
            length -= read;
        }
        if (input.ReadByte() != -1) throw Invalid();
    }

    private static byte[] Read(Stream stream, long length, int limit)
    {
        if (length <= 0 || length > limit) throw Invalid();
        using var memory = new MemoryStream((int)length);
        Copy(stream, memory, length);
        return memory.ToArray();
    }

    /// <summary>快照在主线程取得。关卡、图片、音乐等都在返回的后台任务中读取，避免大文件卡住窗口。</summary>
    public static Func<string> Prepare(EditDocument doc, string levelPath, string folder, string stem, DateTimeOffset time)
    {
        if (!CanPackage(levelPath)) throw Invalid();
        var snapshot = doc.ToFingering(time);
        return () =>
        {
            var root = Path.GetDirectoryName(levelPath)!;
            if ((File.GetAttributes(levelPath) & FileAttributes.ReparsePoint) != 0) throw Invalid();
            using var chart = File.OpenRead(levelPath);
            var level = Read(chart, chart.Length, MaxLevelBytes);
            var assets = Assets(level);
            var hand = Utf8.GetBytes(snapshot.ToJson());
            if (hand.Length > CustomFingering.MaxFileBytes) throw Invalid();
            return EditorExport.WriteNew(folder, stem, Extension, output =>
            {
                using var zip = new ZipArchive(output, ZipArchiveMode.Create, true, Encoding.UTF8);
                using (var data = zip.CreateEntry(HandEntry).Open()) data.Write(hand, 0, hand.Length);
                using (var data = zip.CreateEntry(ChartEntry).Open()) data.Write(level, 0, level.Length);
                long total = level.Length + hand.Length;
                foreach (var asset in assets)
                {
                    using var input = File.OpenRead(AssetPath(root, asset));
                    if (input.Length > MaxBytes - total) throw Invalid();
                    total += input.Length;
                    using var data = zip.CreateEntry("Level/" + asset, CompressionLevel.NoCompression).Open();
                    Copy(input, data, input.Length);
                }
            });
        };
    }

    public sealed class Preview
    {
        internal Preview(string path, byte[] hand, string? levelId, string id, int assets, long size)
        {
            Source = path;
            Hand = hand;
            File = CustomFingering.Parse(Utf8.GetString(hand).TrimStart('\uFEFF'));
            if (File.Hits.Count == 0 || !KeyLayout.IsMode(File.Keys)) throw Invalid();
            LevelId = levelId;
            Id = id;
            FileId = HandIdentity(File);
            AssetCount = assets;
            Size = size;
        }

        public string Source { get; }
        public string Id { get; }
        public string FileId { get; }
        public CustomFingering File { get; }
        public bool Bundle => LevelId != null;
        public int AssetCount { get; }
        public long Size { get; }
        public LevelHeader? Header { get; internal set; }
        public byte[]? Cover { get; internal set; }
        internal byte[] Hand { get; }
        internal string? LevelId { get; }
        public string ContentKey => Bundle ? Digest(Utf8.GetBytes(LevelId + FileId)) : FileId;
    }

    public readonly record struct Installed(string Name, string? LevelPath);

    private static string Hex(byte[] hash) => BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();

    private static string Digest(byte[] bytes)
    {
        using var sha = SHA256.Create();
        return Hex(sha.ComputeHash(bytes));
    }

    public static Preview Inspect(string path)
    {
        using var input = File.OpenRead(path);
        if (path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            var hand = Read(input, input.Length, CustomFingering.MaxFileBytes);
            return new Preview(path, hand, null, Digest(hand), 0, hand.Length);
        }

        return InspectArchive(path, input, null);
    }

    private static Preview InspectArchive(string path, FileStream input, string? stage)
    {
        if (!path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || input.Length > MaxBytes + MaxLevelBytes)
            throw Invalid();
        using var zip = new ZipArchive(input, ZipArchiveMode.Read, true, Encoding.UTF8);
        if (zip.Entries.Count > MaxAssets + 2) throw Invalid();
        var members = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var e in zip.Entries)
        {
            if (e.Length < 0 || e.Length > MaxBytes - total || members.ContainsKey(e.FullName)) throw Invalid();
            total += e.Length;
            members.Add(e.FullName, e);
        }

        byte[] Open(string name, int limit)
        {
            if (!members.TryGetValue(name, out var entry)) throw Invalid();
            using var stream = entry.Open();
            return Read(stream, entry.Length, limit);
        }

        var hand = Open(HandEntry, CustomFingering.MaxFileBytes);
        var level = Open(ChartEntry, MaxLevelBytes);
        var assets = Assets(level);
        if (members.Count != assets.Count + 2) throw Invalid();
        foreach (var asset in assets)
            if (!members.ContainsKey("Level/" + asset)) throw Invalid();

        // 关卡目录按谱面和素材内容定位。修改手序、重新打包或只改变导出时间不会再装一份同样的关卡。
        var identity = new StringBuilder(Digest(level));
        if (stage != null) File.WriteAllBytes(Path.Combine(stage, "main.adofai"), level);
        foreach (var asset in assets.OrderBy(n => n, StringComparer.Ordinal))
        {
            var entry = members["Level/" + asset];
            Stream target = Stream.Null;
            if (stage != null)
            {
                var destination = Path.Combine(stage, asset.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                target = new FileStream(destination, FileMode.CreateNew, FileAccess.Write);
            }

            using (target)
            using (var stream = entry.Open())
            using (var sha = SHA256.Create())
            using (var hashed = new CryptoStream(target, sha, CryptoStreamMode.Write))
            {
                Copy(stream, hashed, entry.Length);
                hashed.FlushFinalBlock();
                identity.Append(Hex(sha.Hash!));
            }
        }

        var levelId = Digest(Utf8.GetBytes(identity.ToString()));
        var id = Digest(Utf8.GetBytes(levelId + Digest(hand)));
        var result = new Preview(path, hand, levelId, id, assets.Count, input.Length);
        if (stage == null)
        {
            result.Header = LevelHeader.Parse(Utf8.GetString(level).TrimStart('\uFEFF'));
            var image = result.Header?.PreviewImage;
            if (!string.IsNullOrWhiteSpace(image))
            {
                var name = "Level/" + Relative(image!);
                if (members.TryGetValue(name, out var cover) && cover.Length > 0 && cover.Length <= 4 * 1024 * 1024)
                {
                    var data = Open(name, 4 * 1024 * 1024);
                    if (UsableCover(data)) result.Cover = data;
                }
            }
        }
        return result;
    }

    // 封面在玩家确认前预览。只解码尺寸可控的 PNG 和 JPEG，其他格式仍可打包。
    internal static bool UsableCover(byte[] data)
    {
        static bool Fits(int width, int height) =>
            width > 0 && height > 0 && width <= 4096 && height <= 4096 && width * height <= 8 * 1024 * 1024;
        int U16(int i) => (data[i] << 8) | data[i + 1];
        if (data.Length < 24) return false;
        if (U16(0) == 0x8950 && U16(2) == 0x4e47 && U16(12) == 0x4948 && U16(14) == 0x4452)
            return U16(16) == 0 && U16(20) == 0 && Fits(U16(18), U16(22));
        if (U16(0) != 0xffd8) return false;
        for (var i = 2; i + 9 < data.Length && data[i] == 255;)
        {
            var marker = data[i + 1];
            if (marker == 255) { i++; continue; }
            var size = U16(i + 2);
            if (size < 2 || i + 2 + size > data.Length) return false;
            if (marker is 0xc0 or 0xc1 or 0xc2) return size >= 8 && Fits(U16(i + 7), U16(i + 5));
            i += size + 2;
        }

        return false;
    }

    // 导出包和单独导出的 JSON 时间戳不同，比较时仅排除导出时间，保留作者、说明和全部手序。
    private static string HandIdentity(CustomFingering file)
    {
        var timestamp = file.UpdatedAt;
        try
        {
            file.UpdatedAt = DateTimeOffset.MinValue;
            return Digest(Utf8.GetBytes(file.ToJson()));
        }
        finally { file.UpdatedAt = timestamp; }
    }

    // 批量列表不持有完整手序、封面或关卡，只保留展示信息与确认时要复核的内容摘要。
    public sealed class Item
    {
        internal Item(Preview preview)
        {
            Source = preview.Source;
            Id = preview.Id;
            LevelId = preview.LevelId;
            ContentKey = preview.ContentKey;
            Size = preview.Size;
            AssetCount = preview.AssetCount;
            var file = preview.File;
            Song = Line(file.Song);
            if (Song.Length == 0) Song = Line(preview.Header?.Song ?? "");
            if (Song.Length == 0) Song = Line(Path.GetFileName(Source));
            Artist = Line(file.Artist);
            Author = Line(file.Author);
            Keys = file.Keys;
            NoteCount = file.Notes.Count;
            var start = file.Notes[0].Time;
            var duration = Math.Max(0.001, file.Hits[file.Hits.Count - 1].Time - start);
            foreach (var n in file.Notes)
            {
                var index = (int)((n.Time - start) / duration * Density.Length);
                Density[Math.Max(0, Math.Min(index, Density.Length - 1))] += n.Lanes.Count;
            }
            var peak = Math.Max(1, Density.Max());
            for (var i = 0; i < Density.Length; i++) Density[i] /= peak;
        }

        private static string Line(string value) => CustomFingering.PlainText(value).Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
        public string Source { get; }
        public string Id { get; }
        public string ContentKey { get; }
        public string Song { get; }
        public string Artist { get; }
        public string Author { get; }
        public int Keys { get; }
        public int NoteCount { get; }
        public int AssetCount { get; }
        public long Size { get; }
        public bool Bundle => LevelId != null;
        public float[] Density { get; } = new float[44];
        internal string? LevelId { get; }
    }

    // 只在一次扫描或安装中共享。批量处理时每份本机 JSON 最多读一次。
    internal sealed class HandIndex
    {
        private readonly Dictionary<string, string> _byContent = new(StringComparer.Ordinal);
        private bool _loaded;
        public string Folder { get; }

        public HandIndex(string folder) => Folder = folder;

        public void Add(string key, string name) => _byContent[key] = name;

        public string? Find(Preview info)
        {
            if (!_loaded)
            {
                if (Directory.Exists(Folder))
                {
                    foreach (var path in Directory.EnumerateFiles(Folder, "*.json"))
                    {
                        try
                        {
                            var file = new FileInfo(path);
                            if ((file.Attributes & FileAttributes.ReparsePoint) != 0 || file.Length > CustomFingering.MaxFileBytes) continue;
                            using var input = file.OpenRead();
                            var bytes = Read(input, input.Length, CustomFingering.MaxFileBytes);
                            var other = CustomFingering.Parse(Utf8.GetString(bytes).TrimStart('\uFEFF'));
                            var key = HandIdentity(other);
                            if (!_byContent.ContainsKey(key)) Add(key, file.Name);
                        }
                        catch (Exception ex) when (ShareDownloads.FileError(ex))
                        {
                            // 其它损坏的手序不影响此次导入。
                        }
                    }
                }
                _loaded = true;
            }
            return _byContent.TryGetValue(info.FileId, out var name) && File.Exists(Path.Combine(Folder, name)) ? name : null;
        }
    }

    private static string LevelFolder(string levelId, string worlds) => Path.Combine(worlds, "RhythmHint-" + levelId.Substring(0, 20));

    public static bool IsInstalled(Preview info, string hands, string worlds) =>
        IsInstalled(info, new HandIndex(hands), worlds);

    internal static bool IsInstalled(Preview info, HandIndex hands, string worlds) =>
        (!info.Bundle || File.Exists(Path.Combine(LevelFolder(info.LevelId!, worlds), "main.adofai"))) && hands.Find(info) != null;

    public static Installed Install(Preview expected, string hands, string worlds) =>
        Install(new Item(expected), new HandIndex(hands), worlds);

    /// <summary>只在确认后执行。重新核对源文件，再把临时目录整体移入曲库。</summary>
    internal static Installed Install(Item expected, HandIndex index, string worlds)
    {
        var hands = index.Folder;
        if (expected.Bundle && string.IsNullOrEmpty(worlds)) throw Invalid();
        var levelDir = expected.Bundle ? LevelFolder(expected.LevelId!, worlds) : null;
        var levelPath = levelDir == null ? null : Path.Combine(levelDir, "main.adofai");
        string? stage = null;
        try
        {
            Preview current;
            if (levelDir != null)
            {
                Directory.CreateDirectory(worlds);
                if (!Directory.Exists(levelDir))
                {
                    stage = Path.Combine(worlds, ".rh-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(stage);
                }
                else if ((File.GetAttributes(levelDir) & FileAttributes.ReparsePoint) != 0 || !File.Exists(levelPath)) throw Invalid();

                using var input = File.OpenRead(expected.Source);
                current = InspectArchive(expected.Source, input, stage);
            }
            else current = Inspect(expected.Source);
            if (current.Id != expected.Id) throw Invalid();

            var name = index.Find(current);
            if (name == null)
            {
                var stem = Path.GetFileNameWithoutExtension(current.File.SuggestedFileName());
                var result = EditorExport.WriteNew(hands, stem, EditSaver.Extension,
                    output => output.Write(current.Hand, 0, current.Hand.Length));
                name = Path.GetFileName(result);
                index.Add(current.FileId, name);
            }

            if (stage != null)
            {
                Directory.Move(stage, levelDir!);
                stage = null;
            }
            return new Installed(name, levelPath);
        }
        finally
        {
            if (stage != null && Directory.Exists(stage)) Directory.Delete(stage, recursive: true);
        }
    }
}
