using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using RhythmHint.Core;

namespace RhythmHint;

/// <summary>
/// 录制一局：按键（ProcessKeyInputs 补丁）、判定（SwitchChosen、AddHit 补丁）、死亡。
/// 平时录进新的回放；回放中录进 Replayed，播完和录制的逐下比对（验证版写进日志）。
/// </summary>
internal static class ReplayRecorder
{
    private static readonly List<(int Key, string Label, bool Down)> KeyBuffer = new();

    private static ReplayHit? _pending;

    private static int _pendingFloorBefore;
    private static LevelDifficulty _trackedDifficulty;

    private static int _lastDownIndex = -1;

    private static long _lastDownTick;

    // 最近一次松开（长按砖结尾判的是松开那一下，判定要对到它上面，见 ReplayRecording.LinkReleases）
    private static int _lastUpIndex = -1;

    private static long _lastUpTick;

    /// <summary>正在录的这一局（平时）；回放中是 null。</summary>
    public static ReplayRecording? Current { get; private set; }

    /// <summary>回放中重演出来的判定。</summary>
    public static List<ReplayHit> Replayed { get; } = new();

    private static List<ReplayKey> ReplayedKeys { get; } = new();

    /// <summary>录到的最后一局（F7 播放它）。</summary>
    public static ReplayRecording? Last { get; private set; }

    // 开始录的局数、正在录的是第几局、Last 是第几局（见 LastIsLatestRun）
    private static int _runs;
    private static int _run;
    private static int _lastRun = -1;

    /// <summary>这些局属于哪一次游玩（回放库的整段观看按它归组）。</summary>
    public static ReplaySessionTracker Sessions { get; } = new();

    // 上一局的写入可能晚于新一局结束。每局和每次游玩各持有自己的状态，迟来的失败不能污染下一局。
    private sealed class SaveState { public volatile bool NeedsSave; }
    private sealed class SessionFiles { public int Count; }
    private static SaveState _lastSave = new();
    private static SessionFiles _files = new();

    internal static bool LastNeedsSave => _lastSave.NeedsSave;

    /// <summary>整段观看包括已经保存及还在后台保存的局，写入失败后扣回。</summary>
    public static int SavedInSession => Volatile.Read(ref _files.Count);

    /// <summary>正在整段观看的文件：自动清理先不删它们（见 ReplayLibrary.Prune）。整份换掉，不改里面的内容，后台线程读是安全的。</summary>
    public static volatile HashSet<string>? Watching;

    // 正在录的这一局打到了哪里（每帧记，见 Track）
    private static double _trackedT;
    private static int _trackedFloor;

    /// <summary>
    /// <see cref="Last"/> 就是最近开始的那一局。一下都没按就结束的一局不存，这时 Last 是更早的一局：
    /// 死亡画面的「观看这一局」不显示（2026-12-09 用户：死了，按钮上写的却是上一局的「已通关」）。
    /// </summary>
    public static bool LastIsLatestRun => Last != null && _lastRun == _runs;

    /// <summary>回放中算毫秒数用录制时的 pitch，才能和录制的直接比。</summary>
    private static double MsPitch => ReplayPlayer.Active && ReplayPlayer.Recording != null ? ReplayPlayer.Recording.Pitch : Current?.Pitch ?? 1;

    private static bool Recording => Current != null || ReplayPlayer.Active;

    /// <summary>在录（平时录新的一局，或回放中录重演）：补丁据此在不录时直接返回，打歌时不为它分配（见 ReplayHooks）。</summary>
    public static bool IsRecording => Recording;

    /// <summary>SwitchChosen 前置开了一次判定、还没收尾（见 <see cref="EndHit"/>）。</summary>
    public static bool HitPending => _pending != null;

    /// <summary>正在等这一次判定的种类（AddHit 补丁只在这时取判定名）。</summary>
    public static bool WantsMargin => _pending != null && _pending.Margin.Length == 0;

    public static void Begin(ReplayRecording recording)
    {
        _run = ++_runs;
        Current = recording;
        _pending = null;
        _lastDownIndex = _lastUpIndex = -1;
        _trackedT = 0;
        _trackedDifficulty = default;
        _trackedFloor = recording.StartFloor;
    }

