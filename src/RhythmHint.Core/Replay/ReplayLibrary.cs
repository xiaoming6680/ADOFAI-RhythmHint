using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RhythmHint.Core;

/// <summary>回放库里一局的概要（不读按键和判定，列表用）。</summary>
public sealed class ReplaySummary
{
    public string Path { get; set; } = string.Empty;

    public string ModVersion { get; set; } = string.Empty;

    public string LevelPath { get; set; } = string.Empty;

    public string LevelHash { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    /// <summary>显示用的标题（见 <see cref="ReplayRecording.CleanTitle"/>）。</summary>
    public string DisplayTitle => ReplayRecording.CleanTitle(Title);

    public DateTime RecordedAt { get; set; }

    public int StartFloor { get; set; }

    public double Speed { get; set; } = 1;

    /// <summary>won、died、died-overload、died-multipress、quit。</summary>
    public string Result { get; set; } = string.Empty;

    public int EndFloor { get; set; }

    public double EndT { get; set; }

    public int FloorCount { get; set; }

    /// <summary>游戏算的准确率（0–1）；中途退出时为 0。</summary>
    public double Accuracy { get; set; }

    public double SongLength { get; set; }

    /// <summary>标了「保留」，自动清理时不删。</summary>
    public bool Keep { get; set; }

    /// <summary>录制时这一关的难度，见 <see cref="ReplayRecording.Difficulty"/>。</summary>
    public string Difficulty { get; set; } = string.Empty;

    public int TufLevelId { get; set; }
    public int EstimatedTier { get; set; }
    public TufRating? Official => TufRating.Parse(TufLevelId, Difficulty);
    public int Tier => Official?.TierFor(EstimatedTier) ?? DifficultyTiers.Parse(Difficulty);

    /// <summary>属于哪一次游玩（<see cref="ReplayRecording.Session"/>）；以前的回放没有，为空。</summary>
    public string Session { get; set; } = string.Empty;

    /// <summary>是那一次游玩的第几次尝试（<see cref="ReplayRecording.Attempt"/>）；没有时为 0。</summary>
    public int Attempt { get; set; }

    /// <summary>录制时歌曲的 pitch（关卡 pitch × 倍速）。</summary>
    public double Pitch { get; set; } = 1;

    /// <summary>第一次按键的歌曲时间（秒）；没有按键时为 null。</summary>
    public double? FirstKeyT { get; set; }

    /// <summary>文件多大（字节）；没有文件时为 0。</summary>
    public long Size { get; set; }

    /// <summary>这一局实际打了多久（秒）：从第一次按键到结束，按 pitch 换成真实时间；中途暂停的时间不算。</summary>
    public double PlaySeconds => FirstKeyT is double first && EndT > first ? (EndT - first) / (Pitch > 0 ? Pitch : 1) : 0;

    /// <summary>开始录制的时刻（世界时，夏令时切换、换时区不影响先后）。</summary>
    public DateTime StartedAt => RecordedAt.ToUniversalTime();

    public bool Won => Result == "won";

    public bool Died => Result.StartsWith("died", StringComparison.Ordinal);

    /// <summary>从这一关的百分之几开始打的（0–1；从检查点开始时不是 0）。</summary>
    public double StartProgress => FloorCount > 1 ? Math.Max(0, Math.Min(1, StartFloor / (double)(FloorCount - 1))) : 0;

    /// <summary>打到了这一关的百分之几（0–1，按砖数）。</summary>
    public double Progress => FloorCount > 1 ? Math.Max(0, Math.Min(1, EndFloor / (double)(FloorCount - 1))) : 0;

    /// <summary>从内存里的一局生成概要（自动保存关着时刚才这一局没有文件，回放库照样列出它）。</summary>
    public static ReplaySummary Of(ReplayRecording recording) => new()
    {
        ModVersion = recording.ModVersion,
        LevelPath = recording.LevelPath,
        LevelHash = recording.LevelHash,
        Title = recording.Title,
        RecordedAt = recording.RecordedAt,
        StartFloor = recording.StartFloor,
        Speed = recording.Speed,
        Result = recording.Result,
        EndFloor = recording.EndFloor,
        EndT = recording.EndT,
        FloorCount = recording.FloorCount,
        Accuracy = recording.Accuracy,
        SongLength = recording.SongLength,
        Keep = recording.Keep,
        Difficulty = recording.Difficulty,
        TufLevelId = recording.TufLevelId,
        EstimatedTier = recording.EstimatedTier,
        Session = recording.Session,
        Attempt = recording.Attempt,
        Pitch = recording.Pitch,
        FirstKeyT = recording.Keys.Count > 0 ? recording.Keys[0].T : null,
    };
}

/// <summary>
/// 回放库：文档\RhythmHint\Replays 里自动保存的每一局（文件名「年月日-时分秒 曲名.json」，新的排在后面）。
/// 设置窗口的回放库、F7 找这一关最近一局都从这里读。
/// </summary>
public static class ReplayLibrary
{
    /// <summary>
    /// 文件夹改完多久以内列出的结果不当真（下次再列一遍）。文件的修改时间按系统时钟的一跳（约 1–16 毫秒）记，
    /// 刚改完的同一跳里列出来、紧接着又改一次（保存时先建临时文件、再换上），文件夹的修改时间不变，缓存会一直漏掉后一次改动。
    /// </summary>
    internal static readonly TimeSpan Racy = TimeSpan.FromSeconds(2);

