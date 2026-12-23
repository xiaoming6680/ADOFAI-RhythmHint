using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace RhythmHint.Core;

/// <summary>
/// 游戏装在浏览器不让网页写的文件夹里时（Steam 默认装在 C:\Program Files (x86)），编辑器存不进 Mods/RhythmHint/Fingerings：
/// 浏览器弹「由于此文件夹包含系统文件，无法将其打开」（2026-11-19 玩家截图）。这时编辑器改存到「文档\RhythmHint\Fingerings」，
/// Mod 每秒把那里的手序搬进游戏的手序文件夹。手序仍以游戏的文件夹为准，搬走而不是复制：游戏里删掉的不会再被复制回来。
/// </summary>
public static class FingeringInbox
{
    /// <summary>
    /// Windows 上浏览器连同里面的子文件夹都不让网页选的文件夹（Chromium 的 File System Access 黑名单：
    /// 程序目录、系统目录、AppData、ProgramData）。取不到的跳过。
    /// </summary>
    public static IEnumerable<string> WindowsBlockedRoots()
    {
        yield return Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        yield return Environment.GetEnvironmentVariable("ProgramW6432") ?? string.Empty;
        yield return Environment.GetEnvironmentVariable("ProgramFiles") ?? string.Empty;
        yield return Environment.GetEnvironmentVariable("ProgramFiles(x86)") ?? string.Empty;
        yield return Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
    }