    /// <summary>
    /// 每帧记下打到哪里（游玩中、没有暂停时）。中途退出、暂停菜单里重开时，等发现这一局结束了，场景已经换掉或重新载入，
    /// 那时再去读歌曲时间和砖，读到的是别的场景的，读不到还会出错、这一局就丢了（2026-12-16：回放库里从来没有「中途退出」的局）。
    /// </summary>
    public static void Track(string state)
    {
        if (Current != null && state == "PlayerControl" && !ReplayApi.Paused())
        {
            _trackedT = ReplayApi.SongPosition();
            _trackedFloor = ReplayApi.CurrentFloor();
            if (Main.Overlay?.Current.Snapshot is { } snapshot) _trackedDifficulty = snapshot.Difficulty;
        }
    }

    public static void BeginReplaySegment()
    {
        Current = null;
        Replayed.Clear();
        ReplayedKeys.Clear();
        _pending = null;
        _lastDownIndex = _lastUpIndex = -1;
    }

    public static void OnKeyInputs(long eventTick)
    {
        if (!Recording || ReplayApi.Paused())
        {
            return;
        }

        KeyBuffer.Clear();
        ReplayApi.ReadKeyMasks(KeyBuffer);
        if (KeyBuffer.Count == 0)
        {
            return;
        }

        var tick = eventTick != 0 ? eventTick : ReplayApi.FrameTick();
        var (offset, zero, calibration, pitch) = ReplayApi.Clock();
        var t = ReplayTiming.SongTime(tick, offset, zero, calibration, pitch);
        var keys = Current?.Keys ?? ReplayedKeys;
        foreach (var (key, label, down) in KeyBuffer)
        {
            // 暂停键不录（重演时会让游戏暂停）；打开设置、编辑器或观看回放的快捷键游戏收不到（GameInputBlock），也不录（禁用了的照常录）
            if (ReplayRecording.IsPauseKey(label) || label == KeyBindings.AsyncLabel(Main.Settings.ActiveSettingsHotkey)
                || label == KeyBindings.AsyncLabel(Main.Settings.ActiveReplayHotkey)
                || label == KeyBindings.AsyncLabel(Main.Settings.ActiveEditorHotkey))
            {
                continue;
            }

            if (down)
            {
                _lastDownIndex = keys.Count;
                _lastDownTick = tick;
            }
            else
            {
                _lastUpIndex = keys.Count;
                _lastUpTick = tick;
            }

            keys.Add(new ReplayKey { T = t, Down = down, Key = key, Label = label });
        }
    }

    public static void BeginHit(scrPlanet planet, long? hitTick)
    {
        if (!Recording)
        {
            return;
        }

        var floor = planet.currfloor;
        if (floor == null)
        {
            return;
        }

        var (offset, zero, calibration, pitch) = ReplayApi.Clock();
        var t = hitTick is long tick ? ReplayTiming.SongTime(tick, offset, zero, calibration, pitch) : ReplayApi.SongPosition();
        var next = floor.nextfloor;
        var ms = next != null ? ReplayTiming.OffsetMs(t, next.entryTime, MsPitch) : 0;
        _pendingFloorBefore = floor.seqID;
        ReplayPlayer.BeginJudging(hitTick, floor.seqID + 1, ms);
        _pending = new ReplayHit
        {
            Floor = floor.seqID + 1,
            T = t,
            Ms = ms,
            // 和这一时刻的按下对上；长按砖结尾判的是松开，对到松开上；都不是的（自动砖等星球自己前进的、不死模式下的漏按）为 -1
            KeyIndex = hitTick is not long ht ? -1 : ht == _lastDownTick ? _lastDownIndex : ht == _lastUpTick ? _lastUpIndex : -1,
        };
    }

    public static void OnMargin(string margin)
    {
        if (_pending != null && _pending.Margin.Length == 0)
        {
            _pending.Margin = margin;
        }
    }

    public static void EndHit(scrPlanet moved)
    {
        ReplayPlayer.EndJudging();
        var hit = _pending;
        _pending = null;
        if (hit == null)
        {
            return;
        }

        hit.Advanced = moved != null && moved.currfloor != null && moved.currfloor.seqID > _pendingFloorBefore;
        (Current?.Hits ?? Replayed).Add(hit);
    }

    public static void OnDied(bool overload, bool multipress)
    {
        if (Current != null)
        {
            Current.Result = ReplayRecording.DeathResult(overload, multipress);
        }
    }

