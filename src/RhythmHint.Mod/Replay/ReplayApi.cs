using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using SkyHook;

namespace RhythmHint;

/// <summary>
/// 回放读写游戏用到的接口（2.0.0 起新用的，旧版游戏、游戏更新后可能缺）。照判定提示的规矩：游戏的类型只写在方法体里，
/// 每个方法不内联，缺了第一次调用时抛 TypeLoadException / MissingMemberException，由调用处接住、只关掉回放。
/// </summary>
internal static class ReplayApi
{
    private static readonly long EpochTicks = new DateTime(1970, 1, 1).Ticks;

    private static FieldInfo[]? _eventFields;

    /// <summary>自制关卡在正式游玩（不是关卡编辑器、不是选关）。验证版只支持这种。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool InCustomGame() => ADOBase.isScnGame && ADOBase.customLevel != null && !ADOBase.isLevelEditor && scrController.instance != null;

    /// <summary>
    /// 已经离开了关卡：到了别的场景，或者在关卡编辑器里回到了编辑。不在游玩中时调用。
    /// 暂停菜单的重新开始会重新载入同一个场景（scrController.Restart），死亡画面去校准再回来时检查点也还在，这两种都不算离开（整段观看按它断开）。
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool LeftLevel() => ADOBase.isLevelEditor || ADOBase.sceneName is not ("scnGame" or "scnCalibration" or "");

