using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RhythmHint.Core;
using UnityEngine;
using UnityEngine.Networking;

namespace RhythmHint;

/// <summary>曲库里的一关：关卡文件、所在文件夹、从文件里读出的信息、修改时间和大小。</summary>
internal sealed partial class LibraryLevel : LevelCover
{
    public LibraryLevel(string path, LevelHeader header, DateTime modified, long size)
        : base(path, header.PreviewImage, header.Song + header.Artist,
            LevelHeader.PathPoints(header.Angles.Count > CoverTiles ? header.Angles.Take(CoverTiles).ToList() : header.Angles))
    {
        Header = header;
        Modified = modified;
        Size = size;
        SongKey = CustomFingering.SongKey(header.Song, header.Artist);
        PrepareSearch();
    }

    public LevelHeader Header { get; }

    public DateTime Modified { get; }

    /// <summary>关卡文件的大小（字节），和 <see cref="Modified"/> 一起判断文件改过没有。</summary>
    public long Size { get; }

    /// <summary>曲师和曲名的比较用写法（和手序文件的 SongKey 一样），找这一关的手序文件用。</summary>
    public string SongKey { get; }
}

/// <summary>曲库和游戏内直接打开的关卡共用封面加载、取色和贴图回收。直开时不需要扫描曲库。</summary>
internal class LevelCover
{
    public const int CoverTiles = 160;

    public LevelCover(string path, string previewImage, string name, IReadOnlyList<(float X, float Y)> points)
    {
        Path = path;
        Folder = System.IO.Path.GetDirectoryName(path) ?? string.Empty;
        PreviewImage = previewImage;
        Points = points;
        Hue = LevelLibrary.NameHue(name);
    }

    public string Path { get; }
    public string Folder { get; }
    public string PreviewImage { get; }

    /// <summary>试听图裁成正方形（主线程按需读）；没有、读不出时为 null。</summary>
    public Texture? Cover { get; set; }

    /// <summary>试听图左上、右上、左下、右下四块的颜色（曲库、编辑页背景的柔光用）；没有试听图、还没读时为 null。</summary>
    public Color[]? Palette { get; set; }

    /// <summary>封面上的轨道（前 160 块砖的位置，单位一格），没有试听图时画。</summary>
    public IReadOnlyList<(float X, float Y)> Points { get; }

    public IReadOnlyList<(float X, float Y)>? FallbackPoints => CoverTried || PreviewImage.Length == 0 ? Points : null;

    /// <summary>试听图读过了（不管成没成）。</summary>
    public bool CoverTried { get; set; }

    /// <summary>封面的主色（试听图的平均色，没有试听图时按曲名算一个）。</summary>
    public Color Hue { get; set; }
}

/// <summary>
/// 一关的估算难度（TUF 档位 1–60，0 为未估算）、时长（秒，0 为不知道）和按键数（0 为不知道）。
/// 曲库里只读关卡文件头，算不出这些：从回放（录制时记下的估算难度和歌曲长度）和在游戏里载入过时记下的（见 <see cref="LevelLibrary.Remember"/>）来。
/// </summary>
internal readonly record struct LevelStats(int Tier, double Seconds, int Hits)
{
    /// <summary>
    /// 读得出、但没有要按的砖（只有装饰、镜头事件的「仅背景」关卡，2026-12-14 用户反馈「估算全部难度」每次都算不出同一首）时，
    /// 记下估算那一刻关卡文件的修改时间和大小：不再算作未估算、不算读不出；文件改过（时间或大小不同）就作废、重新估算。其余情况为 null。
    /// </summary>
    public LevelFileStamp? NoHits { get; init; }

    /// <summary>用当前模型估算或从当前游戏读到的谱面版本。旧记录、回放摘要没有此项。</summary>
    public LevelFileStamp? Rated { get; init; }

    /// <summary>本地核对用摘要。评级时效独立于本地估算，过期或关闭联网时不能留下旧的官方档位。</summary>
    public string? TufKey { get; init; }
    public bool BeyondTufLimit { get; init; }

    public bool Current(LibraryLevel level) => (Rated ?? NoHits)?.Matches(level) == true;
    public bool Current(LevelFileStamp stamp) => (Rated ?? NoHits) == stamp;
}

/// <summary>关卡文件的修改时间（UTC 刻度）和大小，判断文件改过没有用。</summary>
internal readonly record struct LevelFileStamp(long ModifiedTicks, long Size)
{
    public static LevelFileStamp Of(FileInfo file) => new(file.LastWriteTimeUtc.Ticks, file.Length);

    public bool Matches(LibraryLevel level) => level.Modified.Ticks == ModifiedTicks && level.Size == Size;
}