    /// <summary>这一局结束（死亡、通关、重开、离开关卡）：有判定就存文件，记为最后一局。</summary>
    /// <param name="endFloor">结束时星球所在的砖；已经离开关卡或已经重开时为 -1，用打的时候记下的（见 <see cref="Track"/>）。</param>
    public static void Finish(string result, int endFloor)
    {
        var recording = Current;
        Current = null;
        if (recording == null || recording.Hits.Count == 0)
        {
            return;
        }

        if (recording.Result.Length == 0 || result != "died")
        {
            recording.Result = result;
        }

        if (endFloor < 0)
        {
            endFloor = _trackedFloor; // 砖块数、歌曲长度开始录时已经记下
            recording.EndT = Math.Max(_trackedT, recording.Hits[recording.Hits.Count - 1].T);
        }
        else
        {
            var (endT, floorCount, accuracy, songLength) = ReplayApi.EndInfo();
            recording.EndT = endT;
            recording.FloorCount = floorCount;
            recording.Accuracy = result == "quit" ? 0 : accuracy;
            recording.SongLength = songLength;
        }

        recording.EndFloor = endFloor;
        // 离开关卡时，Frame 可能已经是下一首或演示。只记本局游玩时实际显示过的评级。
        recording.Difficulty = _trackedDifficulty.Name;
        recording.TufLevelId = _trackedDifficulty.Official?.LevelId ?? 0;
        recording.EstimatedTier = recording.TufLevelId > 0 ? _trackedDifficulty.Estimate : 0;
        Sessions.Assign(recording);
        if (recording.Attempt == 1) _files = new SessionFiles();
        var state = _lastSave = new SaveState { NeedsSave = !Main.Settings.AutoSaveReplays || recording.LevelPath.Length == 0 };
        Last = recording;
        _lastRun = _run;
        if (!Main.Settings.AutoSaveReplays)
        {
            Main.Mod.Logger.Log($"回放：自动保存已关闭，这一局只留在内存里（{recording.Result}，第 {recording.StartFloor}–{endFloor} 块）");
            return;
        }

        if (recording.LevelPath.Length == 0)
        {
            // 关卡编辑器里还没保存过的新关卡没有文件路径：回放库按关卡文件分组、换关时按路径载入，存了也找不回这一关，只留在内存里（快捷键能看）
            Main.Mod.Logger.Log($"回放：关卡还没有保存过，这一局只留在内存里（{recording.Result}，第 {recording.StartFloor}–{endFloor} 块）");
            return;
        }

        // 写文件、清理旧回放放到后台（2026-12-13 用户：打完歌时卡一下）。这一局已经记成 Last，
        // 结算画面的「观看这一局」和快捷键直接用内存里的，不等文件写完；结束后没人再改它，后台读是安全的
        var folder = RecordingFolder;
        var keepPerLevel = Main.Settings.ReplaysPerLevel;
        var files = _files;
        Interlocked.Increment(ref files.Count);
        BackgroundWork.Run(() => Save(recording, folder, keepPerLevel, state, files));
    }

    /// <summary>在后台队列上保存一局并清理这一关更早的回放。</summary>
    private static void Save(ReplayRecording recording, string folder, int keepPerLevel, SaveState state, SessionFiles files)
    {
        string path;
        try
        {
            path = ReplayLibrary.SaveRun(folder, recording);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            state.NeedsSave = true;
            Interlocked.Decrement(ref files.Count);
            BackgroundWork.Warn($"回放：保存失败（{ex.Message}），这一局只留在内存里");
            return;
        }
        BackgroundWork.Log($"回放：已保存 {path}（{recording.Keys.Count} 个按键事件，{recording.Hits.Count} 次判定，{recording.Result}，第 {recording.StartFloor}–{recording.EndFloor} 块，这次游玩的第 {recording.Attempt} 次尝试）");
        var pruned = ReplayLibrary.Prune(folder, recording.LevelPath, keepPerLevel, spare: Watching);
        if (pruned > 0)
            BackgroundWork.Log($"回放：这一关只留最近 {keepPerLevel} 局（保留的另算，同一次游玩的不拆开），删掉了 {pruned} 个更早的回放");
    }