    /// <summary>状态机的当前状态名（PlayerControl、Fail、Won 等）。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string State()
    {
        var controller = scrController.instance;
        var state = controller.stateMachine.GetState() is States s ? s : controller.currentState;
        return state.ToString();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool Paused() => scrController.instance.paused;

    /// <summary>现在的关卡控制器（scrController.instance），只用来比是不是同一个：场景整个重载时换成新的。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static object? Controller() => scrController.instance;

    /// <summary>游戏正在擦黑（scrUIController.isWipingToBlack）：重开关卡时先擦黑，黑了马上重置关卡。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool Wiping()
    {
        var ui = scrUIController.instance;
        return ui != null && ui.isWipingToBlack;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool AsyncInputActive() => AsyncInputManager.isActive && Persistence.GetChosenAsynchronousInput();

    /// <summary>游戏设置里选了异步输入（不在关卡里时只能看设置，异步输入要进关卡后才真正开着）。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool AsyncInputChosen() => Persistence.GetChosenAsynchronousInput();

    /// <summary>正在关卡编辑器里（这时换场景会丢掉没保存的改动，不从这里载入别的关卡）。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool InLevelEditor() => ADOBase.isLevelEditor;

    /// <summary>
    /// 关卡编辑器里正在试玩（2026-12-14 用户：回放要支持关卡编辑器里的关卡）。按 scnEditor.playMode 判断：试玩中、试玩里暂停（pausedInPlayMode）都算；
    /// 回到编辑后状态机的状态名不会清（还是 PlayerControl、Fail2、Won），不能看状态名判断。
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool InEditorPlaytest() =>
        ADOBase.isLevelEditor && scnEditor.instance != null && scnEditor.instance.playMode && ADOBase.customLevel != null && scrController.instance != null;

    /// <summary>编辑器里的关卡可以开始试玩了：编辑器初始化好、不在载入、至少两块砖（scnEditor.Play 只有一块砖时什么都不做）。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool EditorReady()
    {
        var editor = scnEditor.instance;
        return editor != null && editor.initialized && !editor.isLoading && editor.floors != null && editor.floors.Count > 1;
    }

    /// <summary>
    /// 关卡编辑器里玩家选中的那块砖：试玩中是开始试玩前选中的（scnEditor.selectedFloorCached，scnEditor.Play 记下，回到编辑时游戏选中它），
    /// 编辑中是现在单选的那一块。不在编辑器里、编辑中没有单选一块砖（多选、选的是装饰、什么都没选）时 null。
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int? EditorSelection()
    {
        var editor = ADOBase.isLevelEditor ? scnEditor.instance : null;
        if (editor == null)
        {
            return null;
        }

        if (editor.playMode)
        {
            return editor.selectedFloorCached;
        }

        var selected = editor.selectedFloors;
        return selected != null && selected.Count == 1 && selected[0] != null ? selected[0].seqID : null;
    }

    /// <summary>
    /// 把编辑器里选中的砖还原成 floor（回放开始前的，见 <see cref="EditorSelection"/>）：回放在编辑器里重开时要选中起点那块砖再试玩，
    /// 游戏记下的「开始试玩前选中的砖」就成了回放的起点。还在试玩中时改回它（回到编辑时游戏选中它，同 Esc）；
    /// 已经回到编辑（试玩中按了 Esc）时直接选中它，同玩家点那块砖（不动镜头）。
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void RestoreEditorSelection(int floor)
    {
        var editor = ADOBase.isLevelEditor ? scnEditor.instance : null;
        var floors = editor != null ? editor.floors : null;
        if (editor == null || floors == null || floors.Count == 0)
        {
            return;
        }

        floor = Math.Max(0, Math.Min(floor, floors.Count - 1));
        if (editor.playMode)
        {
            editor.selectedFloorCached = floor;
            return;
        }

        if (floors[floor] != null && !(editor.selectedFloors.Count == 1 && editor.selectedFloors[0] == floors[floor]))
        {
            editor.SelectFloor(floors[floor], cameraJump: false);
        }
    }

    /// <summary>编辑器里回到编辑（同试玩中按 Esc，scnEditor.SwitchToEditMode）；不在试玩时什么都不做。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void BackToEditing()
    {
        if (InEditorPlaytest())
        {
            scnEditor.instance.SwitchToEditMode();
        }
    }

    /// <summary>
    /// 这一局的倍速：正式游玩是速度挑战的倍速（GCS.currentSpeedTrial）；编辑器里那个一直是 1，试玩速度存在 scnEditor.playbackSpeed
    /// （按住 Ctrl 试玩时是设置里的快捷试玩速度，歌曲 pitch 按它算）。
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static float PlaySpeed() => ADOBase.isLevelEditor && scnEditor.instance != null ? scnEditor.instance.playbackSpeed : GCS.currentSpeedTrial;

    /// <summary>
    /// 不死模式（scrController.noFail）：正式游玩时控制器进场景时读自制关卡选关界面的「不死」选项（GCS.useNoFail，只在 Awake 读一次，重开不再读），
    /// 编辑器里由不死按钮直接切换它。漏按、过载不死，星球自己走到下一块。
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool NoFail() => scrController.instance != null && scrController.instance.noFail;

    /// <summary>设这个场景里控制器的不死模式（回放照录制时的设，结束后还原；不改选关界面的选项）。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void SetNoFail(bool on)
    {
        var controller = scrController.instance;
        if (controller != null)
        {
            controller.noFail = on;
        }
    }

    /// <summary>自动播放开着（编辑器里按 A 或点自动播放按钮；RDC.auto）：这时星球自己走，没有按键，不录制，回放时先关掉。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool AutoPlay() => RDC.auto;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void SetAutoPlay(bool on) => RDC.auto = on;

    /// <summary>
    /// 载入一个自制关卡（播回放库里别的关卡的回放用）：同自制关卡选关界面开始一关的做法（scrController.LoadCustomLevel，
    /// 擦黑后进 scnGame），先把速度试炼、练习模式、检查点清回原速从头。没有 scrController 的场景直接让 scrLoader 换场景。
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void LoadCustomLevel(string levelPath)
    {
        GCS.speedTrialMode = false;
        GCS.practiceMode = false;
        GCS.nextSpeedRun = 1f;
        GCS.checkpointNum = 0;
        GCS.customLevelIndex = 0;
        GCS.internalLevelName = null; // 刚玩过官方关卡时还留着它的编号，scnGame 会优先载入编号对应的关卡
        if (ADOBase.audioManager != null)
        {
            ADOBase.audioManager.StopLoadingMP3File();
        }

        var controller = scrController.instance;
        if (controller != null)
        {
            controller.LoadCustomLevel(levelPath);
            return;
        }

        GCS.sceneToLoad = "scnGame";
        GCS.customLevelPaths = new[] { levelPath };
        ADOBase.loader.LoadSceneWithTransition(WipeDirection.StartsFromRight);
    }

    /// <summary>
    /// 这是游戏自带或 DLC 的关卡编号（「世界-关卡」，如 CETX-X），不是关卡文件：这类关卡进 scnGame 时 customLevel 也不为空，
    /// 录下的 LevelPath 就是这个编号（2026-12-09 用户实测：从菜单观看时按文件找不到）。
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool IsInternalLevel(string id)
    {
        var dash = id.IndexOf('-');
        if (dash <= 0 || id.IndexOfAny(new[] { '/', '\\', ':' }) >= 0 || !WorldData.dict.ContainsKey(id.Substring(0, dash)))
        {
            return false;
        }

        return scrController.IsWorldAndLevelInternalLevel(id);
    }

    /// <summary>
    /// 载入游戏自带或 DLC 的关卡（同游戏自己的选关：scrController.EnterLevel，原速、不是练习模式、从头开始）。
    /// 没有 scrController 的场景照它的做法直接设好编号、换场景。
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void LoadInternalLevel(string id)
    {
        GCS.checkpointNum = 0;
        if (ADOBase.audioManager != null)
        {
            ADOBase.audioManager.StopLoadingMP3File();
        }

        var controller = scrController.instance;
        if (controller != null)
        {
            controller.EnterLevel(id);
            return;
        }

        GCS.speedTrialMode = false;
        GCS.practiceMode = false;
        GCS.nextSpeedRun = 1f;
        GCS.customLevelPaths = null;
        GCS.customLevelIndex = 0;
        GCS.internalLevelName = id;
        GCS.sceneToLoad = "scnGame";
        ADOBase.loader.LoadSceneWithTransition(WipeDirection.StartsFromRight);
    }

    private static FieldInfo? _waitCountField;

    private static bool _waitCountMissing;

    private static List<(object Input, bool Active)>? _lockedInputs;

    /// <summary>
    /// 游戏开始等「按任意键开始」的次数（scrController 的私有字段 waitForStartCoCallCount，每重置一次关卡加一）；读不到时 −1。
    /// 回放用它判断一次重开是不是真的把关卡重置好了（见 ReplayPlayer.ResetStarted）。
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int WaitForStartCount()
    {
        var controller = scrController.instance;
        if (_waitCountMissing || controller == null)
        {
            return -1;
        }

        _waitCountField ??= typeof(scrController).GetField("waitForStartCoCallCount", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        if (_waitCountField == null || _waitCountField.FieldType != typeof(int))
        {
            _waitCountMissing = true;
            return -1;
        }

        return (int)_waitCountField.GetValue(controller);
    }

    /// <summary>
    /// 清掉游戏记的「正按着的键」（AsyncInputManager.keyMask 等）。游戏只在一个键不在「按着」里时才认它的按下；
    /// 回放扔掉了玩家按键的松开事件、或者停在某个键按着时，这个键会一直算按着，之后同一个键的按下都不算（漏一下就会冲过去死掉）。
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ClearHeldKeys() => AsyncInputManager.ClearKeys();

    /// <summary>
    /// 回放中只让异步键盘（注入的按键）算数：鼠标、手柄游戏另外读（RDInput 的其他输入类型，不经过异步队列），
    /// 回放中关掉，结束时还原成原来的样子（2026-12-09 用户：回放时点鼠标、按键盘会导致死亡）。键盘的普通输入在异步输入下本来就关着。
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void LockOtherInputs(bool locked)
    {
        if (locked)
        {
            if (_lockedInputs != null || RDInput.inputs == null)
            {
                return;
            }

            _lockedInputs = new List<(object Input, bool Active)>();
            foreach (var input in RDInput.inputs)
            {
                if (input == null || input is RDInputType_AsyncKeyboard)
                {
                    continue;
                }

                _lockedInputs.Add((input, input.isActive));
                input.isActive = false;
            }
        }
        else if (_lockedInputs != null)
        {
            foreach (var (input, active) in _lockedInputs)
            {
                ((RDInputType)input).isActive = active;
            }

            _lockedInputs = null;
        }
    }

    /// <summary>
    /// 收起「按任意键开始」那行大字（游戏开局时 WaitForStartCo 自己会收；回放重开完成时再收一次兜底，
    /// 2026-12-09 用户：回放已经在播，这行字还一直悬在屏幕上）。HideText 只是把字清空，重复调没有影响。
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void HidePressToStart()
    {
        var ui = scrUIController.instance;
        if (ui == null || ui.txtPressToStart == null)
        {
            return;
        }

        var press = ui.txtPressToStart.GetComponent<scrPressToStart>();
        if (press != null)
        {
            press.HideText();
        }
    }

    /// <summary>
    /// 刚载入的关卡可以开始重演了：砖块都已生成、关卡不在载入中（scnGame.isLoading，开局等待开始后才清掉）、这一关的歌已经读好。
    /// 游戏读歌是后台协程，开局等玩家按键时不等歌读完（人按键要一两秒，歌早就好了）；回放原来一进关卡就重开、替玩家按开始，
    /// 音乐排在歌读好之前，重开又让游戏再读一遍歌、可能把正在用的那份放掉（2026-12-09 用户：第一次进入没有音乐，背景音乐卡死）。
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool LevelReady()
    {
        if (ADOBase.lm == null || ADOBase.lm.listFloors == null || ADOBase.lm.listFloors.Count <= 1)
        {
            return false;
        }

        var level = ADOBase.customLevel;
        return (level == null || !level.isLoading) && SongReady();
    }

    /// <summary>这一关的歌读好了（关卡没有歌时也算好了）。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool SongReady()
    {
        var level = ADOBase.customLevel;
        if (level != null && level.levelData != null && string.IsNullOrEmpty(level.levelData.songFilename))
        {
            return true;
        }

        var conductor = scrConductor.instance;
        var clip = conductor != null && conductor.song != null ? conductor.song.clip : null;
        return clip != null && clip.loadState != UnityEngine.AudioDataLoadState.Loading && clip.loadState != UnityEngine.AudioDataLoadState.Failed;
    }

    /// <summary>
    /// 歌曲音源现在的样子（2026-12-14 用户：看回放时有时没有音乐）：有没有歌、在不在放、全局声音暂停没有、播放位置和按游戏进度它该在的位置，
    /// 以及写日志用的一行详情。游戏的进度按音频时钟算（不看歌放没放），所以音乐没了回放照样走，只能这样查。
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static (bool HasClip, bool Playing, bool ListenerPaused, double Time, double Expected, double Length, double Volume, double LevelVolume, string Detail) Music()
    {
        var conductor = scrConductor.instance;
        var song = conductor != null ? conductor.song : null;
        if (conductor == null || song == null)
        {
            return (false, false, UnityEngine.AudioListener.pause, 0, 0, 0, 0, 0, "conductor=null"); // 日志里的详情用英文字段名：只写日志、不给玩家看
        }

        var clip = song.clip;
        var expected = ExpectedSongTime(conductor);
        var detail = (clip == null ? "clip=null" : $"clip={clip.name} length={clip.length:0.##}s loadType={clip.loadType} loadState={clip.loadState}")
            + $" isPlaying={song.isPlaying} time={song.time:0.###} expected={expected:0.###} pitch={song.pitch:0.###} volume={song.volume:0.##} mute={song.mute}"
            + $" enabled={song.isActiveAndEnabled} listenerPause={UnityEngine.AudioListener.pause} listenerVolume={UnityEngine.AudioListener.volume:0.##}"
            + $" levelVolume={LevelVolume():0.##} startVolume={(scrController.instance != null ? scrController.instance.startVolume : -1):0.##}";
        return (clip != null, song.isPlaying, UnityEngine.AudioListener.pause, song.time, expected, clip != null ? clip.length : 0, song.volume, LevelVolume(), detail);
    }

    /// <summary>这一关设的歌曲音量（0–1）：关卡设置里的音量，游戏载入关卡时照它设歌曲音源的音量（scrConductor.SetupConductorWithLevelData）。读不到时 1。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static float LevelVolume()
    {
        var data = ADOBase.customLevel != null ? ADOBase.customLevel.levelData : null;
        return data != null ? data.volume * 0.01f : 1f;
    }

    /// <summary>
    /// 修正从检查点开局的淡入目标音量（scrController.startVolume）：是 0、这一关的音量又不是 0 时改成关卡音量，返回改没改。
    /// 游戏每次开局在 WaitForStartCo 里先 scrConductor.Start() 记下歌曲这时的音量当 startVolume，再 Start_Rewind()：从检查点开局时把音量清零，
    /// 倒计时里从 0 淡到 startVolume（scrController.Checkpoint_Update），结束时设成 startVolume。载入关卡后游戏停在「按任意键开始」等第一次开局，
    /// 回放这时又从检查点重开一次，两次开局一起被回放替按的那一下放行：前一次按检查点把音量清零，后一次再记下的 startVolume 就是 0，
    /// 这一局（和之后在这一关里从检查点开局的每一局）一直没有声音（2026-12-14 用户录到：从回放库打开、直接从死亡前几秒开始的回放没有音乐）。
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool FixStartVolume()
    {
        var controller = scrController.instance;
        var level = LevelVolume();
        if (controller == null || controller.startVolume > Core.MusicCheck.SilentVolume || level <= Core.MusicCheck.SilentVolume)
        {
            return false;
        }

        controller.startVolume = level;
        return true;
    }

    /// <summary>歌曲音源在放、音量却是 0 时恢复成关卡音量（开局音量也一起改，见 <see cref="FixStartVolume"/>）。返回有没有动。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool RestoreSongVolume()
    {
        var song = scrConductor.instance != null ? scrConductor.instance.song : null;
        var level = LevelVolume();
        if (song == null || song.volume > Core.MusicCheck.SilentVolume || level <= Core.MusicCheck.SilentVolume)
        {
            return false;
        }

        FixStartVolume();
        song.volume = level;
        return true;
    }

    /// <summary>
    /// 按游戏现在的进度，歌曲音源该放到哪（秒）：和游戏自己核对音画同步的算法一样（scrConductor.DesyncFix：
    /// 歌曲位置 + 倒计时 = 进度 + 输入偏移 × pitch + 关卡偏移）。
    /// </summary>
    private static double ExpectedSongTime(scrConductor conductor) =>
        conductor.songposition_minusi + (scrConductor.calibration_i * conductor.song.pitch) + conductor.addoffset
        - (conductor.separateCountdownTime ? conductor.crotchetAtStart * conductor.adjustedCountdownTicks : 0);

    /// <summary>
    /// 让歌曲从按游戏进度该在的位置接着放（回放里查到音乐没在放、或位置差得多时）。只动音源和全局声音暂停，
    /// 不动游戏的时间基准（星球、判定、注入的按键都按它走，改了会错开）。返回有没有动。
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool ResumeMusic()
    {
        var conductor = scrConductor.instance;
        var song = conductor != null ? conductor.song : null;
        if (conductor == null || song == null || song.clip == null)
        {
            return false;
        }

        UnityEngine.AudioListener.pause = false;
        var time = ExpectedSongTime(conductor);
        if (time < 0 || time >= song.clip.length - 0.05)
        {
            return false; // 还没到歌开始的地方，或者歌已经放完（关卡比歌长）
        }

        song.time = (float)time;
        if (!song.isPlaying)
        {
            song.Play();
        }

        return true;
    }

    /// <summary>换算时间戳要用的四个量：offsetTick、dspTimeSongPosZero、输入偏移（秒）、歌曲 pitch。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static (long Offset, double Zero, double Calibration, double Pitch) Clock()
    {
        var conductor = scrConductor.instance;
        return (AsyncInputManager.offsetTick, conductor.dspTimeSongPosZero, scrConductor.calibration_i, conductor.song.pitch);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static long FrameTick() => AsyncInputManager.currFrameTick;

    /// <summary>歌曲进度（和砖块 entryTime 同一时间轴，已扣输入偏移）。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static double SongPosition() => scrConductor.instance.songposition_minusi;

    /// <summary>这一时刻按下、松开的键（ProcessKeyInputs 开头读）。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ReadKeyMasks(List<(int Key, string Label, bool Down)> into)
    {
        foreach (var key in AsyncInputManager.keyDownMask)
        {
            into.Add((key.key, key.label.ToString(), true));
        }

        foreach (var key in AsyncInputManager.keyUpMask)
        {
            into.Add((key.key, key.label.ToString(), false));
        }
    }

    /// <summary>扔掉玩家这一帧的真实按键（回放中）。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int DrainKeyQueue()
    {
        var count = 0;
        while (AsyncInputManager.keyQueue.TryDequeue(out _))
        {
            count++;
        }

        return count;
    }

    /// <summary>把一个录下的按键按指定时间戳放进游戏的异步输入队列，游戏照常处理。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void EnqueueKey(long tick, bool down, int key, string label)
    {
        // SkyHookEvent 是只读结构体、没有公开构造函数：装箱后用反射写字段再拆箱
        var fields = _eventFields ??= new[]
        {
            typeof(SkyHookEvent).GetField("TimeSec"),
            typeof(SkyHookEvent).GetField("TimeSubsecNano"),
            typeof(SkyHookEvent).GetField("Type"),
            typeof(SkyHookEvent).GetField("Label"),
            typeof(SkyHookEvent).GetField("Key"),
        };
        var relative = tick - EpochTicks;
        object boxed = default(SkyHookEvent);
        fields[0].SetValue(boxed, relative / ReplayTimingTicks);
        fields[1].SetValue(boxed, (uint)(relative % ReplayTimingTicks * 100));
        fields[2].SetValue(boxed, down ? SkyHook.EventType.KeyPressed : SkyHook.EventType.KeyReleased);
        fields[3].SetValue(boxed, Enum.TryParse<KeyLabel>(label, out var parsed) ? parsed : KeyLabel.Unknown);
        fields[4].SetValue(boxed, (ushort)key);
        AsyncInputManager.keyQueue.Enqueue((SkyHookEvent)boxed);
    }

    private const long ReplayTimingTicks = 10_000_000;

    /// <summary>
    /// 从第 floor 块砖、按 speed 倍速重开这一关（游戏死后按键重开走的同一条路：擦黑、重置场景、从检查点开始）。rebuild 时一定重建砖块
    /// （暂停菜单里「重新开始」走的路）。
    /// 倍速和这一局不同时重建砖块（返回 true）：不重建的话游戏只换歌曲 pitch，砖块按 pitch 换算的时间（entryTimePitchAdj）还是旧倍速的，
    /// 打击声、倒计时、星球转动都按它排（2026-12-09 用户：回放切换倍率后打击声音对不上）。游戏自己换倍速（速度挑战下一轮、暂停菜单重开）也重建。
    /// 练习模式下游戏重开时不拿 nextSpeedRun 换倍速（ResetCustomLevel 里只在不是练习模式时 currentSpeedTrial = nextSpeedRun），
    /// 照游戏自己换练习速度的做法直接写 currentSpeedTrial、速度变了就重建砖块（scrController.SetPracticeMode、PracticeTimeline.SetPositions）。
    /// 原来只写 nextSpeedRun，练习模式里回放的倍速按钮无效，控制栏写的倍速和实际不符（2026-12-14 验收）。
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool Restart(int floor, float speed, bool rebuild = false)
    {
        if (ADOBase.isLevelEditor && scnEditor.instance is { } editor)
        {
            return RestartInEditor(editor, floor, speed, rebuild);
        }

        GCS.checkpointNum = floor;
        GCS.nextSpeedRun = speed;
        var practiceChanged = SetPracticeSpeed(speed); // 先写：rebuild 为真时也要换练习速度
        var remake = rebuild || practiceChanged || SpeedChanges();
        var controller = scrController.instance;
        controller.StartCoroutine(controller.ResetCustomLevel(remake));
        return remake;
    }

    /// <summary>
    /// 编辑器里重开（2026-12-14 用户：回放要支持关卡编辑器里的关卡）。不换场景，编辑器里没保存的改动都在。
    /// 开始、对齐、换倍速（要重建砖块的）照编辑器自己开始试玩的做法：试玩中先回到编辑（同 Esc，scnEditor.SwitchToEditMode），选中起点的砖再试玩
    /// （同选中一块砖后按 P，scnEditor.Play：重做砖块、关卡事件只套一遍，没有「按任意键开始」），录制就是这样开始的。
    /// 不用 scrController.ResetCustomLevel(remakeFloors: true)：编辑器里它重做砖块时把关卡事件套两遍（RemakePath 和 FinishCustomLevelLoading 各一遍），
    /// 2026-12-14 用户实测在编辑器里从头重演，注入的按键游戏都收到了却一下都不判定，星球在第 0 块漏按死掉；同一份回放从主菜单打开能正常看。
    /// 只跳转（不重建、倍速不变）走游戏死后按键重开的路（ResetCustomLevel()，编辑器里当场重开）。
    /// </summary>
    private static bool RestartInEditor(scnEditor editor, int floor, float speed, bool rebuild)
    {
        var speedChanged = Math.Abs(editor.playbackSpeed - speed) > 1e-3f;
        if (editor.playMode && !rebuild && !speedChanged)
        {
            GCS.checkpointNum = Math.Max(0, Math.Min(floor, editor.floors.Count - 1));
            var controller = scrController.instance;
            controller.StartCoroutine(controller.ResetCustomLevel());
            return false;
        }

        if (editor.playMode)
        {
            editor.SwitchToEditMode(); // 会重做砖块，下面要重新取
        }

        var floors = editor.floors;
        floor = Math.Max(0, Math.Min(floor, floors.Count - 1));
        editor.selectedFloors.Clear();
        editor.selectedFloors.Add(floors[floor]);
        editor.Play();
        if (Math.Abs(editor.playbackSpeed - speed) > 1e-3f)
        {
            SetEditorSpeed(editor, floor, speed);
        }

        return true;
    }

    /// <summary>
    /// 刚开始试玩后换成回放的倍速：scnEditor.Play 按有没有按着 Ctrl 设试玩速度（playbackSpeed），回放的倍速只能开始后再改。
    /// 照游戏死后重开的做法不重做砖块（scnGame.ResetScene / Play 不带重建），中间按新倍速重算砖块时间：
    /// 重置场景时歌曲 pitch 按 playbackSpeed 重设（scrConductor.SetupConductorWithLevelData），砖块按 pitch 换算的时间（entryTimePitchAdj，
    /// 打击声、倒计时按它排）由 scrLevelMaker.CalculateFloorEntryTimes 重算，和游戏重建砖块时算的一样。
    /// </summary>
    private static void SetEditorSpeed(scnEditor editor, int floor, float speed)
    {
        editor.playbackSpeed = speed;
        var level = ADOBase.customLevel;
        level.ResetScene(isResetCustomLevel: false);
        ADOBase.lm.CalculateFloorEntryTimes();
        GCS.checkpointNum = floor;
        level.Play(floor, remakeFloors: false);
    }

    /// <summary>现在所在的地方（场景、游戏记的自制关卡文件和官方关卡编号）：回放为播别的关卡载入它之前记下，退出时回到这里。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static ReplayOrigin CurrentPlace() => new(ADOBase.sceneName ?? string.Empty, GCS.customLevelPaths, GCS.internalLevelName);

    /// <summary>
    /// 让关卡停住，照游戏暂停菜单里点退出时的样子（那时游戏是暂停着的，控制器停着）：不停住的话擦黑、换场景期间星球冲过去死掉，
    /// 走一遍死亡流程（2026-12-09 日志：离开关卡时「显示关卡（Fail）」）。不弹暂停菜单；新场景的控制器载入时会把这些都还原。
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Freeze()
    {
        var controller = scrController.instance;
        if (controller == null)
        {
            return;
        }

        controller.paused = true;
        controller.audioPaused = true;
        controller.enabled = false;
        UnityEngine.Time.timeScale = 0f;
    }

    /// <summary>
    /// 回到回放前所在的地方（<see cref="CurrentPlace"/>）：菜单、选关界面、自制关卡列表等场景直接换回那个场景，并把游戏记的关卡还原成当时的；
    /// 回放前在别的关卡里时，按那一关离开（scrController.QuitToMainMenu：自制关卡回自制关卡列表，官方关卡回选关）。
    /// 原来一律调 QuitToMainMenu：从官方选关界面看自制关卡的回放，退出后进了没打开过的自制关卡列表，按什么都没有反应（2026-12-09 用户）。
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void LeaveTo(ReplayOrigin origin)
    {
        GCS.customLevelPaths = origin.LevelPaths;
        GCS.internalLevelName = origin.InternalLevel;
        var controller = scrController.instance;
        if (origin.Scene.Length == 0 || origin.Scene == "scnGame")
        {
            controller.QuitToMainMenu();
            return;
        }

        if (ADOBase.audioManager != null)
        {
            ADOBase.audioManager.StopLoadingMP3File();
        }

        controller.exitingToMainMenu = true;
        GCS.currentSpeedTrial = 1f;
        ADOBase.loader.LoadSceneWithTransition(WipeDirection.StartsFromRight, origin.Scene);
    }

    /// <summary>离开关卡后游戏的状态（日志用：再出现换了场景后按键没反应时，看是哪一项没还原）。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string InputState()
    {
        var controller = scrController.instance;
        var keyboard = RDInput.keyboardInput;
        var async = RDInput.asyncKeyboard;
        return string.Format(System.Globalization.CultureInfo.InvariantCulture,
            "scene={0} timeScale={1} audioPause={2} paused={3} enabled={4} state={5} exiting={6} focused={7} asyncManager={8} asyncKeyboard={9} keyboard={10} keysHeld={11}",
            ADOBase.sceneName, UnityEngine.Time.timeScale, UnityEngine.AudioListener.pause,
            controller != null && controller.paused, controller != null && controller.enabled, controller != null ? State() : "-",
            controller != null && controller.exitingToMainMenu, UnityEngine.Application.isFocused, AsyncInputManager.isActive,
            async != null && async.isActive, keyboard != null && keyboard.isActive, AsyncInputManager.keyMask.Count);
    }

    /// <summary>下一局的倍速和这一局不同（重开时游戏会换歌曲 pitch，砖块时间要跟着重算）。只看关卡里的重开，练习模式游戏不换倍速（见 <see cref="SetPracticeSpeed"/>）。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool SpeedChanges() => ADOBase.isScnGame && !GCS.practiceMode && Math.Abs(GCS.nextSpeedRun - GCS.currentSpeedTrial) > 1e-3f;

    /// <summary>
    /// 练习模式（GCS.practiceMode）下把这一关的速度设成 speed：游戏的练习速度就是 currentSpeedTrial（练习时间轴上的百分比，
    /// 歌曲 pitch、判定窗口都按它算），由游戏直接写、再重建砖块重开（scrController.SetPracticeMode、PracticeTimeline.SetPositions）。
    /// 返回速度变了没有（变了要重建砖块）；不在练习模式时什么都不做。
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool SetPracticeSpeed(float speed)
    {
        if (!ADOBase.isScnGame || !GCS.practiceMode || Math.Abs(GCS.currentSpeedTrial - speed) <= 1e-3f)
        {
            return false;
        }

        GCS.currentSpeedTrial = speed;
        return true;
    }

    /// <summary>在练习模式里（回放结束时用：练习速度要另外还原，见 ReplayPlayer.Stop）。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool PracticeMode() => ADOBase.isScnGame && GCS.practiceMode;

    /// <summary>
    /// 砖块按 pitch 换算的时间和现在歌曲 pitch 的最大偏差（毫秒）。打击声、倒计时、星球转动按它排，应为 0；
    /// 不为 0 说明换了倍速、砖块时间没跟着重算，打击声会按旧倍速响。
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static (double Pitch, double DriftMs) PitchDrift()
    {
        var pitch = (double)scrConductor.instance.song.pitch;
        var floors = ADOBase.lm.listFloors;
        var max = 0.0;
        for (var i = 1; i < floors.Count; i++)
        {
            max = Math.Max(max, Math.Abs(floors[i].entryTimePitchAdj - (floors[i].entryTime / pitch)));
        }

        return (pitch, max * 1000);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static (int Checkpoint, float NextSpeed, float CurrentSpeed) SpeedState() => (GCS.checkpointNum, GCS.nextSpeedRun, GCS.currentSpeedTrial);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void RestoreSpeedState(int checkpoint, float nextSpeed)
    {
        GCS.checkpointNum = checkpoint;
        GCS.nextSpeedRun = nextSpeed;
    }

    /// <summary>
    /// 暂停或继续。编辑器里照它自己试玩中暂停的做法（scnEditor.Update）同时记下 pausedInPlayMode：只切游戏的暂停时编辑器以为回到了编辑，
    /// 显示编辑界面、接管快捷键和鼠标，Esc 也不再退出试玩。
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool TogglePause()
    {
        var controller = scrController.instance;
        if (ADOBase.isLevelEditor && scnEditor.instance is { } editor)
        {
            editor.pausedInPlayMode = !controller.paused;
            if (editor.buttonAuto != null)
            {
                editor.buttonAuto.interactable = !editor.pausedInPlayMode;
            }
        }

        return controller.TogglePauseGame();
    }

    /// <summary>
    /// 确实解除暂停再重开：游戏在擦黑、载入的几帧里不理暂停切换（TogglePauseGame 开头几条直接返回），这时照它解除暂停的做法补齐。
    /// 在暂停里重开的话，控制器停着（enabled = false）、声音停着（AudioListener.pause），重开后不动，再继续时音乐也排不上
    /// （2026-12-09 用户：暂停时跳到上一处失误后不能继续播放，再按一下能播了，但是音乐没了）。
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void EnsureUnpaused()
    {
        var controller = scrController.instance;
        if (controller == null || !controller.paused)
        {
            return;
        }

        if (ADOBase.isLevelEditor && scnEditor.instance is { } editor)
        {
            // 编辑中本来就停着，不能放开；试玩里暂停的照编辑器的做法继续
            if (editor.playMode)
            {
                TogglePause();
            }

            return;
        }

        controller.TogglePauseGame();
        if (controller.paused)
        {
            controller.paused = false;
            controller.audioPaused = false;
            controller.enabled = true;
            UnityEngine.Time.timeScale = 1f;
        }
    }

    /// <summary>当前关卡的路径、游戏的关卡标识、显示用的名字。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static (string Path, string Hash, string Title) Level()
    {
        var level = ADOBase.customLevel;
        var data = level.levelData;
        var path = level.levelPath ?? string.Empty;
        // 关卡标识（LevelData.Hash）由作者、曲师、曲名算出，三样都没填时游戏每取一次都往日志写一条错误、返回 null：这时直接当作没有
        var hash = string.IsNullOrEmpty(data.author) && string.IsNullOrEmpty(data.artist) && string.IsNullOrEmpty(data.song) ? string.Empty : data.Hash ?? string.Empty;
        // 曲名、曲师都没填时用歌曲文件名（见 LevelTitle，2026-12-14 用户：编辑器里做到一半的关卡回放没有名字）
        return (path, hash, Core.ReplayRecording.JoinTitle(data.artist, Core.LevelTitle.SongOrFiles(data.song, data.artist, data.songFilename, path)));
    }

    /// <summary>一局结束时：歌曲时间、这一关几块砖、游戏算的准确率（0–1）、最后一块砖的时间（进度条总长）。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static (double EndT, int FloorCount, double Accuracy, double SongLength) EndInfo()
    {
        var floors = ADOBase.lm != null ? ADOBase.lm.listFloors : null;
        var count = floors?.Count ?? 0;
        var length = count > 0 && floors![count - 1] != null ? floors[count - 1].entryTime : 0;
        var manager = scrController.instance.mistakesManager;
        return (scrConductor.instance.songposition_minusi, count, manager != null ? manager.percentAcc : 0, length);
    }

    /// <summary>第 floor 块砖现在在世界里的位置（移动轨道的事件会动它）；没有这块砖时 null。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static UnityEngine.Vector3? FloorPosition(int floor)
    {
        var floors = ADOBase.lm != null ? ADOBase.lm.listFloors : null;
        if (floors == null || floor < 0 || floor >= floors.Count || floors[floor] == null)
        {
            return null;
        }

        return floors[floor].transform.position;
    }

    /// <summary>
    /// 回放跳转、对齐时能不能从这块砖重开（2026-12-14 用户：要考虑游戏里各种特殊砖）。不从这几种砖重开，往前找：
    /// 自由区里的砖（freeroam，星球自由走、按方向落砖，不按轨道）、中旋砖（midSpin，星球一经过就自己转过去）、长按砖（holdLength ≥ 0：
    /// 从长按上开始时游戏另有处理（scrPlayer.HitHoldFloorsIfStartedAtHold、SwitchChosen 里检查点就在这块砖时不判长按），
    /// 而回放重开时把落到这块砖的那一下按下跳过了，录制里之后的松开对不上）。读不到砖时不拦。
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool CanRestartAt(int floor)
    {
        var floors = ADOBase.lm != null ? ADOBase.lm.listFloors : null;
        if (floors == null || floor < 0 || floor >= floors.Count || floors[floor] == null)
        {
            return true;
        }

        var f = floors[floor];
        return !f.freeroam && !f.midSpin && f.holdLength < 0;
    }

    /// <summary>两颗星球现在的世界坐标（第一位玩家），日志对照砖块位置用；读不到时 null。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static (UnityEngine.Vector3 Red, UnityEngine.Vector3 Blue)? PlanetPositions()
    {
        var system = scrController.instance != null && scrController.instance.playerOne != null ? scrController.instance.playerOne.planetarySystem : null;
        return system != null && system.planetRed != null && system.planetBlue != null
            ? (system.planetRed.transform.position, system.planetBlue.transform.position)
            : null;
    }

    /// <summary>星球现在站的砖。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int CurrentFloor()
    {
        var floor = scrController.instance.currFloor;
        return floor != null ? floor.seqID : -1;
    }
}
