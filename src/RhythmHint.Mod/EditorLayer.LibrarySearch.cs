using System;
using System.Collections.Generic;
using System.IO;
using RhythmHint.Core;

namespace RhythmHint;

internal sealed partial class LibraryLevel
{
    // 构造关卡时随文件头在扫描线程处理。曲名、曲师和谱师只用于显示与搜索，
    // 手序匹配仍用原始元数据算出的 SongKey，不能把回退文件名当作真实曲名。
    internal (string Song, string Artist, string Charter) Search { get; private set; }
    internal string SearchPath { get; private set; } = string.Empty;

    private void PrepareSearch()
    {
        Search = LibraryLabel(Path, Header.Song, Header.Artist, Header);
        // 常用文件夹可来自手写设置，可能包含相对路径。与编辑器的 SamePath 对齐，
        // 免得选中一个靠后的曲目就要为它前面的每首歌重复调用 GetFullPath。
        SearchPath = Path;
        if (Path.IndexOf('\\') < 0 && Path.IndexOf('/') < 0) return;
        try
        {
            var full = System.IO.Path.GetFullPath(Path);
            if (full != Path) SearchPath = full;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            // 和编辑器打开非标准路径时一样，退回原字符串。
        }
    }

    internal static (string Song, string Artist, string Charter) LibraryLabel(string path, string song, string artist, LevelHeader? header)
    {
        var plain = CustomFingering.PlainText(LevelTitle.SongOrFiles(song, artist, header?.SongFile, path));
        return (plain.Length > 0 ? plain : System.IO.Path.GetFileNameWithoutExtension(path),
            CustomFingering.PlainText(artist), CustomFingering.PlainText(header?.Charter ?? string.Empty));
    }
}

internal sealed partial class EditorLayer
{
    // 目录前缀占用排序中的一段连续区间，例如 [A\, A])。只排序目录边界，
    // 每个关卡二分落桶一次，前缀和给出各目录的关卡数，父子目录可同时命中。
    private static int[] FolderCounts(IReadOnlyList<string> folders, IReadOnlyList<LibraryLevel> levels)
    {
        if (folders.Count == 0) return Array.Empty<int>();
        var counts = new int[folders.Count];
        var roots = new string[folders.Count];
        for (var i = 0; i < folders.Count; i++) roots[i] = FolderRoot(folders[i]);
        if (roots.Length <= 3)
        {
            foreach (var level in levels)
                for (var i = 0; i < roots.Length; i++)
                    if (level.Path.StartsWith(roots[i], StringComparison.OrdinalIgnoreCase)) counts[i]++;
            return counts;
        }

        var comparer = StringComparer.OrdinalIgnoreCase;
        var upper = new string[roots.Length];
        var bounds = new SortedSet<string>(comparer);
        for (var i = 0; i < roots.Length; i++)
        {
            upper[i] = roots[i].Substring(0, roots[i].Length - 1) + (char)(Path.DirectorySeparatorChar + 1);
            bounds.Add(roots[i]);
            bounds.Add(upper[i]);
        }
        var sorted = new string[bounds.Count];
        bounds.CopyTo(sorted);
        var before = new int[sorted.Length + 1];
        foreach (var level in levels)
        {
            var slot = Array.BinarySearch(sorted, level.Path, comparer);
            before[slot < 0 ? ~slot : slot + 1]++;
        }
        for (var i = 1; i < sorted.Length; i++) before[i] += before[i - 1];
        for (var i = 0; i < roots.Length; i++)
            counts[i] = before[Array.BinarySearch(sorted, upper[i], comparer)] - before[Array.BinarySearch(sorted, roots[i], comparer)];
        return counts;
    }
}