    /// <summary>
    /// 保存内存里的最后一局（自动保存关着时，设置窗口回放库里点「保存这一局」），同样按「每关保留最近的回放」清理更早的。
    /// 玩家点了才存，直接在这一帧写完再告诉结果（一个文件，不放后台）。
    /// </summary>
    public static bool SaveLast()
    {
        var recording = Last;
        if (recording == null || !LastNeedsSave)
        {
            return false;
        }

        if (recording.LevelPath.Length == 0)
        {
            // 同 Finish：还没保存过的新关卡没有文件路径，存了也找不回这一关（回放库按关卡文件分组、换关时按路径载入）
            Main.Mod.Logger.Warning("回放：这一局所在的关卡还没有保存过，不能存进回放库（先在关卡编辑器里保存关卡，之后录的局才能保存）");
            return false;
        }

        var folder = RecordingFolder;
        try
        {
            var path = ReplayLibrary.SaveRun(folder, recording);
            _lastSave.NeedsSave = false;
            Interlocked.Increment(ref _files.Count);
            Main.Mod.Logger.Log($"回放：手动保存 {path}");
            var keep = Main.Settings.ReplaysPerLevel;
            if (keep > 0) BackgroundWork.Run(() => ReplayLibrary.Prune(folder, recording.LevelPath, keep, spare: Watching));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Main.Mod.Logger.Warning($"回放：手动保存失败（{ex.Message}）");
            return false;
        }
    }

    // 回放库只列目录第一层的 JSON。截图可以读取玩家记录，保存、清理和改标记都只能作用在测试目录。
    private static bool CanChange(string full)
    {
        var folder = Path.GetFullPath(RecordingFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var comparison = Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(Path.GetDirectoryName(full), folder, comparison) && full.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
    }

    public static bool SetKeep(string path, bool keep)
    {
        var full = Path.GetFullPath(path);
        return CanChange(full) && ReplayLibrary.SetKeep(full, keep);
    }

    /// <summary>
    /// 删除回放库里的一局：Windows 上移到回收站（点错了还能找回来），别的系统直接删。只删回放文件夹里的回放文件。
    /// 返回是否删掉了；recycled 说明是不是进了回收站（提示文字不同）。
    /// </summary>
    public static bool Delete(string path, out bool recycled)
    {
        recycled = false;
        var full = Path.GetFullPath(path);
        if (!CanChange(full))
        {
            Main.Mod.Logger.Warning($"回放：不删回放文件夹以外的文件 {path}");
            return false;
        }

        if (RecycleBin.Available)
        {
            recycled = RecycleBin.Send(full);
            if (!recycled)
            {
                Main.Mod.Logger.Warning($"回放：{full} 移不到回收站，没有删除");
            }
            else
            {
                ReplayLibrary.Invalidate(ReplayFolder); // 回放库重新列（不只靠文件夹的修改时间）
            }

            return recycled;
        }

        try
        {
            File.Delete(full);
            ReplayLibrary.Invalidate(ReplayFolder);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Main.Mod.Logger.Warning($"回放：删不了 {full}（{ex.Message}）");
            return false;
        }
    }

#if RHYTHMHINT_DEV
    internal static string RecordingFolder => AutoShot.ReplayOutput ?? ReplayLibrary.DefaultFolder;
    public static string ReplayFolder => AutoShot.ReplaySandbox ?? ReplayLibrary.DefaultFolder;
#else
    internal static string RecordingFolder => ReplayLibrary.DefaultFolder;
    public static string ReplayFolder => ReplayLibrary.DefaultFolder;
#endif

    /// <summary>打开回放文件夹（没有就先建）。</summary>
    public static void OpenFolder()
    {
        var folder = Path.GetFullPath(ReplayFolder);
        try
        {
            Directory.CreateDirectory(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Main.Mod.Logger.Warning($"回放：建不了回放文件夹 {folder}（{ex.Message}）");
            return;
        }

        Browser.Shell(folder, new Uri(folder).AbsoluteUri);
    }

    /// <summary>重演的按键时间和录制的差多少（验证用：同一个按键换算两次，理论上只差时间戳的取整）。</summary>
    public static double MaxKeyTimeError(ReplayRecording recording, int firstKey)
    {
        var max = 0.0;
        var n = Math.Min(ReplayedKeys.Count, recording.Keys.Count - firstKey);
        for (var i = 0; i < n; i++)
        {
            max = Math.Max(max, Math.Abs(ReplayedKeys[i].T - recording.Keys[firstKey + i].T));
        }

        return max * 1000.0;
    }

    public static int ReplayedKeyCount => ReplayedKeys.Count;

    public static int AdvancedCount(IEnumerable<ReplayHit> hits) => hits.Count(h => h.Advanced);
}