/// <summary>
/// 曲库：自制关卡在哪里（同游戏自制关卡选关界面，scnCLS.GetLibraryItemDirs）——文档\A Dance of Fire and Ice\Worlds 下的每个文件夹，
/// 以及 Steam 创意工坊订阅的关卡（游戏目录旁的 steamapps\workshop\content\977950）。每个文件夹里用哪个 .adofai 同游戏（LevelHeader.LevelFile）。
/// 在后台线程读（关卡文件可能几十 MB），读过的按路径和修改时间记住，再打开曲库只读改过的。
/// </summary>
internal sealed class LevelLibrary
{
    /// <summary>A Dance of Fire and Ice 的 Steam 应用编号（创意工坊文件夹名）。</summary>
    private const string SteamAppId = "977950";

    /// <summary>记下的关卡数据（估算难度、时长、按键数）存在哪：编辑进度文件夹里，一行一关。</summary>
    private static string StatsFile => System.IO.Path.Combine(EditSession.ProgressFolder, "level-stats.tsv");

    private Dictionary<string, LibraryLevel> _known = new(StringComparer.OrdinalIgnoreCase);
    private ConcurrentDictionary<string, LevelStats> _stats = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _scanStop;
    private CancellationTokenSource? _primeStop;
    private sealed record RatingIndex(Dictionary<string, LevelFileStamp> Files, Dictionary<string, int> Recent);
    private Task<(List<LibraryLevel> Levels, Dictionary<string, LibraryLevel> Index, RatingIndex Ratings)>? _scan;
    private Task<RatingIndex>? _prime;
    private RatingIndex? _ratings;
    private bool _includeReplaysPending;
    private bool _statsWritable;
    private float _flushAt;
    private bool _refreshPending;
    private Task<ConcurrentDictionary<string, LevelStats>>? _statsLoad;
    private int _writing;
    private int _writeFailed;
    private bool _statsReady;        // 这一次读的结果已经换上
    private bool _statsPending;      // 读完之前记下了新的：读完合并后再写文件（先写会盖掉文件里别的关卡）

    public IReadOnlyList<LibraryLevel> Levels { get; private set; } = Array.Empty<LibraryLevel>();
    internal IReadOnlyDictionary<string, LevelFileStamp>? RatingFiles => _ratings?.Files;

    internal long Priority(string path, LevelFileStamp stamp) =>
        _ratings != null && _ratings.Recent.TryGetValue(path, out var index) ? long.MaxValue - index : stamp.ModifiedTicks;

    public bool Scanning => _scan != null;

    public bool StatsReady => _statsReady;

    public int StatsRevision { get; private set; }

    /// <summary>扫描出错时的说明（只记最近一次）；没出错为空。</summary>
    public string Error { get; private set; } = string.Empty;

    /// <summary>Mod 启动只列路径、大小和修改时间。已核对的谱不用重读，也不载入封面、音频或所有回放。</summary>
    internal void PrimeRatings()
    {
        if (_prime != null || _scan != null) return;
        var roots = Roots();
        var history = EditSession.RecentFile;
        _primeStop = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var stop = _primeStop.Token;
        _prime = Task.Run(() => IncludeRecent(Discover(roots, stop), history), stop);
        if (!_statsReady) LoadStatistics(includeReplays: false);
    }

    /// <summary>正在扫描时把后来的目录变更合并成一次刷新，旧结果不覆盖新选择。</summary>
    public void Refresh()
    {
        if (_scan != null)
        {
            _refreshPending = true;
            _scanStop?.Cancel();
            return;
        }

        _primeStop?.Cancel();
        var roots = Roots();
        // 索引发布后不再改动。后台复用未变化的封面，主线程只交换引用。
        var known = _known;
        var history = EditSession.RecentFile;
        _scanStop = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var stop = _scanStop.Token;
        _scan = Task.Run(() =>
        {
            var files = Discover(roots, stop);
            var levels = Scan(files, known, stop).OrderBy(l => l.Header.Artist, StringComparer.OrdinalIgnoreCase)
                .ThenBy(l => l.Header.Song, StringComparer.OrdinalIgnoreCase).ToList();
            stop.ThrowIfCancellationRequested();
            return (levels, levels.ToDictionary(l => l.Path, StringComparer.OrdinalIgnoreCase), IncludeRecent(files, history));
        }, stop);
        LoadStatistics(includeReplays: true);
    }