    /// <summary>每个文件的概要，按它自己的修改时间缓存（见 <see cref="Summary"/>）。</summary>
    private static readonly Dictionary<string, (DateTime Written, ReplaySummary? Summary)> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>每个回放文件夹上次读出的全部概要（按文件夹的修改时间判断有没有变，见 <see cref="Runs"/>）。</summary>
    private static readonly Dictionary<string, Shelf> Shelves = new(StringComparer.OrdinalIgnoreCase);
    private static int _shelfRevision;

    /// <summary>读不了的文件、列不出的文件夹（给日志看，见 <see cref="TakeProblems"/>）。</summary>
    private static readonly List<string> Problems = new();

    /// <summary>已经报过的问题（同一个文件同一个修改时间只报一次）。</summary>
    private static readonly HashSet<string> Reported = new(StringComparer.OrdinalIgnoreCase);

    private const int MaxProblems = 200;

    /// <summary>一个文件夹上次列出的结果：文件夹的修改时间、列出时离它改完够不够久（见 <see cref="Racy"/>）、文件和读得出的概要（新的在前）。</summary>
    private sealed record Shelf(DateTime Written, bool Settled, DateTime Built, string[] Files, IReadOnlyList<ReplaySummary> Runs);

    /// <summary>
    /// 作废这个文件夹上次列出的结果，下次 <see cref="List"/> 重新列。Mod 自己保存、删除回放后调；这里的 <see cref="SetKeep"/>、<see cref="Prune"/> 自己会调。
    /// 不只靠文件夹的修改时间：FAT32、exFAT、同步盘上它不一定跟着文件的增删改变（2026-12-14 验收）。可以在后台线程调。
    /// </summary>
    public static void Invalidate(string folder)
    {
        string key;
        try
        {
            key = FolderKey(folder);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException or System.Security.SecurityException)
        {
            return; // 认不出的路径：本来就不会有它的缓存
        }

        lock (Shelves)
        {
            _shelfRevision++;
            Shelves.Remove(key);
        }
    }

    /// <summary>
    /// 列出的结果最多用这么久，到时即使文件夹的修改时间没变也重新列一遍：别的程序在 FAT32、exFAT、同步盘上增删回放时，
    /// 文件夹的修改时间不一定会变，靠它兜个底（重新列只是读一遍每个文件的修改时间，内容按文件各自的修改时间缓存）。
    /// </summary>
    internal static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(30);

