using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace RhythmHint;

/// <summary>
/// 验收打歌画面的几步（格式见 docs/自动截图测试.md）：set（只在内存里改设置）、playLevel（载入关卡、自动播放、开局后截图）、
/// stopLevel（停住关卡、关掉自动播放）、openReplay（播回放库里最近一局后截图），以及为它们装的两个补丁：
/// 游戏存档不落盘（自动播放的局、回放都不能改玩家的存档）、替玩家按「任意键开始」（游戏的按键被挡着）。
/// 自动播放的局本来就不录回放（ReplayController 的规矩）；回放库、帧记录文件夹结束前另外还原一遍（AutoShot.Folders.cs）。
/// </summary>
internal static partial class AutoShot
{
    private static bool _savesBlocked;      // 挡住游戏存档的补丁装上了
    private static bool _startPatched;      // 替玩家开始、扔掉真实按键的两个补丁装上了
    private static bool _pressStart;        // 正在替玩家按「任意键开始」
    private static bool _gameRunning;       // playLevel 开始了一局、还没停住：不强制 GameInputBlock.Capturing（见 EndOfFrames）
    private static int _blockedGameSaves;
    private static bool? _autoBefore;       // 打开自动播放前游戏的开关（关掉时还原成它）
    private static bool _frozen;            // 关卡被停住了（stopLevel、playLevel 收尾）

    // ---------- 补丁 ----------