    private void LoadStatistics(bool includeReplays)
    {
        if (_statsLoad == null || _statsReady)
        {
            // 每次打开曲库重读一遍：刚打完的一局有了新回放
            // 回放一局一个文件，读概要要逐个打开：和扫关卡一样放后台线程
            var replays = includeReplays ? ReplayRecorder.ReplayFolder : null;
            var file = StatsFile;
#if RHYTHMHINT_DEV
            file = AutoShot.HistoryInput(file);
#endif
            // 文件由当前 Mod 独占维护。首次读取成功后只补新回放，避免反复读取整库。
            var current = _statsWritable ? _stats : null;
            _statsReady = false;
            _statsLoad = Task.Run(() => LoadStats(replays, file, current));
        }
        else if (includeReplays) _includeReplaysPending = true;
    }

    /// <summary>每帧调用：后台扫完了就换上新列表。返回列表这一帧变了没有。</summary>
    public bool Poll()
    {
        PollStats(); // 难度、时长每帧现查（StatsOf），换上了也不用重排列表
        if (_statsReady && _includeReplaysPending)
        {
            _includeReplaysPending = false;
            LoadStatistics(includeReplays: true);
        }
        if (Interlocked.Exchange(ref _writeFailed, 0) != 0)
        {
            _statsPending = true;
            _flushAt = Time.unscaledTime + 30;
        }
        if (_statsPending && Time.unscaledTime >= _flushAt && Volatile.Read(ref _writing) == 0) FlushStats();
        if (_prime is { IsCompleted: true } taskFiles)
        {
            _prime = null;
            var superseded = _primeStop?.IsCancellationRequested == true;
            _primeStop?.Dispose();
            _primeStop = null;
            if (taskFiles.IsFaulted)
                Main.Mod.Logger.Warning($"曲库：无法检查本地评级：{taskFiles.Exception?.GetBaseException().Message}");
            else if (!superseded && _scan == null && !taskFiles.IsCanceled)
            {
                _ratings = taskFiles.Result;
                StatsRevision++;
            }
        }
        if (_scan == null || !_scan.IsCompleted)
        {
            return false;
        }

        var task = _scan;
        _scan = null;
        _scanStop?.Dispose();
        _scanStop = null;
        if (_refreshPending)
        {
            _refreshPending = false;
            _ = task.Exception;
            Refresh();
            return false;
        }
        if (task.IsFaulted)
        {
            Error = task.Exception?.GetBaseException().Message ?? string.Empty;
            Main.Mod.Logger.Warning($"手序编辑器：扫描曲库失败：{Error}");
            return false;
        }

        if (task.IsCanceled) return false;
        _known = task.Result.Index;
        Levels = task.Result.Levels;
        _ratings = task.Result.Ratings;
        Error = string.Empty;
        StatsRevision++;
        Main.Mod.Logger.Log($"手序编辑器：曲库列出 {Levels.Count} 个自制关卡");
        return true;
    }

    // Windows 下游戏、回放、手填文件夹和 Directory.GetFiles 可能给出三种斜杠组合。
    // 只归一化分隔符，不在每帧渲染列表时解析相对路径或访问磁盘。
    private static string PathKey(string path) => System.IO.Path.DirectorySeparatorChar == '\\'
        ? path.Replace('/', '\\') : path;

    /// <summary>按路径找（最近编辑里记的路径）。</summary>
    public LibraryLevel? Find(string path) => _known.TryGetValue(PathKey(path), out var level) ? level : null;

    /// <summary>这一关的估算难度、时长、按键数（没有记录时三项都是 0）。</summary>
    public LevelStats StatsOf(string path) => _stats.TryGetValue(PathKey(path), out var stats) ? stats : default;

    internal LevelFileStamp? Stamp(string path) => RatingFiles != null &&
        RatingFiles.TryGetValue(PathKey(path), out var stamp) ? stamp : null;

    internal bool Current(string path, LevelStats stats) => Stamp(path) is { } stamp && stats.Current(stamp);

    /// <summary>这一关估算过、没有要按的砖，且关卡文件之后没有改过（曲库还没扫到这一关时为 false）。</summary>
    public bool NoHits(string path) =>
        StatsOf(path).NoHits is { } stamp && Stamp(path) == stamp;