    /// <summary>缓存里认文件夹用的写法：完整路径，去掉末尾的分隔符（「…\Replays」「…\Replays\」是同一个）。</summary>
    private static string FolderKey(string folder) =>
        System.IO.Path.GetFullPath(folder).TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);

    /// <summary>
    /// 取走攒下的问题（读不了、跳过的回放文件，列不出的文件夹），每条只出现一次。Core 不引用日志库，由 Mod 在主线程取出写日志；
    /// 回放库可能在后台线程读，这里是线程安全的。没有问题时不分配。
    /// </summary>
    public static IReadOnlyList<string> TakeProblems()
    {
        lock (Problems)
        {
            if (Problems.Count == 0)
            {
                return Array.Empty<string>();
            }

            var taken = Problems.ToArray();
            Problems.Clear();
            return taken;
        }
    }

    private static string ProblemKey(string path, DateTime written) => "file|" + path + "|" + written.Ticks.ToString(CultureInfo.InvariantCulture);

    private static void Report(string key, string text)
    {
        lock (Problems)
        {
            if (Reported.Add(key) && Problems.Count < MaxProblems)
            {
                Problems.Add(text);
            }
        }
    }

    public static string DefaultFolder => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "RhythmHint", "Replays");

    /// <summary>这一局存成什么文件名：录制时间加曲名，曲名去掉文件名里不能用的字符、最长 60 个字。</summary>
    public static string FileName(ReplayRecording recording)
    {
        var name = string.Join("_", recording.DisplayTitle.Split(System.IO.Path.GetInvalidFileNameChars())).Trim(); // 去掉富文本标签再取名
        if (name.Length > 60)
        {
            name = name.Substring(0, char.IsHighSurrogate(name[59]) ? 59 : 60).TrimEnd();
        }

        var stamp = recording.RecordedAt.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        return name.Length > 0 ? $"{stamp} {name}.json" : $"{stamp}.json";
    }

    /// <summary>新录的一局写入回放库，返回实际文件路径。手动和自动保存共用。</summary>
    public static string SaveRun(string folder, ReplayRecording recording)
    {
        var name = FileName(recording);
        var path = AtomicFile.WriteNumbered(folder, n => FingeringInbox.Numbered(name, n),
            stream => AtomicFile.WriteText(stream, recording.ToJson()), limit: 9999);
        Changed(path);
        return path;
    }

    /// <summary>
    /// 最近的几局，新的在前。levelPath 给了时只列这一关的（按关卡文件路径比，不分大小写）。
    /// 读不了的文件（不是回放、更新的版本写的、正在写、值的类型不对）跳过并记一次问题（<see cref="TakeProblems"/>）；
    /// 文件夹不存在、列不出时是空列表，不抛异常（设置窗口定时调用，异常漏出去窗口就打不开）。
    /// levelPath 是空串（关卡编辑器里还没保存过的新关卡）时是空列表：没有路径就认不出是哪一关，回放库里不会有它的回放。
    /// 不按关卡筛、limit 够大时直接返回上次的结果（同一个列表，调用方不要改它）。
    /// </summary>
    public static IReadOnlyList<ReplaySummary> List(string folder, int limit = 50, string? levelPath = null)
    {
        if (limit <= 0 || levelPath is { Length: 0 })
        {
            return Array.Empty<ReplaySummary>();
        }

        var runs = Runs(folder, out _);
        if (levelPath == null && limit >= runs.Count)
        {
            return runs;
        }

        var result = new List<ReplaySummary>();
        foreach (var summary in runs)
        {
            if (levelPath != null && !string.Equals(summary.LevelPath, levelPath, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            result.Add(summary);
            if (result.Count >= limit)
            {
                break;
            }
        }

        return result;
    }

    /// <summary>
    /// 文件夹里读得出的全部回放概要，按录制时间倒序，同一秒内的多次尝试也能区分。文件夹的修改时间没变（没有增删、改名）时直接用上次的结果，
    /// 连每个文件的修改时间也不再读（2026-12-14 验收：设置窗口定时列一次（原来每秒，现在每 3 秒），每次最多 1000 个文件都在主线程读修改时间；
    /// 更早 2026-12-14 用户：打开设置窗口待一会儿后会卡一下，原来每个界面事件都列文件夹、排序，攒多了垃圾回收一次停几百毫秒）。
    /// Mod 自己保存、删除、清理、改保留标记后显式作废（<see cref="Invalidate"/>），不只靠文件夹的修改时间。
    /// 别的程序在原处改写文件内容、或者在修改时间不可靠的盘上增删文件时，最晚 <see cref="MaxAge"/> 后读到。
    /// 文件夹刚改完 <see cref="Racy"/> 以内列出的结果下次再列一遍。
    /// </summary>
    private static IReadOnlyList<ReplaySummary> Runs(string folder, out bool complete)
    {
        complete = false;
        DateTime written;
        string key;
        try
        {
            if (!Directory.Exists(folder))
            {
                return Array.Empty<ReplaySummary>();
            }

            key = FolderKey(folder);
            written = Directory.GetLastWriteTimeUtc(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            Report("folder|" + folder + "|" + ex.Message, $"回放：读不了回放文件夹 {folder}（{ex.GetType().Name}：{ex.Message}），回放库先当作空的");
            return Array.Empty<ReplaySummary>();
        }

        Shelf? before;
        int revision;
        lock (Shelves)
        {
            revision = _shelfRevision;
            Shelves.TryGetValue(key, out before);
        }

        var now = DateTime.UtcNow;
        if (before != null && before.Written == written && before.Settled && now - before.Built < MaxAge)
        {
            complete = true;
            return before.Runs;
        }

        string[] files;
        try
        {
            files = Directory.GetFiles(folder, "*.json");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 列的时候文件夹刚被删掉、没有权限：当作空的，文件夹再变时重试
            Report("folder|" + folder + "|" + ex.Message, $"回放：列不出回放文件夹 {folder} 里的文件（{ex.GetType().Name}：{ex.Message}），回放库先当作空的");
            return Array.Empty<ReplaySummary>();
        }

        complete = true;
        var runs = new List<ReplaySummary>(files.Length);
        foreach (var path in files)
        {
            if (Summary(path, out var retry) is { } summary)
            {
                runs.Add(summary);
            }
            if (retry) complete = false;
        }

        runs.Sort((a, b) =>
        {
            var byTime = b.StartedAt.CompareTo(a.StartedAt);
            if (byTime != 0) return byTime;
            if (a.Attempt != b.Attempt) return b.Attempt.CompareTo(a.Attempt);
            return string.CompareOrdinal(b.Path, a.Path);
        });
        var shelf = new Shelf(written, complete && now - written > Racy, now, files, runs.AsReadOnly());
        lock (Shelves)
        {
            // 预热和列表刷新都能在后台进行。不能把保存、保留或删除之前开始读的结果重新放回缓存。
            if (revision == _shelfRevision) Shelves[key] = shelf;
            else complete = false;
        }

        Forget(before, files);
        return shelf.Runs;
    }

    /// <summary>上次列出、这次已经不在的文件，从每个文件的缓存里去掉（删掉的回放不一直占着内存）。</summary>
    private static void Forget(Shelf? before, string[] files)
    {
        if (before == null || before.Files.Length == 0)
        {
            return;
        }

        var now = new HashSet<string>(files, StringComparer.OrdinalIgnoreCase);
        lock (Cache)
        {
            foreach (var path in before.Files)
            {
                if (!now.Contains(path))
                {
                    Cache.Remove(path);
                }
            }
        }
    }

    /// <summary>
    /// 预热：读一遍回放库的概要，再用一份很小的回放把 Newtonsoft 的类型信息建好。第一次反序列化回放在游戏里要上秒
    /// （2026-12-09 日志：第一次在 F8 回放页点观看，那一帧用了 2.7 秒）。可以在后台线程调。
    /// </summary>
    public static void Warm(string folder)
    {
        List(folder, 60);
        ReplayRecording.FromJson(WarmSample);
    }

    private const string WarmSample = "{\"format\":\"rhythmhint-replay\",\"schemaVersion\":1,\"recordedAt\":\"2026-01-01T00:00:00\","
        + "\"keys\":[{\"t\":0,\"down\":true,\"key\":0,\"label\":\"\"}],\"hits\":[{\"floor\":0,\"t\":0,\"ms\":0,\"margin\":\"\",\"advanced\":false,\"keyIndex\":0}]}";

    /// <summary>这一关最近一局（没有时 null）。</summary>
    public static ReplaySummary? Latest(string folder, string levelPath) => List(folder, 1, levelPath).FirstOrDefault();

    private static readonly object KeepChanges = new();
    private static int _keepRevision;

    /// <summary>
    /// 标上或取消「保留」：仅改文件里的 keep 字段，保留原始按键和未来版本增加的字段。
    /// 读写失败、不是回放文件时返回 false，文件保持原样。
    /// </summary>
    public static bool SetKeep(string path, bool keep)
    {
        try
        {
            var text = File.ReadAllText(path);
            var recording = ReplayRecording.FromJson(text);
            if (recording.Keep == keep)
            {
                return true;
            }

            // 播放时会剔除暂停键、补齐松键判定，不把这些兼容处理写回原始记录。
            using var reader = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None };
            var data = JObject.Load(reader);
            data.Property("keep")?.Remove();
            data.AddFirst(new JProperty("keep", keep)); // 概要只读到 keys 前
            var updated = data.ToString(Formatting.None);
            lock (KeepChanges)
            {
                if (!File.Exists(path)) return false;
                AtomicFile.WriteAllText(path, updated);
                Changed(path);
                _keepRevision++;
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            return false;
        }
    }

    /// <summary>
    /// 这个文件刚被回放库自己改写：丢掉它的概要（修改时间按 2 秒记的盘上，2 秒内改写一次修改时间可能不变）、作废它所在文件夹的结果。
    /// </summary>
    private static void Changed(string path)
    {
        lock (Cache)
        {
            Cache.Remove(path);
        }

        if (System.IO.Path.GetDirectoryName(path) is { Length: > 0 } folder)
        {
            Invalidate(folder);
        }
    }

    /// <summary>
    /// 为了不截断一次游玩而多留的回放，一关最多占这么多（字节，200 MB，约几千局）。超过时旧的那一次只按局数留；
    /// 最近一次游玩和标了保留的不受它限制。
    /// </summary>
    internal const long LevelBudget = 200L * 1024 * 1024;

    /// <summary>
    /// 自动清理：这一关只留最近 <paramref name="keepPerLevel"/> 局（标了保留的另算、不删），更早的删掉，返回删了几个。
    /// 一次游玩（<see cref="ReplaySession"/>）不从中间截断：留下的局所在的那一次整组留下，标了保留的局所在的那一次也整组留下
    /// （2026-12-16 用户：死亡次数多时完整记录不能被截断）。更早的整组删掉，所以多留的最多是一次游玩，再用 <paramref name="budget"/> 封顶。
    /// keepPerLevel ≤ 0 时不删（默认，见设置 ReplaysPerLevel）。删不掉的（被占用、没有权限）跳过，下次保存时再删。
    /// </summary>
    /// <param name="spare">这些文件先不删（正在整段观看的那一次，后面的还没读），下次保存时再清理。</param>
    public static int Prune(string folder, string levelPath, int keepPerLevel, long budget = LevelBudget, ICollection<string>? spare = null)
    {
        if (keepPerLevel <= 0 || levelPath.Length == 0)
        {
            return 0;
        }

        int revision;
        lock (KeepChanges) revision = _keepRevision;
        var all = Runs(folder, out var complete);
        // 被占用的那一局可能保护整次游玩。本轮可以展示其余局，但不能凭不完整的列表删文件。
        if (!complete) return 0;
        var outdated = Outdated(all, levelPath, keepPerLevel, budget);
        // 同步软件可能保留时间戳。只在实际清理前重读候选文件的头部，整批核对完才能开始删除。
        foreach (var run in outdated)
        {
            var current = Summary(run.Path, out _, refresh: true);
            if (current == null || current.Keep || current.LevelPath != run.LevelPath ||
                current.Session != run.Session || current.Attempt != run.Attempt ||
                current.RecordedAt != run.RecordedAt || current.Size != run.Size)
            {
                Invalidate(folder);
                return 0;
            }
        }
        var deleted = 0;
        foreach (var run in outdated)
        {
            if (spare != null && spare.Contains(run.Path))
            {
                continue;
            }

            try
            {
                lock (KeepChanges)
                {
                    if (revision != _keepRevision) break;
                    File.Delete(run.Path);
                    deleted++;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 删不掉的留着，下次保存这一关时再试
            }
        }

        if (deleted > 0)
        {
            Invalidate(folder); // 不只靠文件夹的修改时间（见 Invalidate）
        }

        return deleted;
    }

    /// <summary>该清理掉的局（见 <see cref="Prune"/>）。all 是整个回放库：旧回放归组要看别的关卡有没有夹在中间。</summary>
    internal static List<ReplaySummary> Outdated(IReadOnlyList<ReplaySummary> all, string levelPath, int keepPerLevel, long budget)
    {
        var runs = all.Where(r => string.Equals(r.LevelPath, levelPath, StringComparison.OrdinalIgnoreCase)).OrderByDescending(r => r.StartedAt).ToList();
        var recent = new HashSet<ReplaySummary>(runs.Where(r => !r.Keep).Take(keepPerLevel));
        if (runs.All(r => r.Keep || recent.Contains(r)))
        {
            return new List<ReplaySummary>(); // 还没到上限：不用归组
        }

        // 详情面板把同一局的副本合并展示。任一副本的保留标记都要保护同一关的整次游玩。
        var keptSessions = new HashSet<string>(runs.Where(r => r.Keep && r.Session.Length > 0).Select(r => r.Session));
        var sessions = ReplaySessions.Group(all).Where(s => ReplaySessions.SameLevel(s.Attempts[0], runs[0])).OrderByDescending(s => s.Attempts[s.Attempts.Count - 1].StartedAt).ToList();
        var stay = new HashSet<ReplaySummary>(recent);
        var size = 0L;
        for (var i = 0; i < sessions.Count; i++)
        {
            var attempts = sessions[i].Attempts;
            var whole = attempts.Sum(a => a.Size);
            if (attempts.Any(a => a.Keep) || (attempts.Any(recent.Contains) && (i == 0 || size + whole <= budget)))
            {
                stay.UnionWith(attempts);
            }

            size += attempts.Where(stay.Contains).Sum(a => a.Size);
        }

        return runs.Where(r => !r.Keep && !keptSessions.Contains(r.Session) && !stay.Contains(r)).ToList();
    }

    /// <summary>读一局的全部内容（播放用）。</summary>
    public static ReplayRecording Load(string path) => ReplayRecording.FromJson(File.ReadAllText(path));

    /// <summary>
    /// 读一个文件的概要；不是回放文件、读不了时 null，并记一次问题（同一个文件同一个修改时间只记一次，见 <see cref="TakeProblems"/>）。
    /// 按文件修改时间缓存，列表反复刷新不重读。
    /// </summary>
    public static ReplaySummary? Summary(string path) => Summary(path, out _);

    private static ReplaySummary? Summary(string path, out bool retry, bool refresh = false)
    {
        retry = false;
        DateTime written;
        try
        {
            written = File.GetLastWriteTimeUtc(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            retry = true;
            Report("file|" + path + "|" + ex.Message, $"回放：读不了 {path} 的修改时间（{ex.GetType().Name}：{ex.Message}），已跳过");
            return null;
        }

        lock (Cache)
        {
            if (!refresh && Cache.TryGetValue(path, out var cached) && cached.Written == written)
            {
                return cached.Summary;
            }
        }

        ReplaySummary? summary;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096);
            if (!EndsWithBrace(stream))
            {
                throw new InvalidDataException("文件不完整");
            }

            using var reader = new JsonTextReader(new StreamReader(stream));
            summary = ReadSummary(reader);
            if (summary != null)
            {
                summary.Size = stream.Length;
            }

            if (summary == null)
            {
                Report(ProblemKey(path, written), $"回放：{path} 不是回放文件，或是更新版本的 Mod 写的，已跳过");
            }
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            retry = true;
            return null; // 列出来以后刚被删掉
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 短暂占用不改变文件时间，不能把这次失败缓存成永久缺失。
            retry = true;
            Report(ProblemKey(path, written), $"回放：暂时读不了 {path}（{ex.Message}），稍后重试");
            return null;
        }
        // 值的类型不对、数字超出范围（Convert 抛 OverflowException、InvalidCastException、FormatException）原来没接，一个坏文件就让设置窗口打不开（2026-12-14 验收）
        catch (Exception ex) when (ex is JsonException or InvalidDataException
            or FormatException or OverflowException or InvalidCastException)
        {
            summary = null;
            Report(ProblemKey(path, written), $"回放：读不了 {path}（{ex.GetType().Name}：{ex.Message}），已跳过");
        }

        if (summary != null)
        {
            summary.Path = path;
        }

        lock (Cache)
        {
            Cache[path] = (written, summary);
        }

        return summary;
    }

    /// <summary>文件结尾是不是右花括号（后面可以有空白）：列概要时不读到底，写到一半断掉的文件靠它认出来。看完回到开头。</summary>
    private static bool EndsWithBrace(Stream stream)
    {
        var tail = new byte[Math.Min(64, stream.Length)];
        stream.Seek(-tail.Length, SeekOrigin.End);
        var read = 0;
        while (read < tail.Length)
        {
            var n = stream.Read(tail, read, tail.Length - read);
            if (n == 0)
            {
                break;
            }

            read += n;
        }

        stream.Seek(0, SeekOrigin.Begin);
        for (var i = read - 1; i >= 0; i--)
        {
            if (tail[i] is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n'))
            {
                return tail[i] == (byte)'}';
            }
        }

        return false;
    }

    /// <summary>跳过按键数组，顺便取第一个按键的时间。stop 为真时取到就不再往下读（后面没有要用的值）。</summary>
    private static double? FirstKeyTime(JsonReader reader, bool stop)
    {
        double? first = null;
        var depth = reader.Depth;
        while (reader.Read() && depth < reader.Depth)
        {
            if (first == null && reader.TokenType == JsonToken.PropertyName && (string?)reader.Value == "t" && reader.Read()
                && reader.TokenType is JsonToken.Float or JsonToken.Integer)
            {
                first = Convert.ToDouble(reader.Value, CultureInfo.InvariantCulture);
                if (stop)
                {
                    break;
                }
            }
        }

        return first;
    }

    /// <summary>
    /// 只读最外层的单个值和第一个按键的时间。格式不对、版本更新时 null（同 <see cref="ReplayRecording.FromJson"/>）。
    /// 按键、判定两个数组占了文件的绝大部分，都写在最后：前面该有的都读到了，读到按键就停（2026-12-16：一次游玩可能有上百局，
    /// 原来每个文件都从头解析到尾，第一次打开回放库要把整个文件夹读一遍）。按键写在前面的文件照旧读到底。
    /// </summary>
    internal static ReplaySummary? ReadSummary(JsonReader reader)
    {
        reader.DateParseHandling = DateParseHandling.None;
        if (!reader.Read() || reader.TokenType != JsonToken.StartObject)
        {
            return null;
        }

        var s = new ReplaySummary();
        string? format = null;
        var schema = 0;
        var known = 0; // 列表一定要用的几个值读到了几个
        while (reader.Read() && reader.TokenType == JsonToken.PropertyName)
        {
            var name = (string)reader.Value!;
            if (!reader.Read())
            {
                return null;
            }

            if (name == "keys" && reader.TokenType == JsonToken.StartArray)
            {
                s.FirstKeyT = FirstKeyTime(reader, known == 4);
                if (known == 4)
                {
                    break;
                }

                continue;
            }

            if (reader.TokenType is JsonToken.StartArray or JsonToken.StartObject)
            {
                reader.Skip();
                continue;
            }

            var value = reader.Value;
            switch (name)
            {
                case "format": format = value as string; known++; break;
                case "schemaVersion": schema = Convert.ToInt32(value, CultureInfo.InvariantCulture); break;
                case "modVersion": s.ModVersion = value as string ?? string.Empty; break;
                case "levelPath": s.LevelPath = value as string ?? string.Empty; break;
                case "levelHash": s.LevelHash = value as string ?? string.Empty; break;
                case "title": s.Title = value as string ?? string.Empty; break;
                case "recordedAt": s.RecordedAt = DateTime.Parse(Convert.ToString(value, CultureInfo.InvariantCulture)!, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind); known++; break;
                case "startFloor": s.StartFloor = Convert.ToInt32(value, CultureInfo.InvariantCulture); break;
                case "speed": s.Speed = Convert.ToDouble(value, CultureInfo.InvariantCulture); break;
                case "pitch": s.Pitch = Convert.ToDouble(value, CultureInfo.InvariantCulture); break;
                case "result": s.Result = value as string ?? string.Empty; known++; break;
                case "endFloor": s.EndFloor = Convert.ToInt32(value, CultureInfo.InvariantCulture); break;
                case "endT": s.EndT = Convert.ToDouble(value, CultureInfo.InvariantCulture); break;
                case "floorCount": s.FloorCount = Convert.ToInt32(value, CultureInfo.InvariantCulture); known++; break;
                case "accuracy": s.Accuracy = Convert.ToDouble(value, CultureInfo.InvariantCulture); break;
                case "songLength": s.SongLength = Convert.ToDouble(value, CultureInfo.InvariantCulture); break;
                case "keep": s.Keep = Convert.ToBoolean(value, CultureInfo.InvariantCulture); break;
                case "difficulty": s.Difficulty = value as string ?? string.Empty; break;
                case "tufLevelId": s.TufLevelId = Convert.ToInt32(value, CultureInfo.InvariantCulture); break;
                case "estimatedTier": s.EstimatedTier = Convert.ToInt32(value, CultureInfo.InvariantCulture); break;
                case "session": s.Session = value as string ?? string.Empty; break;
                case "attempt": s.Attempt = Convert.ToInt32(value, CultureInfo.InvariantCulture); break;
                default: break; // 以后加的字段
            }
        }

        return format == ReplayRecording.FormatName && schema is >= 1 and <= ReplayRecording.CurrentSchema
            && ReplayRecording.Finite(s.Speed) && ReplayRecording.Finite(s.Pitch) && ReplayRecording.Finite(s.EndT)
            && ReplayRecording.Finite(s.SongLength) && ReplayRecording.Finite(s.Accuracy)
            && (!s.FirstKeyT.HasValue || ReplayRecording.Finite(s.FirstKeyT.Value)) ? s : null;
    }
}
