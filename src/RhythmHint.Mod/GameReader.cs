using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using RhythmHint.Core;

namespace RhythmHint;

/// <summary>当前关卡的一份快照，Overlay 只通过它读游戏。</summary>
internal readonly struct LevelState
{
    public LevelState(scrController controller, scrConductor conductor, List<scrFloor> floors, Message floorSource)
    {
        Controller = controller;
        Conductor = conductor;
        Floors = floors;
        FloorSource = floorSource;
        State = controller.stateMachine?.GetState() is States state ? state : controller.currentState;
        InEditor = ADOBase.isLevelEditor;
        EditorPlaying = InEditor && ADOBase.editor.playMode;
    }

    public scrController Controller { get; }

    public scrConductor Conductor { get; }

    public List<scrFloor> Floors { get; }

    /// <summary>砖块列表是从哪里读的（诊断用）。</summary>
    public Message FloorSource { get; }

    /// <summary>
    /// 游戏状态，直接读状态机（StateEngine.GetState）。scrController.currentState 是它的 Update 里抄过来的，
    /// 关卡编辑器里不更新（1.2.0 实测：编辑器里播放、死亡后都还是 None，死后音符照走）；状态机还没初始化时退回 currentState。
    /// </summary>
    public States State { get; }
    public bool InEditor { get; }

    /// <summary>玩家失败（死亡）后的状态。</summary>
    public bool Failed => State is States.Fail or States.Fail2;

    /// <summary>通关。</summary>
    public bool Won => State is States.Won;

    /// <summary>
    /// 关卡编辑器里在试玩或自动播放（暂停在播放中也算）。编辑器走自己的启动流程，所以编辑器里以 playMode 为准。
    /// </summary>
    public bool EditorPlaying { get; }

    /// <summary>原生编辑器停在编谱界面。退出试玩后状态机可能仍为 PlayerControl、Fail 或 Won。</summary>
    public bool Editing => InEditor && !EditorPlaying;

    /// <summary>读到列表后，还要等游戏算完到达时间。TryGetLevel 已检查过首尾两块砖。</summary>
    public bool HasTiming => Floors[Floors.Count - 1].entryTime is > 0 and < double.PositiveInfinity;

    /// <summary>倒计时、检查点、游玩中、失败、通关时有画面可画；编辑器里只在播放模式时画；选关不画。</summary>
    public bool ShouldDraw => InEditor
        ? EditorPlaying
        : State is States.Countdown or States.Checkpoint
            or States.PlayerControl or States.Fail or States.Fail2 or States.Won;

    /// <summary>游戏状态（英文状态名不翻译），编辑器里再写明是播放中还是编辑中。</summary>
    public Message StateName => InEditor
        ? Lang.M("{0}，编辑器{1}", State, EditorPlaying ? Lang.M("播放中") : Lang.M("编辑中"))
        : new Message(State.ToString());
}

/// <summary>本关的曲名等信息：认「同一首歌」、给编辑器显示和找歌曲文件用。</summary>
/// <param name="SongFile">自定义关卡的歌曲文件完整路径；官方关卡为空。</param>
/// <param name="Offset">音乐文件里的位置 = 砖块时间 + Offset（秒，scrConductor.addoffset）。</param>
internal readonly record struct LevelInfo(string Song, string Artist, string Charter, bool Official, string SongFile, double Offset);

/// <summary>读 ADOFAI 的游戏对象。接口来自反编译 Assembly-CSharp（游戏 Unity 6000.3），游戏大更新后可能要改。</summary>
internal static class GameReader
{
    // Message 保存的是原文，显示时才翻译。每帧读关卡不必为相同的来源和状态创建新对象。
    private static readonly Message NoController = Lang.M("未找到游戏控制器（位于主菜单或正在载入）");
    private static readonly Message LevelSelect = Lang.M("位于选关界面");
    private static readonly Message NoConductor = Lang.M("未找到节拍器（scrConductor）");
    private static readonly Message EditorSource = Lang.M("编辑器砖块列表");
    private static readonly Message MakerSource = new("scrLevelMaker.instance");
    private static readonly Message CustomSource = new("customLevel.levelMaker");
    private static readonly Message NoFloors = Lang.M("未找到砖块列表");