    /// <summary>
    /// 记下现在所在关卡的数据（编辑器打开时在关卡里、或从曲库载入了这一关）：下次在曲库里不在这一关时也能显示估算难度、时长和按键数。
    /// 和记过的一样时不写文件；写不进去（权限、磁盘满）只记日志，曲库照常用内存里的。
    /// </summary>
    public void Remember(string path, LevelStats stats, bool batch = false)
    {
        if (path.Length == 0 || (stats.NoHits == null && stats.Tier <= 0 && stats.Seconds <= 0 && stats.Hits <= 0))
        {
            return;
        }

        path = PathKey(path);
        if (_stats.TryGetValue(path, out var old) && old == stats)
        {
            return;
        }

        _stats[path] = stats;
        StatsRevision++;
        if (!_statsPending) _flushAt = Time.unscaledTime + 1;
        _statsPending = true;
        if (!batch && Volatile.Read(ref _writing) == 0) FlushStats();
    }

    internal void StopScanning() => _lifetime.Cancel();

    internal void FlushStats()
    {
        if (_statsPending && _statsWritable)
        {
            WriteStats();
        }
    }

    /// <summary>没有要按的砖的关卡在 level-stats.tsv 里那一行的第 5 列。</summary>
    private const string NoHitsMark = "nohits";
    private const string RatingMark = "sequence-1"; // 更换估算模型时一起更新。四列的旧数据仍可读。
    private static readonly string LargeMark = RatingMark + ":over-" + TufChart.MaxTiles.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// 把记下的关卡数据写进文件（先写临时文件再换上）。一行一关：档位、时长、按键数、关卡路径，Tab 分隔。
    /// 在路径后面加三列：模型标记（没有要按的砖用 nohits）、修改时间刻度、文件大小。只往后加列、前四列不变：
    /// 旧版 Mod 只认正好四列的行，多出列的行整行跳过、不报错（旧版里这一关显示为未估算）。
    /// </summary>
    private void WriteStats()
    {
        _statsPending = false;
        var path = StatsFile;
        var stats = _stats;
        Interlocked.Increment(ref _writing);
        BackgroundWork.Run(() =>
        {
            try { WriteStatsFile(path, stats); }
            finally { Interlocked.Decrement(ref _writing); }
        });
    }