    /// <summary><paramref name="folder"/> 是不是在 <paramref name="blockedRoots"/> 之一里面（或者就是它）。不分大小写。</summary>
    public static bool BrowserBlocks(string folder, IEnumerable<string> blockedRoots)
    {
        var path = Normalize(folder);
        if (path == null)
        {
            return false;
        }

        foreach (var root in blockedRoots)
        {
            var r = Normalize(root);
            if (r != null && path.StartsWith(r, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>同名的另一首谱的手序最多编到几号（「名字 (99).json」），再多就不存了。</summary>
    public const int MaxNumbered = 99;

    private const string Transfer = ".rhythmhint-transfer";

    // 先处理上次中断的文件，再处理浏览器新写的同名文件。网页刚创建的空文件不能提前搬走。
    private static IEnumerable<FileInfo> Ready(string inbox)
    {
        var pending = new DirectoryInfo(Path.Combine(inbox, Transfer));
        if (pending.Exists && (pending.Attributes & FileAttributes.ReparsePoint) != 0) yield break;
        foreach (var folder in new[] { pending, new DirectoryInfo(inbox) })
        {
            if (!folder.Exists) continue;
            foreach (var file in folder.EnumerateFiles("*.json"))
            {
                if (file.Length is > 0 and <= CustomFingering.MaxFileBytes && !file.IsReadOnly) yield return file;
            }
        }
    }

    public static bool HasPending(string inbox)
    {
        using var files = Ready(inbox).GetEnumerator();
        return files.MoveNext();
    }

    /// <summary>
    /// 把 <paramref name="inbox"/> 里的 .json 搬进 <paramref name="target"/>，文件名按 <see cref="SaveName"/> 选（不覆盖别的谱的手序）。
    /// 搬不动的（浏览器正在写、被占用）留到下次。返回搬过去后的文件名。没有要搬的就不建 <paramref name="target"/>。
    /// </summary>
    public static List<string> MoveInto(string inbox, string target) => MoveInto(inbox, target, out _);

    /// <param name="inbox">中转文件夹。</param>
    /// <param name="target">游戏的手序文件夹。</param>
    /// <param name="problem">
    /// 列不出中转文件夹（刚好被删、没有权限）或建不了手序文件夹时的原因，这一次什么都没搬，下一秒再试；没问题为空。
    /// 复现（2026-11-19 第二轮评审）：原来这两步在逐个文件的 try 外面，异常漏到 Overlay 的兜底，整个 Mod 停用。
    /// </param>
    public static List<string> MoveInto(string inbox, string target, out string problem)
    {
        var moved = new List<string>();
        problem = string.Empty;
        var comparison = Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!Directory.Exists(inbox) || string.Equals(Normalize(inbox), Normalize(target), comparison))
        {
            return moved;
        }

        List<FileInfo> files;
        try
        {
            files = new List<FileInfo>(Ready(inbox));
            if (files.Count > 0)
            {
                Directory.CreateDirectory(target);
                Directory.CreateDirectory(Path.Combine(inbox, Transfer));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = ex.Message;
            return moved;
        }

        foreach (var source in files)
        {
            try
            {
                var original = Path.Combine(inbox, source.Name);
                var staging = Path.Combine(inbox, Transfer, source.Name);
                // 在中转目录内原子改名，避免复制后删掉网页刚刚另存的新版。读锁挡住改名时不写目标。
                if (!string.Equals(source.DirectoryName, Path.GetFullPath(Path.Combine(inbox, Transfer)), StringComparison.OrdinalIgnoreCase))
                {
                    File.Move(original, staging);
                }
                try
                {
                    string name;
                    using (var input = new FileStream(staging, FileMode.Open, FileAccess.Read, FileShare.None))
                    {
                        if (input.Length is 0 or > CustomFingering.MaxFileBytes) throw new IOException("文件大小已改变");
                        using var reader = new StreamReader(input, Encoding.UTF8, true, 4096, leaveOpen: true);
                        var text = reader.ReadToEnd();
                        var choice = Resolve(target, source.Name, text, "", false, "");
                        name = choice.Name;
                        if (choice.Previous != null)
                        {
                            input.Position = 0;
                            if (!AtomicFile.TryReplaceText(Path.Combine(target, name), choice.Previous,
                                output => input.CopyTo(output), File.GetLastWriteTimeUtc(staging)))
                            {
                                // 搬运期间目标另有修改。保留两份，不能下一轮又覆盖同一作者刚改的文件。
                                name = Resolve(target, source.Name, text, "", true, "").Name;
                                AtomicFile.Copy(input, Path.Combine(target, name), replace: false);
                            }
                        }
                        else AtomicFile.Copy(input, Path.Combine(target, name), replace: false);
                    }

                    File.Delete(staging);
                    moved.Add(name);
                }
                catch
                {
                    // 有新版本就让两份并存，下次从旧的一份接着搬。
                    if (!File.Exists(original) && File.Exists(staging)) File.Move(staging, original);
                    throw;
                }
            }
            catch (IOException)
            {
                // 浏览器还在写或者文件被占用：下一秒再搬
            }
            catch (UnauthorizedAccessException)
            {
                // 没有权限：留在原处，下一秒再试（一直不行时编辑器那边的文件也还在）
            }
        }

        return moved;
    }

    /// <summary>
    /// 存进 <paramref name="folder"/> 用哪个文件名：<paramref name="name"/> 没人用、或用着的是同一关同一位作者的手序（认得同一份谱面指纹、键数也一样，
    /// 作者按 <see cref="CustomFingering.AuthorKey"/> 认，玩家重新保存）就用它；用着的是另一首谱的（同一首歌不同谱师）、同一关别的键数的、
    /// 同一关别人的（导入别人分享的）或读不出来的，依次试「名字 (2).json」「名字 (3).json」……，不覆盖别人的手序。
    /// 复现（2026-11-19 评审）：建议名只有「曲师 - 曲名」，原来同名直接覆盖；2026-12-12 用户：同一关别人的手序也另存，两边默认文件名一样。
    /// 编辑器直接存进文件夹时按同样的规则（model.js 的 saveName）。
    /// </summary>
    /// <param name="text">要存的手序文件内容；它读不出来时不覆盖任何已有的文件。</param>
    /// <param name="usedFile">
    /// 游戏这一关正用着的那份文件的名字（游戏内手序编辑器存的时候给，同 model.js 的 usedFile）：候选名就是它时直接覆盖。
    /// Windows 的文件名不分大小写，这里也不分。中转文件夹搬文件时不给。
    /// </param>
    public static string SaveName(string folder, string name, string text, string usedFile = "", bool requireNew = false) =>
        Resolve(folder, name, text, usedFile, requireNew, "").Name;

    internal static (string Name, string? Previous) Resolve(string folder, string name, string text, string usedFile, bool requireNew, string protectedFile)
    {
        var mine = LevelOf(text);
        for (var k = 1; k <= MaxNumbered; k++)
        {
            var candidate = Numbered(name, k);
            var path = Path.Combine(folder, candidate);
            if (Directory.Exists(path)) continue;
            // 游戏这一关正用着的那份：同一关就直接覆盖（不看作者）；另一首谱的不覆盖（2026-12-14 主会话审查：曲库选过 A 的卡片再换到 B 编辑，
            // B 的 UsedFile 成了 A.json，保存时把 A 的手序整份覆盖）
            var used = usedFile.Length > 0 && string.Equals(candidate, usedFile, StringComparison.OrdinalIgnoreCase);
            if (!File.Exists(path)) return (candidate, null);
            if (string.Equals(candidate, protectedFile, StringComparison.OrdinalIgnoreCase)) continue;
            if (!requireNew && OverwritableText(path, mine, sameAuthor: !used) is { } previous) return (candidate, previous);
        }

        throw new IOException($"同名的手序已有 {MaxNumbered} 份，{name} 没有存进去");
    }

    /// <summary>第 k 个候选文件名：Song.json、Song (2).json、Song (3).json……</summary>
    public static string Numbered(string name, int k)
    {
        if (k <= 1)
        {
            return name;
        }

        var stem = name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? name.Substring(0, name.Length - 5) : name;
        var suffix = $" ({k}).json";
        var limit = 255 - suffix.Length;
        if (stem.Length > limit)
        {
            stem = stem.Substring(0, char.IsHighSurrogate(stem[limit - 1]) ? limit - 1 : limit);
        }

        return stem + suffix;
    }

    /// <summary>手序认得的谱面指纹、键数和作者（<see cref="CustomFingering.AuthorKey"/>）。</summary>
    internal static (HashSet<string> Charts, int Keys, string Author) LevelOf(string text)
    {
        try
        {
            var file = CustomFingering.Parse(text);
            return (new HashSet<string>(file.Charts, StringComparer.Ordinal), file.Keys, CustomFingering.AuthorKey(file.Author));
        }
        catch (FormatException)
        {
            return (new HashSet<string>(), 0, string.Empty); // 读不出来的手序：和谁都不算同一关
        }
    }

    /// <summary>已有的 <paramref name="path"/> 能不能被 <paramref name="mine"/> 覆盖：同一关（谱面指纹有重合、键数一样）、同一位作者（正用着的那份不看作者）。</summary>
    private static string? OverwritableText(string path, (HashSet<string> Charts, int Keys, string Author) mine, bool sameAuthor)
    {
        if (mine.Charts.Count == 0 || new FileInfo(path).Length > CustomFingering.MaxFileBytes)
        {
            return null;
        }

        var text = File.ReadAllText(path, Encoding.UTF8);
        var other = LevelOf(text);
        return other.Keys == mine.Keys && other.Charts.Overlaps(mine.Charts) && (!sameAuthor || other.Author == mine.Author) ? text : null;
    }

    private static string? Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null; // 不是合法路径：当作不在黑名单里
        }
    }
}