    // 倒计时会临时改写起点的 angleLength（实机 180° → 720°）。保留关卡原值，
    // 避免同一份手序在开始前和开局后被识别成两版。只跟踪同一个起点对象，不修改游戏。
    private static scrFloor? _startFloor;
    private static double _startAngle;

    internal static void RememberStart(LevelState level)
    {
        var first = level.Floors[0];
        if (first == null || ReferenceEquals(first, _startFloor)) return;
        _startFloor = first;
        _startAngle = first.angleLength;
    }

    internal static void ForgetStart() => _startFloor = null;

    /// <summary>
    /// F9 和设置页共用的入口。换谱期间先等编辑器载完，不能取上一首的砖块。
    /// 空白新谱只有起点，仍打开曲库。是否能编辑与是否正在试玩无关。
    /// </summary>
    public static bool HasEditorLevel()
    {
        var editor = ADOBase.editor;
        return editor == null ? ADOBase.isScnGame && !ADOBase.isLevelSelect && !ADOBase.isCLS
            : !editor.initialized || editor.isLoading || EditorFloors(editor) is { Count: >= 2 };
    }

    private static List<scrFloor>? EditorFloors(scnEditor editor)
    {
        var game = editor.customLevel;
        return editor.initialized && !editor.isLoading && game != null && game.levelData != null && game.levelMaker != null
            ? game.levelMaker.listFloors : null;
    }

    /// <param name="reason">读不到关卡时的原因，显示在状态页、写进诊断日志。</param>
    public static bool TryGetLevel(out LevelState level, out Message reason)
    {
        level = default;
        var controller = ADOBase.controller;
        if (controller == null)
        {
            reason = NoController;
            return false;
        }

        if (ADOBase.isLevelSelect || ADOBase.isCLS)
        {
            reason = LevelSelect;
            return false;
        }

        var conductor = ADOBase.conductor;
        if (conductor == null)
        {
            reason = NoConductor;
            return false;
        }

        var floors = FloorList(out var source);
        if (floors == null || floors.Count < 2 || floors[0] == null || floors[floors.Count - 1] == null)
        {
            reason = Lang.M("砖块列表为空（{0} 块，来源：{1}）", floors?.Count ?? 0, source);
            return false;
        }

        // 不再要求 controller.gameworld：自由移动段等情况下游戏会把它设成 false
        level = new LevelState(controller, conductor, floors, source);
        reason = Message.Empty;
        return true;
    }

    /// <summary>
    /// 当前关卡的砖块列表。编辑器里用编辑器自己用的那份（scnEditor.floors，即 customLevel.levelMaker.listFloors）：
    /// 从主菜单直接进编辑器时，ADOBase.lm（scrLevelMaker.instance，按场景缓存）实测会指向另一份列表，
    /// 读出来一块要按的砖都没有、之后也不再变，编辑器自动播放就一直不显示。
    /// 其余场景用 ADOBase.lm，取不到再用 customLevel.levelMaker。都用 Unity 的 == 判断对象是否已销毁（?. 判断不了）。
    /// </summary>
    private static List<scrFloor>? FloorList(out Message source)
    {
        var editor = ADOBase.editor;
        if (editor != null)
        {
            source = EditorSource;
            return EditorFloors(editor); // 正在换谱或只有起点时也不能回退到别的场景缓存的列表。
        }

        var game = ADOBase.customLevel;
        var fromGame = game != null && game.levelMaker != null ? game.levelMaker.listFloors : null;
        var lm = ADOBase.lm;
        if (lm != null && lm.listFloors is { Count: >= 2 } fromLm)
        {
            source = MakerSource;
            return fromLm;
        }

        source = fromGame != null ? CustomSource : NoFloors;
        return fromGame;
    }

    /// <summary>
    /// 关卡的「指纹」：换关、重开、编辑器改图、换了一份砖块列表后会变，用来决定要不要重新排键。
    /// 游戏设置里双押砖改成只按一下（或改回来）也算：双押砖要按几下变了。
    /// </summary>
    public static (int, int, int, double, bool) Fingerprint(LevelState level)
    {
        var floors = level.Floors;
        return (RuntimeHelpers.GetHashCode(floors), floors[0].GetInstanceID(), floors.Count, floors[floors.Count - 1].entryTime, MultitapOnce);
    }