    /// <summary>装打歌要用的两个补丁（Start 里静音之后调）。装不上时 playLevel、openReplay 会拒绝执行，别的步骤照常。</summary>
    private static void PatchPlay()
    {
        try
        {
            PatchGameSaves();
            _savesBlocked = true;
            Logger.Log("游戏存档不落盘：跳过 PlayerPrefsJson.Save（进度、成绩、尝试次数、游戏设置都不会写进存档）");
        }
        catch (Exception ex) when (ex is MissingMethodException or HarmonyException or ArgumentException or TypeLoadException or NullReferenceException or InvalidOperationException)
        {
            Logger.Warning($"挡住游戏存档的补丁装不上（{ex.GetType().Name}: {ex.Message}），这次不能用 playLevel、openReplay");
        }

        try
        {
            PatchStartPress();
            _startPatched = true;
        }
        catch (Exception ex) when (ex is MissingMethodException or HarmonyException or ArgumentException or TypeLoadException or NullReferenceException or InvalidOperationException)
        {
            Logger.Warning($"替玩家开始一局、扔掉真实按键的补丁装不上（{ex.GetType().Name}: {ex.Message}），这次不能用 playLevel");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void PatchGameSaves()
    {
        var target = AccessTools.Method(typeof(PlayerPrefsJson), "Save", Type.EmptyTypes)
            ?? throw new MissingMethodException(nameof(PlayerPrefsJson), "Save");

        // PlayerPrefsJson.Save()：游戏的存档文件（进度、成绩、尝试次数、游戏自己的设置）都由它写（Persistence.Save → WriteSaveToDisk → SaveAllFiles）。
        // 非补不可：自动截图会载入关卡、自动播放、播回放，游戏在暂停、死亡、通关、改设置时都会存一次档，自动截图不能改玩家的存档。
        // 只在自动截图时装，跳过写文件（内存里的不动）；结束时直接结束进程，不用卸
        Patcher().Patch(target, prefix: Hook(nameof(SkipGameSave)));
    }

    private static bool SkipGameSave()
    {
        if (++_blockedGameSaves == 1)
        {
            Logger.Log("拦下一次游戏存档（PlayerPrefsJson.Save）");
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void PatchStartPress()
    {
        var target = AccessTools.Method(typeof(scrPlayerManager), "AnyValidInputWasTriggered", Type.EmptyTypes)
            ?? throw new MissingMethodException(nameof(scrPlayerManager), "AnyValidInputWasTriggered");

        // scrPlayerManager.AnyValidInputWasTriggered()：关卡开始前「按任意键开始」（scrController.WaitForStartCo）一直等它。
        // 非补不可：自动截图挡着游戏的按键（GameInputBlock，设置窗口、回放的补丁也会把它压成 false），要开始一局只能替玩家按。
        // 排在所有后置补丁之后（Priority.Last），只在 playLevel 等开始的那几帧返回 true
        var hook = Hook(nameof(PressStartPostfix));
        hook.priority = Priority.Last;

        var input = AccessTools.Method(typeof(scrController), "UpdateInput", Type.EmptyTypes)
            ?? throw new MissingMethodException(nameof(scrController), "UpdateInput");

        // scrController.UpdateInput()：开了异步输入时，游戏每帧在这里取按键并推进星球（ProcessKeyInputs → scrPlayer.Simulated_PlayerControl_Update），
        // 自动播放的击打（HitAutoFloors）也在这里跑。前置补丁只清队列，保留游戏原本的更新。
        // 打关卡期间设置窗口关着时并不挡键盘，在游戏取按键之前把排队的真实按键扔掉（游戏窗口没有焦点时它自己也会扔，这里再保一道），
        // 自动截图打的关卡不受玩家在别的窗口打字影响。回放中不管（回放自己的补丁扔掉真实按键、放进录下的）
        Patcher().Patch(target, postfix: hook);
        var drop = Hook(nameof(DropRealKeys));
        drop.priority = Priority.First; // 先扔真按键，再放模拟的按键（EnterUpdateInput），最后经过 GameInputBlock 的过滤
        Patcher().Patch(input, prefix: drop);
    }

    private static void PressStartPostfix(ref bool __result)
    {
        if (_pressStart)
        {
            __result = true;
        }
    }

    private static void DropRealKeys()
    {
        if (!ReplayPlayer.Active)
        {
            DrainKeyQueue();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void DrainKeyQueue()
    {
        while (AsyncInputManager.keyQueue.TryDequeue(out _))
        {
        }
    }

    // ---------- set ----------

    /// <summary>
    /// 只在内存里改设置字段（设置不落盘，结束时不用还原）：{"field": 名字, "value": 值}，或者 {"values": {名字: 值, …}}。
    /// 支持 int、float、double、bool、string 和枚举（按名字或数字）。改完把数值夹回设置窗口的范围（Settings.Normalize），并让叠加层重排：
    /// 排键相关的 Overlay 每帧比 FingeringKey 自己会重排，外观类的绘制时直接读设置；这里再调一次 Overlay.RequestRebuild 兜底。
    /// </summary>
    private static IEnumerator SetSettings(JObject step, float settle)
    {
        var values = new List<(string Name, JToken Value)>();
        if (step["values"] is JObject many)
        {
            values.AddRange(many.Properties().Select(p => (p.Name, p.Value)));
        }

        if ((string?)step["field"] is { Length: > 0 } field)
        {
            values.Add((field, step["value"] ?? JValue.CreateNull()));
        }

        if (values.Count == 0)
        {
            Logger.Error("set 没有给 field 和 value（或 values）");
            Finish("failed");
            yield break;
        }

        var settings = Main.Settings;
        foreach (var (name, token) in values)
        {
            const string profile = nameof(Settings.ClassicProfile) + ".";
            var nested = name.StartsWith(profile, StringComparison.Ordinal);
            object? target = nested ? settings.ClassicProfile : settings;
            var info = target?.GetType().GetField(nested ? name.Substring(profile.Length) : name, BindingFlags.Instance | BindingFlags.Public);
            if (info == null || target == null)
            {
                Logger.Error($"set：设置里没有字段 {name}");
                Finish("failed");
                yield break;
            }

            var before = info.GetValue(target);
            var value = ToFieldValue(token, info.FieldType);
            info.SetValue(target, value);
            Logger.Log($"set：{name} {before} → {value}（只改内存，不落盘）");
        }

        var fixedFields = settings.Normalize();
        if (fixedFields.Count > 0)
        {
            Logger.Warning($"set：这些值超出设置窗口的范围，已修正：{string.Join("、", fixedFields)}");
        }

        Main.Overlay?.RequestRebuild();
        yield return Wait(settle);
    }

    /// <summary>脚本里的值换成字段的类型；不支持的类型、换不了的值抛异常（这一步失败，原因写进状态文件）。</summary>
    private static object ToFieldValue(JToken token, Type type)
    {
        if (type.IsEnum)
        {
            return token.Type == JTokenType.Integer ? Enum.ToObject(type, (int)token) : Enum.Parse(type, (string?)token ?? string.Empty, ignoreCase: true);
        }

        if (type == typeof(bool))
        {
            return (bool)token;
        }

        if (type == typeof(int))
        {
            return (int)token;
        }

        if (type == typeof(float))
        {
            return (float)token;
        }

        if (type == typeof(double))
        {
            return (double)token;
        }

        if (type == typeof(string))
        {
            return (string?)token ?? string.Empty;
        }

        throw new NotSupportedException("set does not support fields of type " + type.Name);
    }

    // ---------- playLevel / stopLevel ----------

    /// <summary>
    /// 载入一个自制关卡、打开自动播放（游戏自己的 RDC.auto，同编辑器里按 A）、替玩家按「任意键开始」，开局后按 shots 的秒数截图。
    /// 每次都重新载入（同一关也是），从头开始。stop 为真（默认）时截完停住关卡（同回放离开关卡前的做法）并关掉自动播放；
    /// 为假时接着跑，后面可以 set、wait、shot，最后用 stopLevel 停。自动播放从不失误，停住前也不会死、不会通关。
    /// </summary>
    private static IEnumerator PlayLevel(JObject step, string? official = null)
    {
        var path = official ?? ExpandPath(Text(step, "path", string.Empty));
        if (official == null && !File.Exists(path))
        {
            Logger.Error($"关卡文件不存在：{path}");
            Finish("failed");
            yield break;
        }

        if (!_savesBlocked || !_startPatched)
        {
            Logger.Error("playLevel 要先挡住游戏存档、能替玩家开始一局，补丁没装上（见开头的日志）");
            Finish("failed");
            yield break;
        }

        var timeout = Num(step, "timeout", 60);
        var autoplay = (bool?)step["autoplay"] ?? true;
        yield return LeaveEditorAndIntro();
        Main.Overlay?.CloseSettingsWindow();
        yield return Wait(0.3f);

        Unfreeze(); // 上一次停住的关卡先放开成暂停着，再让游戏换关卡（停住时时间为 0、控制器关着）
        var old = Controller();
        if (official == null) LoadLevel(path);
        else ReplayApi.LoadInternalLevel(official);
        yield return WaitFor(() => official == null ? WaitingToStart(path, old) :
            Controller() != null && !ReferenceEquals(Controller(), old) && EditorLayer.LevelPathNow() == official &&
            StateName() == "Start" && ReplayApi.LevelReady(), timeout);
        if (_waitProblem != null)
        {
            Logger.Error($"没等到关卡载入、停在开始前（{_waitProblem}，状态 {StateName()}）：{path}");
            Finish("failed");
            yield break;
        }

        var badge = (bool?)step["checkBadge"] == true;
        if (badge)
        {
            KeepFocus();
            yield return CheckBadge(inLevel: true);
        }

        // 模拟在开始前稍等，验证后台预排和立即开始两条路径。
        if (Num(step, "beforeStart", 0) > 0) yield return Wait(Num(step, "beforeStart", 0));
        if (autoplay)
        {
            _autoBefore ??= AutoPlayOn();
            SetAutoPlay(true);
        }

        _gameRunning = true;
        _pressStart = true;
        yield return WaitFor(() => StateName() is { Length: > 0 } state && state != "Start", 15);
        _pressStart = false;
        if (_waitProblem != null)
        {
            Logger.Error($"没能开始这一局（{_waitProblem}，状态 {StateName()}）");
            Finish("failed");
            yield break;
        }

        var startedAt = Time.realtimeSinceStartup;
        Logger.Log($"开始打这一关（{(autoplay ? "自动播放" : "没开自动播放")}，状态 {StateName()}）：{path}");
        foreach (var (at, name) in ParseShots(step, "play"))
        {
            while (Time.realtimeSinceStartup - startedAt < at)
            {
                yield return null;
            }

            yield return new WaitForEndOfFrame();
            Capture(name, new JObject
            {
                ["playTime"] = Math.Round(Time.realtimeSinceStartup - startedAt, 3),
                ["songTime"] = Math.Round(SongTime(), 3),
                ["state"] = StateName(),
            });
        }

        if (badge)
        {
            var overlay = Main.Overlay!;
            if (overlay.Current.Snapshot == null || overlay.Frame.LevelTier != overlay.Current.Snapshot.Tier)
                throw new InvalidOperationException("Unexpected badge during gameplay.");
            ReplayApi.TogglePause();
            yield return Wait(0.5f);
            QuitFromMenu();
            yield return WaitFor(() => !GameReader.TryGetLevel(out _, out _) && !ReplayApi.LevelReady(), 30);
            if (_waitProblem != null) throw new InvalidOperationException("Did not leave the level.");
            EndPlay();
            yield return Wait(2);
            yield return CheckBadge(inLevel: false);
        }
        else if ((bool?)step["stop"] ?? true)
        {
            StopLevel();
        }
    }

    /// <summary>在关卡开始前和退回菜单后切换演示键数，对照左上角与关卡快照。</summary>
    private static IEnumerator CheckBadge(bool inLevel)
    {
        var overlay = Main.Overlay!;
        var previous = DemoPlayer.PreviewKeys;
        yield return OpenSettings("keys", 1, 1.5f);
        var estimate = overlay.Current.Snapshot?.Estimate;
        if (inLevel ? estimate is not > 0 : estimate != null) throw new InvalidOperationException("Unexpected level snapshot.");
        foreach (var keys in new[] { 4, 6 })
        {
            KeyPicker.ShowInDemo(Main.Settings, keys);
            yield return Wait(0.8f);
            var frame = overlay.Frame;
            // 切换预览键数期间联网评级可能到达。估算不变，徽章应和此时的本关来源一致。
            var snapshot = overlay.Current.Snapshot;
            var tier = snapshot?.Tier;
            if (frame.Keys != keys || frame.DemoTier <= 0 || frame.LevelTier != tier || frame.DifficultyTier != (tier ?? frame.DemoTier)
                || snapshot?.Estimate != estimate || frame.Official != snapshot?.Difficulty.Official)
                throw new InvalidOperationException($"Unexpected {keys}K badge: level={tier}, demo={frame.DemoTier}, shown={frame.DifficultyTier}.");
            yield return Shot((inLevel ? "level-" : "menu-") + keys + "k");
        }
        DemoPlayer.PreviewKeys = previous;
        yield return CloseSettings(0.7f);
    }

    private static IEnumerator StopLevelStep(float settle)
    {
        StopLevel();
        yield return Wait(settle);
    }

    /// <summary>停住关卡（不弹暂停菜单、不死、不通关），关掉自动播放（还原成打开前的样子）。</summary>
    private static void StopLevel()
    {
        _gameRunning = false;
        if (InGame() && !_frozen)
        {
            FreezeLevel();
            _frozen = true;
            Logger.Log($"关卡已停住（状态 {StateName()}）");
        }

        EndAutoPlay();
    }

    /// <summary>结束时（还原之前）：不再替玩家开始，自动播放还原成打开前的样子。</summary>
    private static void EndPlay()
    {
        _pressStart = false;
        _gameRunning = false;
        EndAutoPlay();
    }

    private static void EndAutoPlay()
    {
        if (_autoBefore is { } before)
        {
            SetAutoPlay(before);
            _autoBefore = null;
            Logger.Log($"自动播放已还原成 {before}");
        }
    }

    // ---------- openReplay ----------

    /// <summary>
    /// 播回放库里最近一局（ReplayController.StartFile，同设置窗口回放库里点观看），开始播放后按 shots 的秒数截图。
    /// 回放库里没有回放、或者这一局播不了（录制时没开异步输入、游戏没开异步输入、回放的补丁缺失，回放会在屏幕上提示）时跳过，记一行。
    /// 回放里的死亡、通关不写成绩（回放自己的补丁），这里也挡着游戏存档。
    /// </summary>
    private static IEnumerator OpenReplay(JObject step)
    {
        if (!_savesBlocked)
        {
            Logger.Error("openReplay 要先挡住游戏存档，补丁没装上（见开头的日志）");
            Finish("failed");
            yield break;
        }

        var level = Text(step, "level", string.Empty);
        var latest = Core.ReplayLibrary.List(ReplayRecorder.ReplayFolder, level.Length > 0 ? int.MaxValue : 1)
            .FirstOrDefault(r => (r.LevelPath + r.Path).IndexOf(level, StringComparison.OrdinalIgnoreCase) >= 0 && r.EndT >= Num(step, "seek", 0));
        if (latest == null)
        {
            Logger.Log("回放库里没有回放，跳过 openReplay");
            yield break;
        }

        yield return LeaveEditorAndIntro();
        Main.Overlay?.CloseSettingsWindow();
        Unfreeze();
        yield return Wait(0.3f);
        if ((bool?)step["keepFocus"] == true)
        {
            KeepFocus(); // 后面要连续播的：窗口在屏幕外，失焦就会暂停
        }

        ReplayController.StartFile(latest.Path);
        var asked = Time.realtimeSinceStartup;
        var timeout = Num(step, "timeout", 60);
        while (!ReplayPlaying())
        {
            // 回放没接这一局（提示了原因，没在载入也没开始）：跳过。多等一会儿：电脑忙的时候载入前后会空出好几秒
            if (Time.realtimeSinceStartup - asked > 12 && !ReplayPlayer.Active && !ReplayController.Loading && !LoadingScreen.Active)
            {
                Logger.Warning($"回放没有开始（看屏幕上的提示：可能是录制时没开异步输入、游戏没开异步输入），跳过 openReplay：{latest.Path}");
                yield break;
            }

            if (Time.realtimeSinceStartup - asked > timeout)
            {
                Logger.Warning($"等了 {timeout} 秒回放还没开始播放，跳过 openReplay：{latest.Path}");
                yield break;
            }

            yield return null;
        }

        if (Num(step, "seek", -1) >= 0)
        {
            ReplayPlayer.SeekTo(Num(step, "seek", 0), true); // 跳到歌曲的这一秒并停住：从前一块砖重开，播到了才停，等它停稳
            var seekAt = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - seekAt < 1 || (!(ReplayPlaying() && ReplayPlayer.Paused) && Time.realtimeSinceStartup - seekAt < timeout))
            {
                yield return null;
            }
        }

        var startedAt = Time.realtimeSinceStartup;
        Logger.Log($"回放开始播放：{latest.Path}（{latest.DisplayTitle}）");
        foreach (var (at, name) in ParseShots(step, "replay"))
        {
            while (Time.realtimeSinceStartup - startedAt < at)
            {
                yield return null;
            }

            yield return new WaitForEndOfFrame();
            Capture(name, new JObject
            {
                ["playTime"] = Math.Round(Time.realtimeSinceStartup - startedAt, 3),
                ["songTime"] = Math.Round(SongTime(), 3),
                ["replay"] = latest.Path,
            });
        }
    }

    /// <summary>回放在正常播放：开着、不在重开等开始、没在载入、加载过渡已经揭开。</summary>
    private static bool ReplayPlaying() =>
        ReplayPlayer.Active && !ReplayPlayer.Busy && !ReplayController.Loading && !LoadingScreen.Active;

    /// <summary>脚本里的 shots：[{"at": 秒, "name": 名字}, …]，按秒数排好。</summary>
    private static List<(float At, string Name)> ParseShots(JObject step, string fallback) =>
        (step["shots"] as JArray ?? new JArray()).OfType<JObject>()
            .Select(s => (At: (float?)s["at"] ?? 0f, Name: (string?)s["name"] ?? fallback))
            .OrderBy(s => s.At).ToList();

    // ---------- 读写游戏（游戏类型只写在不内联的方法里） ----------

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object? Controller() => scrController.instance;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void LoadLevel(string path) => ReplayApi.LoadCustomLevel(path);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool AutoPlayOn() => ReplayApi.AutoPlay();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void SetAutoPlay(bool on) => ReplayApi.SetAutoPlay(on);

    /// <summary>在自制关卡里（正式游玩，不是编辑器）。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool InGame() => ADOBase.isScnGame && ADOBase.customLevel != null && !ADOBase.isLevelEditor && scrController.instance != null;

    /// <summary>状态机现在的状态（Start、Countdown、PlayerControl……）；换场景途中拿不到时为空串。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string StateName()
    {
        var controller = scrController.instance;
        if (controller == null)
        {
            return string.Empty;
        }

        var state = controller.stateMachine != null && controller.stateMachine.GetState() is States s ? s : controller.currentState;
        return state.ToString();
    }

    /// <summary>新载入的这一关（控制器换了一个）读好了，停在「按任意键开始」。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool WaitingToStart(string path, object? oldController)
    {
        var controller = scrController.instance;
        if (controller == null || ReferenceEquals(controller, oldController) || !InGame())
        {
            return false;
        }

        var levelPath = ADOBase.customLevel.levelPath;
        return levelPath != null && SameFile(levelPath, path) && ReplayApi.LevelReady() && StateName() == "Start";
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static double SongTime() => scrConductor.instance != null ? scrConductor.instance.songposition_minusi : 0;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void FreezeLevel() => ReplayApi.Freeze();

    /// <summary>
    /// 播回放前把停住的关卡放开成「暂停着」（时间照常走、控制器开着、仍是暂停）：回放要在这一关里重开时用游戏自己的协程，
    /// 停住（时间为 0、控制器关着）时可能等不到它走完。换别的关卡不受影响。
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Unfreeze()
    {
        if (!_frozen)
        {
            return;
        }

        _frozen = false;
        var controller = scrController.instance;
        if (controller != null)
        {
            controller.enabled = true;
            controller.paused = true;
        }

        Time.timeScale = 1f;
    }

    private static bool SameFile(string a, string b)
    {
        try
        {
            return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); // 不是合法路径：原样比
        }
    }
}