    // 后台流式枚举。写入过程中新增或改变的行会再次置 _statsPending，下一次写盘一定包含它们。
    private void WriteStatsFile(string path, ConcurrentDictionary<string, LevelStats> stats)
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            var lines = stats.Select(kv =>
            {
                var line = string.Join("\t",
                    kv.Value.Tier.ToString(CultureInfo.InvariantCulture),
                    kv.Value.Seconds.ToString("0.###", CultureInfo.InvariantCulture),
                    kv.Value.Hits.ToString(CultureInfo.InvariantCulture),
                    kv.Key);
                var tag = kv.Value.NoHits != null ? NoHitsMark : RatingMark;
                if (kv.Value.Rated != null && kv.Value.TufKey != null) tag += ":" + kv.Value.TufKey;
                else if (kv.Value.Rated != null && kv.Value.BeyondTufLimit) tag = LargeMark;
                return (kv.Value.NoHits ?? kv.Value.Rated) is { } stamp
                    ? string.Join("\t", line, tag, stamp.ModifiedTicks.ToString(CultureInfo.InvariantCulture), stamp.Size.ToString(CultureInfo.InvariantCulture))
                    : line;
            });
            AtomicFile.WriteAllLines(path, lines);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Interlocked.Exchange(ref _writeFailed, 1);
            BackgroundWork.Warn($"手序编辑器：记不下关卡数据：{ex.Message}");
        }
    }

    /// <summary>后台读完了记下的关卡数据和回放就换上。</summary>
    private void PollStats()
    {
        if (_statsReady || _statsLoad == null || !_statsLoad.IsCompleted)
        {
            return;
        }

        var task = _statsLoad;
        _statsLoad = null;
        _statsReady = true;
        _statsWritable = !task.IsFaulted;
        StatsRevision++;
        if (task.IsFaulted)
        {
            // 读不出来时不写文件（免得用不全的内容盖掉原来的）
            Main.Mod.Logger.Warning($"手序编辑器：读关卡数据失败：{task.Exception?.GetBaseException().Message}");
            return;
        }

        if (_stats != task.Result)
        {
            // 只合并首次读盘期间刚打过的关卡，绝不在主线程复制全部历史。
            foreach (var kv in _stats) task.Result[kv.Key] = kv.Value;
            _stats = task.Result;
        }

        if (_statsPending)
        {
            WriteStats();
        }

    }

    /// <summary>
    /// 后台线程：先用回放（每关最近一局记下的估算难度和歌曲长度），再用记下的文件（游戏里载入过时算的，更准）盖上去。
    /// 读不了的文件、认不出的行跳过。
    /// </summary>
    private static ConcurrentDictionary<string, LevelStats> LoadStats(string? replayFolder, string statsFile,
        ConcurrentDictionary<string, LevelStats>? current)
    {
        var stats = current ?? new ConcurrentDictionary<string, LevelStats>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (replayFolder != null)
            {
                foreach (var run in ReplayLibrary.List(replayFolder, 1000)) // 新的在前：每关只取最近一局
                {
                    var path = PathKey(run.LevelPath);
                    if (path.Length > 0 && !stats.ContainsKey(path) && (run.Tier > 0 || run.SongLength > 0))
                    {
                        stats.TryAdd(path, new LevelStats(run.Official == null ? run.Tier : run.EstimatedTier, run.SongLength, 0));
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 回放文件夹读不了：只用记下的
        }

        if (current != null) return current;
        try
        {
            foreach (var line in File.ReadLines(statsFile))
            {
                var parts = line.Split('\t');
                if (parts.Length >= 4) parts[3] = PathKey(parts[3]);
                if ((parts.Length == 4 || (parts.Length == 7 && parts[4].StartsWith("sequence-", StringComparison.Ordinal)))
                    && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var tier)
                    && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
                    && int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var hits)
                    && parts[3].Length > 0)
                {
                    var old = stats.TryGetValue(parts[3], out var o) ? o : default;
                    LevelFileStamp? rated = null;
                    var tag = parts.Length == 7 ? parts[4] : "";
                    var key = tag.StartsWith(RatingMark + ":", StringComparison.Ordinal) && tag.Length == RatingMark.Length + 45
                        ? tag.Substring(RatingMark.Length + 1) : null;
                    if (tier is > 0 and <= 60 && parts.Length == 7 && (tag == RatingMark || tag == LargeMark || key != null)
                        && long.TryParse(parts[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out var modified)
                        && long.TryParse(parts[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out var bytes))
                        rated = new LevelFileStamp(modified, bytes);
                    stats[parts[3]] = new LevelStats(tier is > 0 and <= 60 ? tier : old.Tier,
                        seconds > 0 && !double.IsInfinity(seconds) ? seconds : old.Seconds, Math.Max(0, hits))
                    {
                        Rated = rated,
                        TufKey = rated != null ? key : null,
                        BeyondTufLimit = rated != null && tag == LargeMark,
                    };
                }
                else if (parts.Length == 7
                    && parts[3].Length > 0
                    && parts[4] == NoHitsMark
                    && long.TryParse(parts[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out var ticks)
                    && long.TryParse(parts[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out var size))
                {
                    stats[parts[3]] = new LevelStats(0, 0, 0) { NoHits = new LevelFileStamp(ticks, size) };
                }
            }
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // 首次运行。其他读盘失败交由 PollStats 处理，避免用不完整的列表覆盖玩家数据。
        }

        return stats;
    }

    private const int MaxCovers = 64;
    private static readonly LinkedList<LevelCover> CoverUse = new();   // 有封面贴图的关卡，最近用的在前

    private LevelCover? _selectedCover;
    private LevelCover? _reading;
    private Task<string?>? _file;
    private UnityWebRequest? _request;

    // 只允许一张原图在途。滚轮跨过多首时下一次直接读当前选中项，不堆积文件和解码任务。
    public void TickCover(LevelCover? selected, float selectedFor)
    {
        // 图片可能还在同步或暂时被占用。一次选中只试一次，离开后重选（含关掉再按 F9）才重试。
        if (_selectedCover != selected)
        {
            _selectedCover = selected;
            if (selected != null && selected.Cover == null && selected.PreviewImage.Length > 0)
                selected.CoverTried = false;
        }

        if (_reading != null)
        {
            if (_file != null && _file.IsCompleted)
            {
                var file = _file;
                _file = null;
                if (file.Status != TaskStatus.RanToCompletion || file.Result == null)
                {
                    _reading.CoverTried = true;
                    _reading = null;
                }
                else if (_reading != selected) _reading = null;
                else
                {
                    // GetTexture 在 Unity 工作线程解码 JPEG / PNG，主线程不用再解原图。
                    try
                    {
                        _request = UnityWebRequestTexture.GetTexture(file.Result);
                        _request.SendWebRequest();
                    }
                    catch (Exception ex) when (ex is UnityException or ArgumentException or InvalidOperationException)
                    {
                        _reading.CoverTried = true;
                        _reading = null;
                        _request?.Dispose();
                        _request = null;
                    }
                }
            }

            if (_request != null && _request.isDone)
            {
                var request = _request;
                var level = _reading!;
                _request = null;
                _reading = null;
                level.CoverTried = true;
                try
                {
                    if (request.result == UnityWebRequest.Result.Success)
                        Build(level, DownloadHandlerTexture.GetContent(request));
                }
                catch (Exception ex) when (ex is UnityException or ArgumentException or InvalidOperationException)
                {
                    Main.Mod.Logger.Warning($"曲库：封面不可用（{ex.Message}）");
                }
                finally
                {
                    request.Dispose();
                }
            }
        }

        if (selected == null) return;
        // 切换显示模式时 GPU 可能丢失渲染纹理，下次选中时按原文件重建。
        if (selected.Cover is RenderTexture rt && (!rt || !rt.IsCreated()))
        {
            CoverUse.Remove(selected);
            if (rt) UnityEngine.Object.Destroy(rt);
            selected.Cover = null;
            selected.CoverTried = false;
        }

        if (selected.Cover != null)
        {
            Touch(selected);
            return;
        }
        if (selected.CoverTried || _reading != null) return;
        if (selected.PreviewImage.Length == 0 || selected.Folder.Length == 0)
        {
            selected.CoverTried = true;
            return;
        }
        if (selectedFor < 0.125f) return;
        _reading = selected;
        _file = Task.Run(() => CoverFile(selected));
    }

    private static string? CoverFile(LevelCover level)
    {
        try
        {
            if (Path.IsPathRooted(level.PreviewImage) || !Path.IsPathRooted(level.Folder)) return null;
            var folder = Path.GetFullPath(level.Folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            var file = new FileInfo(Path.Combine(folder, level.PreviewImage));
            if (!file.FullName.StartsWith(folder, StringComparison.OrdinalIgnoreCase)) return null;
            return file.Exists && file.Length is > 0 and <= (16 << 20) ? new Uri(file.FullName).AbsoluteUri : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or UriFormatException)
        {
            return null;
        }
    }

    public void StopCover()
    {
        _selectedCover = null;
        _request?.Abort();
        _request?.Dispose();
        _request = null;
        _file = null;
        _reading = null;
    }

    // 分享包只使用导入器已经检查过的封面字节，不按关卡内的文件名重新打开。
    public static void LoadShareCover(LibraryLevel level, byte[] bytes) =>
        Build(level, EmbeddedImage.FromBytes(bytes, mipmaps: true, readable: true));

    private static void Build(LevelCover level, Texture2D? texture)
    {
        if (texture == null) return;
        try
        {
            level.Palette = Colors(texture, out var hue);
            level.Hue = hue;
            level.Cover = Square(texture);
            Touch(level);
        }
        finally
        {
            UnityEngine.Object.Destroy(texture);
        }
    }

    /// <summary>记一次「用过」：挪到最前；超过上限时放掉最久没用的封面。</summary>
    private static void Touch(LevelCover level)
    {
        if (CoverUse.First?.Value == level)
        {
            return;
        }

        CoverUse.Remove(level);
        CoverUse.AddFirst(level);
        while (CoverUse.Count > MaxCovers)
        {
            var old = CoverUse.Last!.Value;
            CoverUse.RemoveLast();
            if (old.Cover != null)
            {
                UnityEngine.Object.Destroy(old.Cover);
            }

            old.Cover = null;
            old.CoverTried = false; // 再用到时重读
        }
    }

    /// <summary>放掉所有封面贴图（编辑器销毁、关掉 Mod 时）。</summary>
    public static void ReleaseCovers()
    {
        foreach (var level in CoverUse)
        {
            if (level.Cover != null)
            {
                UnityEngine.Object.Destroy(level.Cover);
            }

            level.Cover = null;
            level.CoverTried = false;
        }

        CoverUse.Clear();
    }

    /// <summary>扫哪些文件夹：本地关卡文件夹（Worlds）、创意工坊下载的，以及玩家加的常用文件夹（2026-12-14 用户定）。</summary>
    private static List<string> Roots()
    {
#if RHYTHMHINT_DEV
        if (AutoShot.RatingFolders is { } testRoots) return new List<string>(testRoots);
#endif
        var roots = new List<string>();
        var worlds = WorldsFolder();
        if (worlds.Length > 0)
        {
            roots.Add(worlds);
        }

        var workshop = WorkshopFolder();
        if (workshop.Length > 0)
        {
            roots.Add(workshop);
        }

        roots.AddRange(EditorLayer.CommonFolders());
        return roots;
    }

    /// <summary>文档里的 Worlds 文件夹（游戏关卡编辑器默认存关卡的地方，可能不存在）；读不到文档时为空串。</summary>
    internal static string WorldsFolder()
    {
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return string.IsNullOrEmpty(documents) ? string.Empty : System.IO.Path.Combine(documents, "A Dance of Fire and Ice", "Worlds");
    }

    /// <summary>创意工坊下载的关卡：游戏在 steamapps\common\A Dance of Fire and Ice\…_Data，创意工坊在 steamapps\workshop\content\977950（可能不存在）。</summary>
    internal static string WorkshopFolder()
    {
        var common = System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(Application.dataPath));
        var steamapps = common != null ? System.IO.Path.GetDirectoryName(common) : null;
        return steamapps != null ? System.IO.Path.Combine(steamapps, "workshop", "content", SteamAppId) : string.Empty;
    }

    /// <summary>
    /// 扫关卡（后台线程）：每个根目录下的每个子文件夹是一关；根目录本身就是一个关卡文件夹（常用文件夹加的就是某一关）时直接列这一关。
    /// 读不了的文件夹（没有权限、正在下载）跳过，不影响别的。去重按关卡文件的完整路径；只有全是数字的文件夹名（创意工坊编号）
    /// 在本地和创意工坊里各有一份时只列一次（游戏也只列一次）。
    /// 2026-12-14 主会话审查：原来一个根目录没权限整次扫描就失败；把关卡文件夹本身加为常用时不列；按文件夹名跨根目录去重会漏掉同名的不同关卡。
    /// </summary>
    private static Dictionary<string, LevelFileStamp> Discover(List<string> roots, CancellationToken stop)
    {
        var result = new Dictionary<string, LevelFileStamp>(StringComparer.OrdinalIgnoreCase);
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            stop.ThrowIfCancellationRequested();
            try
            {
                if (!Directory.Exists(root))
                {
                    continue;
                }

                if (Directory.EnumerateFiles(root, "*.adofai").Any())
                {
                    Add(root);
                    continue;
                }

                foreach (var dir in Directory.EnumerateDirectories(root))
                {
                    stop.ThrowIfCancellationRequested();
                    var name = System.IO.Path.GetFileName(dir);
                    if (name.Length > 0 && name.All(char.IsDigit) && !ids.Add(name))
                        continue; // 本地和创意工坊同一个编号：游戏只列一次
                    Add(dir);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                continue; // 这个根目录读不了：跳过，别的照常列
            }

        }

        return result;

        void Add(string dir)
        {
            try
            {
                var file = LevelFileReader.Find(dir, stop);
                if (file == null) return;
                file = PathKey(file);
                if (!result.ContainsKey(file)) result.Add(file, LevelFileStamp.Of(new FileInfo(file)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // 某个文件夹读不了时继续下一个。
            }
        }
    }

    // 最近编辑的单文件也参与更新。只看明确打开过的本地谱，不扫描它的父目录，也不改变自制关卡列表。
    private static RatingIndex IncludeRecent(Dictionary<string, LevelFileStamp> files, string history)
    {
        var recent = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in new EditRecent(history).Load())
        {
            var path = PathKey(entry.LevelPath);
            if (recent.ContainsKey(path)) continue;
            if (!files.ContainsKey(path))
            {
                try
                {
                    if (!path.EndsWith(".adofai", StringComparison.OrdinalIgnoreCase) ||
                        !System.IO.Path.IsPathRooted(path) || path.StartsWith("//", StringComparison.Ordinal)) continue;
                    if (System.IO.Path.DirectorySeparatorChar == '\\' &&
                        (path.Length < 3 || path[1] != ':' || path[2] != '\\' ||
                        new DriveInfo(path.Substring(0, 3)).DriveType is not (DriveType.Fixed or DriveType.Removable))) continue;
                    var info = new FileInfo(path);
                    if (!info.Exists || (info.Attributes & (FileAttributes.Offline | FileAttributes.ReparsePoint)) != 0) continue;
                    files.Add(path, LevelFileStamp.Of(info));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    continue;
                }
            }
            recent.Add(path, recent.Count);
        }
        return new RatingIndex(files, recent);
    }

    private static List<LibraryLevel> Scan(Dictionary<string, LevelFileStamp> files, Dictionary<string, LibraryLevel> known,
        CancellationToken stop)
    {
        var result = new List<LibraryLevel>(files.Count);
        foreach (var pair in files)
        {
            stop.ThrowIfCancellationRequested();
            var file = pair.Key;
            try
            {
                if (known.TryGetValue(file, out var old) && pair.Value.Matches(old))
                {
                    result.Add(old);
                    continue;
                }

                var header = LevelFileReader.Header(file, LevelCover.CoverTiles, stop);
                if (header != null)
                {
                    result.Add(new LibraryLevel(file, header, new DateTime(pair.Value.ModifiedTicks, DateTimeKind.Utc), pair.Value.Size));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // 这一个文件夹读不了（正在下载、被占用）：跳过，下次打开曲库再试
            }
        }
        return result;
    }

    /// <summary>在 GPU 上把封面中央的正方形缩到最多 512 像素。不把整张原图读回托管堆。</summary>
    private static RenderTexture Square(Texture2D source)
    {
        var side = Math.Min(source.width, source.height);
        var size = Math.Min(side, 512);
        var scale = new Vector2((float)side / source.width, (float)side / source.height);
        var texture = new RenderTexture(size, size, 0, RenderTextureFormat.ARGB32)
        {
            filterMode = FilterMode.Trilinear,
            wrapMode = TextureWrapMode.Clamp,
            hideFlags = HideFlags.HideAndDontSave,
            useMipMap = true,
            autoGenerateMips = true,
        };
        var active = RenderTexture.active;
        try
        {
            Graphics.Blit(source, texture, scale, (Vector2.one - scale) * 0.5f);
            return texture;
        }
        catch
        {
            UnityEngine.Object.Destroy(texture);
            throw;
        }
        finally
        {
            RenderTexture.active = active;
        }
    }

    /// <summary>
    /// 试听图的颜色：整体的平均色（hue，按名字取色时也用它的饱和度、亮度范围）和左上、右上、左下、右下四块的平均色（背景的柔光用，
    /// 2026-12-14 用户：背景渐变不自然。原来把缩到几十像素的模糊小图放大铺满，一块块的明暗和硬边都看得出来，现在只取颜色、由柔光画）。
    /// 取最小到边长不超过 16 的那一级 mip，读得快。纹理的行从下往上存，「上」是后一半的行。
    /// </summary>
    private static Color[] Colors(Texture2D source, out Color hue)
    {
        var mip = Level(source, Math.Max(source.width, source.height), 16);
        var (w, h) = (Math.Max(1, source.width >> mip), Math.Max(1, source.height >> mip));
        var px = source.GetPixels32(mip);
        var sums = new Vector3[4];
        var counts = new int[4];
        var all = Vector3.zero;
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var c = px[(y * w) + x];
                var v = new Vector3(c.r, c.g, c.b) / 255f;
                var q = (y >= h / 2 ? 0 : 2) + (x >= w / 2 ? 1 : 0); // 0 左上、1 右上、2 左下、3 右下
                sums[q] += v;
                counts[q]++;
                all += v;
            }
        }

        hue = Vivid(all / Math.Max(1, w * h));
        var palette = new Color[4];
        for (var i = 0; i < 4; i++)
        {
            palette[i] = counts[i] > 0 ? Vivid(sums[i] / counts[i]) : hue;
        }

        return palette;
    }

    /// <summary>平均出来的颜色发灰发暗：提一点饱和度和亮度，放进背景里才看得出是这首歌的颜色。</summary>
    private static Color Vivid(Vector3 v)
    {
        Color.RGBToHSV(new Color(v.x, v.y, v.z), out var hh, out var s, out var b);
        return Color.HSVToRGB(hh, Mathf.Clamp(s * 1.3f, 0.35f, 0.85f), Mathf.Clamp(b * 1.2f, 0.55f, 0.95f));
    }

    /// <summary>边长 size 的图缩到不超过 most 要用第几级 mipmap（不超过已有的级数）。</summary>
    private static int Level(Texture2D texture, int size, int most)
    {
        var mip = 0;
        while ((size >> mip) > most && mip < texture.mipmapCount - 1)
        {
            mip++;
        }

        return mip;
    }

    /// <summary>没有试听图时按名字定一个颜色（同一首歌每次一样）。</summary>
    public static Color NameHue(string name)
    {
        var hash = 17;
        foreach (var c in name)
        {
            hash = unchecked((hash * 31) + c);
        }

        return Color.HSVToRGB(((hash & 0x7fffffff) % 360) / 360f, 0.62f, 0.86f);
    }
}