    /// <summary>游戏设置：双押砖（关卡事件 Multitap）只按一下就过（scrPlanet 里 multitapTileBehavior = HitOnce 时第一下就前进）。</summary>
    public static bool MultitapOnce => Persistence.multiTapTileBehavior == MultitapTileBehavior.HitOnce;

    /// <summary>一块要按的砖都没有时，说明各类砖各有几块，写进日志查原因。</summary>
    public static Message DescribeFloors(LevelState level)
    {
        int missing = 0, auto = 0, midSpin = 0, fake = 0, hold = 0;
        foreach (var f in level.Floors)
        {
            if (f == null)
            {
                missing++;
                continue;
            }

            auto += f.auto ? 1 : 0;
            midSpin += f.midSpin ? 1 : 0;
            fake += f.isFake ? 1 : 0;
            hold += f.holdLength > -1 ? 1 : 0;
        }

        var last = level.Floors[level.Floors.Count - 1];
        return Lang.M("{0}共 {1} 块：已销毁 {2}，自动 {3}，中旋 {4}，假砖 {5}，长按 {6}；最后一块时间 {7:F2} 秒",
            level.FloorSource, level.Floors.Count, missing, auto, midSpin, fake, hold, last != null ? last.entryTime : 0);
    }

    /// <summary>
    /// 需要按键的砖块（规则见 FloorHits.From）。转角读 scrFloor.angleLength（星球在这块砖上转过的角度，按弧度换算成度），
    /// 用来分辨多押和极快的连打。它记在哪一段（离开还是到达这块砖）没有文档，先和砖块时间核对、用对得上的那种，
    /// 都对不上就退回只看时间；核对结果写进日志。双押砖读 scrFloor.tapsNeeded，按游戏设置（MultitapOnce）算要按几下。
    /// </summary>
    public static List<TileHit> ReadHits(LevelState level) => new HitReader().Read(level);

    // 关卡开始、重开、切设置都要核对原始砖块。只在值真的变了时再做两次中位数排序和收砖。
    // 这个缓冲区只在主线程使用。交给排键的列表绝不就地改写，试玩修正用独立的 ReadHits。
    internal sealed class HitReader
    {
        private readonly List<FloorInfo> _floors = new();
        private List<TileHit>? _hits;
        private bool _once;
        private double _crotchet;
        private (int Midspins, int AutoSpins, double Bpm, double Pitch, string Song, string Artist, string BuiltIn, bool Limited) _identity;
        internal TufChart? Chart { get; private set; }

        internal List<TileHit> Read(LevelState level, bool captureChart = false)
        {
#if RHYTHMHINT_DEV
            AutoShot.CountFloorScan();
#endif
            var count = level.Floors.Count;
            if (_floors.Count != count)
            {
                _hits = null;
                _floors.Clear();
                if (_floors.Capacity < count) _floors.Capacity = count;
            }

            var multitaps = 0;
            var midspins = 0;
            var automaticMidspins = 0;
            for (var i = 0; i < count; i++)
            {
                var f = level.Floors[i];
                FloorInfo info;
                if (f == null) info = new FloorInfo(-1, 0, false, true);
                else
                {
                    if (f.midSpin)
                    {
                        if (f.auto) automaticMidspins++;
                        else midspins++;
                    }
                    info = new FloorInfo(f.seqID, f.entryTime, f.holdLength > -1, f.auto || f.midSpin || f.isFake,
                        (ReferenceEquals(f, _startFloor) && !level.InEditor ? _startAngle : f.angleLength)
                        * (180 / System.Math.PI), f.speed, f.tapsNeeded);
                }
                if (info.Taps > 1) multitaps++;
                if (i == _floors.Count) _floors.Add(info);
                else if (_floors[i] != info)
                {
                    _hits = null;
                    _floors[i] = info;
                }
            }

            var once = MultitapOnce;
            var crotchet = Crotchet(level);
            if (captureChart)
            {
                // 与读取按键共用这一遍。评级使用原始多击要求，不能受「只按一下」或练习倍速影响。
                var data = LevelData();
                var builtIn = level.InEditor ? string.Empty : GCS.internalLevelName ?? string.Empty;
                // 旧内置关没有 LevelData，关卡编号取自游戏当前关卡，和 ReadInfo 一致。
                if (!level.InEditor && data == null && builtIn.Length == 0) builtIn = ADOBase.currentLevel ?? string.Empty;
                var bpm = data != null && data.bpm > 0 ? data.bpm : 60.0 / crotchet;
                var pitch = data != null && data.pitch > 0 ? data.pitch / 100.0 : 1;
                var song = data?.song ?? string.Empty;
                var artist = data?.artist ?? string.Empty;
                var limited = RequiresKeyLimiter(data);
                var identity = (midspins, automaticMidspins, bpm, pitch, song, artist, builtIn, limited);
                if (_hits == null || _identity != identity)
                {
                    _identity = identity;
                    Chart = TufChart.Create(_floors, midspins, bpm, pitch, song, artist, builtIn, automaticMidspins, limited);
                }
            }
            if (_hits != null && _once == once && _crotchet == crotchet) return _hits;
            var hits = ConvertHits(_floors, multitaps, once, crotchet);
            _once = once;
            _crotchet = crotchet;
            return _hits = hits;
        }

        // 仅查看已载入的谱面声明。拿不到声明时不领取需要 KeyLimiter 的评级。
        private static bool RequiresKeyLimiter(ADOFAI.LevelData? data)
        {
            if (data?.settings is not { } sections) return false;
            foreach (var section in sections)
            {
                if (section == null || !section.ContainsKey("requiredMods") ||
                    section["requiredMods"] is not System.Collections.IEnumerable names) continue;
                foreach (var name in names)
                    if (string.Equals(name?.ToString(), "KeyLimiter", System.StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }
    }

    private static List<TileHit> ConvertHits(List<FloorInfo> floors, int multitaps, bool once, double crotchet)
    {
        if (multitaps > 0)
        {
            Main.Mod.Logger.Log($"双押砖：{multitaps} 块，{(once ? "游戏设置为只按一下，按单押提示" : "按要按的下数提示多押")}");
        }

        var check = FloorHits.CheckAngles(floors, crotchet);
        Main.Mod.Logger.Log($"转角核对：按离开这块砖对上 {check.ExitMatch:P0}，按到达这块砖对上 {check.ArrivalMatch:P0}；"
            + check.Source switch
            {
                AngleSource.Exit => "按离开对，多押按转角判断",
                AngleSource.Arrival => "按到达对，多押按转角判断",
                _ => "都对不上，多押改按时间判断",
            });
        return FloorHits.FromChecked(floors, check.Source, once);
    }

    /// <summary>
    /// 曲名、曲师、谱师、歌曲文件。自定义关卡读 LevelData（编辑器里读编辑器自己的那份）；
    /// 官方关卡没有 LevelData，用关卡编号（ADOBase.currentLevel，比如 1-X）当曲名。
    /// </summary>
    public static LevelInfo ReadInfo(LevelState level)
    {
        var data = LevelData();
        var offset = level.Conductor.addoffset;
        if (data == null)
        {
            return new LevelInfo(ADOBase.currentLevel ?? string.Empty, string.Empty, string.Empty, true, string.Empty, offset);
        }

        var levelPath = ADOBase.isLevelEditor ? ADOBase.editor.customLevel.levelPath : ADOBase.levelPath;
        var songFile = !string.IsNullOrEmpty(levelPath) && !string.IsNullOrEmpty(data.songFilename)
            ? Path.Combine(Path.GetDirectoryName(levelPath) ?? string.Empty, data.songFilename)
            : string.Empty;
        // 曲名、曲师都没填时曲名用歌曲文件名（见 LevelTitle，2026-12-14 用户：很多关卡是默认的空值，手序默认存成 fingering.json）；
        // 手序的默认文件名、编辑器历史里的名字都跟着它
        var song = LevelTitle.SongOrFiles(data.song, data.artist, data.songFilename, levelPath);
        return new LevelInfo(song, data.artist ?? string.Empty, data.author ?? string.Empty, false, songFile, offset);
    }

    /// <summary>这一关的关卡数据（编辑器里读编辑器自己的那份）；游戏自带的老关卡没有为 null。</summary>
    public static ADOFAI.LevelData? LevelData() => ADOBase.isLevelEditor && ADOBase.editor != null ? ADOBase.editor.levelData
        : ADOBase.customLevel != null ? ADOBase.customLevel.levelData : null;

    /// <summary>
    /// 每块砖的初始位置（scrFloor.startPos）、时间和进出方向（entryangle / exitangle，换成数学角，见 PathAngles），
    /// 编辑器画轨道形状用；要按的砖标出来。
    /// </summary>
    internal static List<PathPoint> ReadRawPath(LevelState level, IReadOnlyList<TileHit> hits)
    {
        var hitTiles = new HashSet<int>(hits.Count);
        foreach (var h in hits)
        {
            hitTiles.Add(h.TileIndex);
        }

        var path = new List<PathPoint>(level.Floors.Count);
        var priorSpeed = 0.0;
        foreach (var f in level.Floors)
        {
            if (f == null)
            {
                priorSpeed = 0;
                continue;
            }

            path.Add(new PathPoint(f.seqID, f.startPos.x, f.startPos.y, f.entryTime, hitTiles.Contains(f.seqID), f.entryangle, f.exitangle)
            {
                IncomingSpeed = priorSpeed,
            });
            priorSpeed = f.speed;
        }

        return path;
    }

    public static List<PathPoint> ReadPath(LevelState level, IReadOnlyList<TileHit> hits)
    {
        var result = PathAngles.Normalize(ReadRawPath(level, hits));
        LogPath(result);
        return result.Points;
    }

    internal static void LogPath(PathAngles.Result result)
    {
        Main.Mod.Logger.Log(result.Detected
            ? $"轨形：采用游戏的进出角度（相邻砖对上 {result.Matched}/{result.Pairs}）"
            : $"轨形：砖块进出角度和位置对不上（{result.Matched}/{result.Pairs}），按相邻砖的位置画");
    }

    /// <summary>
    /// 变速点：砖块速度倍率（相对关卡起始 BPM）变化的地方各记一个点。速度不是正的有限数、时间不是有限数的砖跳过
    /// （关卡数据异常时可能有 NaN、无穷大，节拍线推算拿到它们会出错）。
    /// </summary>
    public static List<(double Time, double Speed)> ReadSpeeds(LevelState level)
    {
        var speeds = new List<(double, double)>();
        var lastSpeed = float.NaN;
        foreach (var f in level.Floors)
        {
            if (f == null || !(f.speed > 0) || float.IsInfinity(f.speed) || f.speed == lastSpeed || !IsFinite(f.entryTime))
            {
                continue;
            }

            lastSpeed = f.speed;
            speeds.Add((f.entryTime, f.speed));
        }

        return speeds;
    }

    /// <summary>排键要用的关卡速度（只有按拍分手用得到，见 <see cref="ChartTempo"/>）。</summary>
    public static ChartTempo ReadTempo(LevelState level) => new(level.Floors[0].entryTime, ReadSpeeds(level), Crotchet(level));

    /// <summary>
    /// 关卡起始 BPM 下一拍的秒数，总是正的有限数：crotchetAtStart 不是正的有限数时按 BPM 算，BPM 也不对（不到 1、NaN、无穷大）时按 1 BPM 算
    /// （和原来 BPM 不到 1 时一样），免得节拍线推算拿到 0 或 NaN 出错。
    /// </summary>
    public static double Crotchet(LevelState level)
    {
        var crotchet = level.Conductor.crotchetAtStart;
        if (crotchet > 0 && IsFinite(crotchet))
        {
            return crotchet;
        }

        var bpm = level.Conductor.bpm;
        return 60.0 / (bpm >= 1 && IsFinite(bpm) ? bpm : 1f);
    }

    private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

    /// <summary>当前砖块的显示 BPM（起始 BPM × 速度倍率 × 歌曲变速）。</summary>
    public static float CurrentBpm(LevelState level)
    {
        var seq = level.Controller.currentSeqID;
        var floors = level.Floors;
        var floor = floors[System.Math.Max(0, System.Math.Min(floors.Count - 1, seq))];
        var pitch = level.Conductor.song != null ? level.Conductor.song.pitch : 1f;
        return level.Conductor.bpm * (floor != null ? floor.speed : 1f) * pitch;
    }
}
