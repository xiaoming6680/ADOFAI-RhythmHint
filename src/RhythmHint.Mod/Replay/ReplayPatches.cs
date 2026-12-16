using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;

namespace RhythmHint;

/// <summary>
/// 回放用到的 Harmony 补丁（2026-12-08 用户放开补丁限制，起因就是要做游戏内回放）。每个补丁单独装，装不上只关掉用到它的部分：
/// 录制要前四个，重演还要接下来四个，倍速再要最后三个。补丁只在回放中改游戏的行为（扔掉真实按键、注入录下的按键、暂停不弹菜单、不写成绩），
/// 平时只读，不改判定。
/// </summary>
internal static class ReplayPatches
{
    private const string HarmonyId = "RhythmHint.Replay";

    /// <summary>
    /// HarmonyLib.Harmony 的实例。字段用 object，Harmony 的类型只出现在不内联的方法里：Harmony 整个加载不了时只有那几个方法抛，
    /// 读 RecordReady 这些属性、调 Remove 都不受牵连。
    /// </summary>
    private static object? _harmony;

    /// <summary>录制用的补丁都装上了。</summary>
    public static bool RecordReady { get; private set; }

    /// <summary>重演用的补丁都装上了（含录制的）。</summary>
    public static bool PlayReady { get; private set; }

    /// <summary>
    /// 回放游戏自带、DLC 关卡要的补丁也装上了（这类关卡另有一套写成绩、写「继续」进度、记尝试次数的地方）；没装上时只播自制关卡。
    /// </summary>
    public static bool OfficialReady { get; private set; }

    /// <summary>倍速用的补丁（按录制结果判定、倍速下不过载）也装上了；没装上时回放只能原速。</summary>
    public static bool ForceReady { get; private set; }

    public static void Apply()
    {
        if (_harmony != null)
        {
            return;
        }

        _harmony = NewHarmony(); // Harmony 加载不了时在这里抛，由 Main.ApplyReplayPatches 接住、只关回放
        // scrController.ProcessKeyInputs(long)：游戏把这一时刻按下、松开的键放进 keyDownMask / keyUpMask 后逐个时刻调用它。
        // 非补不可：按键的系统时间戳只在这里出现，游戏不保存；在这里读才和游戏判定用的是同一批按键、同一个时间
        var keys = Try("scrController.ProcessKeyInputs", () => Prefix(ProcessKeyInputsTarget(), nameof(ReplayHooks.ProcessKeyInputsPrefix)));
        // scrPlanet.SwitchChosen(long?)：每一次判定都走这里。非补不可：偏差毫秒数只是它的局部变量，游戏不保存
        var hit = Try("scrPlanet.SwitchChosen", () => PrefixPostfix(SwitchChosenTarget(), nameof(ReplayHooks.SwitchChosenPrefix), nameof(ReplayHooks.SwitchChosenPostfix)));
        // scrMarginTracker.AddHit(HitMargin)：SwitchChosen 里把判定种类记进成绩，在这里拿到种类（太快不前进的也有）
        var margin = Try("scrMarginTracker.AddHit", () => Postfix(AddHitTarget(), nameof(ReplayHooks.AddHitPostfix)));
        // scrController.OnPlayerDied：死亡原因（漏按、过载、多押）只在参数里
        var died = Try("scrController.OnPlayerDied", () => Postfix(OnPlayerDiedTarget(), nameof(ReplayHooks.OnPlayerDiedPostfix)));
        RecordReady = keys && hit && margin && died;

        // scrController.UpdateInput()：每帧从 AsyncInputManager.keyQueue 取按键。非补不可：回放时要在它取之前
        // 扔掉玩家的真实按键、放进录下的按键，游戏才会按原样重演（星球、长按、多押、判定字都是游戏自己的）
        var inject = Try("scrController.UpdateInput", () => Prefix(UpdateInputTarget(), nameof(ReplayHooks.UpdateInputPrefix)));
        // PauseMenu.Show：回放里暂停复用游戏自己的暂停（停音乐、停时间），但不弹暂停菜单
        var pause = Try("PauseMenu.Show", () => Prefix(PauseMenuShowTarget(), nameof(ReplayHooks.PauseMenuShowPrefix)));
        // scrPlayerManager.AnyValidInputWasTriggered：死亡、通关画面「按任意键重来 / 继续」用它。回放中返回 false，
        // 免得玩家按回放的快捷键时游戏自己重开这一关（游戏操作的按键在回放里已经被扔掉，用不到它）；
        // 鼠标停在死亡画面的「观看这一局」按钮上时也返回 false（鼠标键在游戏里也算按键，点按钮不能同时重来）。
        // 回放每次重开后游戏停在「按任意键开始」，这时返回一次 true 替玩家开始（见 ReplayPlayer.StartPressDue）
        var anyKey = Try("scrPlayerManager.AnyValidInputWasTriggered", () => Postfix(AnyValidInputTarget(), nameof(ReplayHooks.AnyValidInputPostfix)));
        // scrMistakesManager.SaveCustom：自制关卡死亡、通关时游戏用它写最佳进度、首次通关、速度试炼记录。非补不可：
        // 回放是重演录下的按键，回放里死亡、通关都不能当成玩家的新成绩。回放中跳过它、返回「没有新纪录」
        var save = Try("scrMistakesManager.SaveCustom", () => Prefix(SaveCustomTarget(), nameof(ReplayHooks.SaveCustomPrefix)));
        PlayReady = RecordReady && inject && pause && anyKey && save;

        // 游戏自带、DLC 的关卡（CETX-X 这类编号，2026-12-09 用户实测）：死亡、通关走 scrMistakesManager.Save 写成绩，
        // 开始时 Persistence.IncrementWorldAttempts / IncrementWorldAttemptsWithoutNewBest 记尝试次数，
        // scrController.saveProgressConditions 为真时还会存、删、读「继续」进度（死亡时存、通关时删、开局时读）。
        // 非补不可：回放里的重开、死亡、通关都不能算成玩家的成绩和尝试；开局读进度还会让重演和录制对不上。回放中跳过前三个、让最后一个为假
        var officialSave = Try("scrMistakesManager.Save", () => Prefix(SaveTarget(), nameof(ReplayHooks.SaveCustomPrefix)));
        var attempts = Try("Persistence.IncrementWorldAttempts", () => Prefix(AttemptsTarget("IncrementWorldAttempts"), nameof(ReplayHooks.SkipDuringReplayPrefix)));
        var attemptsNoBest = Try("Persistence.IncrementWorldAttemptsWithoutNewBest", () => Prefix(AttemptsTarget("IncrementWorldAttemptsWithoutNewBest"), nameof(ReplayHooks.SkipDuringReplayPrefix)));
        var progress = Try("scrController.saveProgressConditions", () => Postfix(SaveProgressConditionsTarget(), nameof(ReplayHooks.SaveProgressConditionsPostfix)));
        OfficialReady = PlayReady && officialSave && attempts && attemptsNoBest && progress;
        // Persistence.IncrementCustomWorldAttempts：自制关卡的尝试次数，scnGame.Play 每次开局都加一、马上存盘。非补不可的理由同上：
        // 回放的每次重开（开始、跳转、换倍速、整段观看进下一次）都会算成玩家又试了一次。没装上时只有这个次数会偏多，回放照常
        Try("Persistence.IncrementCustomWorldAttempts", () => Prefix(CustomAttemptsTarget(), nameof(ReplayHooks.SkipDuringReplayPrefix)));

        // scrPlayer.Die：跳转、换倍速时游戏要先擦黑半秒左右再重置关卡，这段时间旧的一局还在转，回放已经不给它按键，
        // 星球会冲过去炸掉（2026-12-09 用户：跳转时可能会直接死亡）。非补不可：游戏没有「擦黑时别判死」的开关。
        // 只在回放重开期间跳过；没装上时跳转前偶尔看到一下爆炸，回放本身照常
        Try("scrPlayer.Die", () => Prefix(DieTarget(), nameof(ReplayHooks.DiePrefix)));

        // scrController.ResetCustomLevel：换倍速重开时要重建砖块，不然砖块按 pitch 换算的时间还是旧倍速的，打击声对不上（见 ReplayApi.Restart）。
        // 回放自己的重开已经按需重建；这个补丁管回放结束后的重开：回放把这一局换成了别的倍速、因跳转失败退出时，玩家自己按键重开走的是不重建的路。
        // 非补不可：那条路在游戏里，回放不经手。只在下一局倍速和这一局不同时把 remakeFloors 改成 true（游戏自己换倍速时就是这样），不碰判定；
        // 练习模式下回放没能自己重开就结束时（跳转超时、出错），在这里把练习速度换回回放前的（游戏换练习速度也是直接写 currentSpeedTrial 再重建）。
        // 没装上时只有「回放跳转失败退出后玩家接着打」这一种情况打击声会错位，练习模式下还会停在回放的倍速，直到下一次看回放
        Try("scrController.ResetCustomLevel", () => Prefix(ResetCustomLevelTarget(), nameof(ReplayHooks.ResetCustomLevelPrefix)));

        // scrCamera.UpdateCustomFrameRateScreen：关卡开了自定义帧率时，游戏按那个帧率把摄像机的图拷到显示的面片上，画面比摄像机慢。
        // 非补不可：拷图是游戏私有的方法，没有事件；回放的砖上标记要按拷图那一刻的摄像机换算才对得上画面（见 TileProjector）。
        // 只记下矩阵，不改画面；没装上时自定义帧率的关卡里标记会领先画面一点
        Try("scrCamera.UpdateCustomFrameRateScreen", () => Postfix(CustomFrameTarget(), nameof(ReplayHooks.CustomFramePostfix)));

        // ffxCameraPlus.ScrubToTime(float)：从中途开局时游戏把开局前的镜头事件快进到开局时刻，快进一个镜头事件会把别的事件还没走完的
        // 镜头移动、旋转、缩放一起走完或拨错（2026-12-14 用户：从第 346 块开始看回放，镜头停在几十个单位外，轨道看不见）。
        // 非补不可：快进在 scrController 的开局协程里，回放不经手；镜头的四个共用动画是私有字段。
        // 只在回放中换成只快进这个事件自己开的动画（见 CameraScrub），不碰判定；没装上时这类关卡从中途开始看，镜头可能跑偏
        Try("ffxCameraPlus.ScrubToTime", () => Prefix(CameraScrubTarget(), nameof(ReplayHooks.CameraScrubPrefix)));

        // scrMisc.GetHitMarginInSec / GetHitMarginInDeg：判定种类。非补不可：倍速不是 1× 时游戏的判定窗口按毫秒下限变化，
        // 同一下可能判出不同结果（原本死了、慢放时没死）。回放中把这一下的结果换成录制时的，只在回放里、只换正在注入的那一下
        var forceSec = Try("scrMisc.GetHitMarginInSec", () => Postfix(HitMarginInSecTarget(), nameof(ReplayHooks.HitMarginPostfix)));
        var forceDeg = Try("scrMisc.GetHitMarginInDeg", () => Postfix(HitMarginInDegTarget(), nameof(ReplayHooks.HitMarginPostfix)));
        // scrFailBar.Damage：过载计数。倍速下按键间隔的真实时间变了，过载条会多涨或少涨，回放中倍速不是 1× 时不涨，死不死照录制
        var failBar = Try("scrFailBar.Damage", () => Prefix(FailBarDamageTarget(), nameof(ReplayHooks.FailBarDamagePrefix)));
        ForceReady = PlayReady && forceSec && forceDeg && failBar;
        Main.Mod.Logger.Log($"回放：补丁{(ForceReady ? "已全部装上" : PlayReady ? "倍速相关的没装上，回放只能原速" : RecordReady ? "只装上录制部分，重演关闭" : "没装全，回放关闭")}");
    }

    /// <summary>撤掉已经装上的回放补丁（关掉 Mod、或装到一半出错时）。没有装过（Harmony 加载不了）时什么都不做，也不碰 Harmony 的类型。</summary>
    public static void Remove()
    {
        RecordReady = PlayReady = ForceReady = OfficialReady = false; // 先关：撤补丁本身出错时回放也已经关了
        var harmony = _harmony;
        _harmony = null;
        if (harmony != null)
        {
            UnpatchAll(harmony);
        }
    }

    private static bool Try(string what, Action patch)
    {
        try
        {
            patch();
            return true;
        }
        // 接住全部异常：Harmony 2.3 在补丁的参数名对不上（Parameter "x" not found in method）、__result 类型不符时抛的是普通 Exception
        // （生成替换方法时抛，只有改写机器码那一步才包成 HarmonyException），按名字找目标不唯一时是 AmbiguousMatchException。
        // 原来只接几种具体类型，其余一路抛到 Main.OnToggle，UMM 把整个 Mod 判为没启用。这里记日志、只关用到这个补丁的部分
        catch (Exception ex)
        {
            Main.Mod.Logger.Warning($"回放：补丁 {what} 装不上（{ex.GetType().Name}：{ex.Message}），用到它的部分关闭（见下面的汇总），其他功能照常");
            return false;
        }
    }

    // 下面几个用到 Harmony 的类型（Harmony、HarmonyMethod），不内联：Harmony 加载不了时只在调用处抛
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object NewHarmony() => new Harmony(HarmonyId);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void UnpatchAll(object harmony) => ((Harmony)harmony).UnpatchAll(HarmonyId);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Prefix(MethodBase target, string hook) =>
        ((Harmony)_harmony!).Patch(target, prefix: Hook(hook));

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Postfix(MethodBase target, string hook) =>
        ((Harmony)_harmony!).Patch(target, postfix: Hook(hook));

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void PrefixPostfix(MethodBase target, string prefix, string postfix) =>
        ((Harmony)_harmony!).Patch(target, prefix: Hook(prefix), postfix: Hook(postfix));

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static HarmonyMethod Hook(string name) =>
        new(typeof(ReplayHooks).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public));

    // 找目标方法：游戏类型只写在不内联的方法里，缺了只在这里抛
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static MethodBase ProcessKeyInputsTarget() => Need(AccessTools.Method(typeof(scrController), "ProcessKeyInputs", new[] { typeof(long) }), "scrController.ProcessKeyInputs");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static MethodBase SwitchChosenTarget() => Need(AccessTools.Method(typeof(scrPlanet), "SwitchChosen", new[] { typeof(long?) }), "scrPlanet.SwitchChosen");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static MethodBase AddHitTarget() => Need(AccessTools.Method(typeof(scrMarginTracker), "AddHit", new[] { typeof(HitMargin) }), "scrMarginTracker.AddHit");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static MethodBase OnPlayerDiedTarget() => Need(AccessTools.Method(typeof(scrController), "OnPlayerDied"), "scrController.OnPlayerDied");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static MethodBase UpdateInputTarget() => Need(AccessTools.Method(typeof(scrController), "UpdateInput", Type.EmptyTypes), "scrController.UpdateInput");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static MethodBase PauseMenuShowTarget() => Need(AccessTools.Method(typeof(PauseMenu), "Show"), "PauseMenu.Show");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static MethodBase AnyValidInputTarget() => Need(AccessTools.Method(typeof(scrPlayerManager), "AnyValidInputWasTriggered", Type.EmptyTypes), "scrPlayerManager.AnyValidInputWasTriggered");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static MethodBase HitMarginInSecTarget() => Need(AccessTools.Method(typeof(scrMisc), "GetHitMarginInSec"), "scrMisc.GetHitMarginInSec");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static MethodBase HitMarginInDegTarget() => Need(AccessTools.Method(typeof(scrMisc), "GetHitMarginInDeg"), "scrMisc.GetHitMarginInDeg");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static MethodBase FailBarDamageTarget() => Need(AccessTools.Method(typeof(scrFailBar), "Damage", new[] { typeof(float) }), "scrFailBar.Damage");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static MethodBase CameraScrubTarget() => CameraScrub.Target();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static MethodBase CustomFrameTarget() => Need(AccessTools.Method(typeof(scrCamera), "UpdateCustomFrameRateScreen"), "scrCamera.UpdateCustomFrameRateScreen");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static MethodBase ResetCustomLevelTarget() => Need(AccessTools.Method(typeof(scrController), "ResetCustomLevel", new[] { typeof(bool) }), "scrController.ResetCustomLevel");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static MethodBase DieTarget() => Need(AccessTools.Method(typeof(scrPlayer), "Die", new[] { typeof(bool), typeof(bool), typeof(string), typeof(bool) }), "scrPlayer.Die");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static MethodBase SaveTarget() => Need(AccessTools.Method(typeof(scrMistakesManager), "Save", new[] { typeof(int), typeof(bool), typeof(float) }), "scrMistakesManager.Save");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static MethodBase AttemptsTarget(string name) => Need(AccessTools.Method(typeof(Persistence), name, new[] { typeof(int), typeof(bool) }), "Persistence." + name);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static MethodBase CustomAttemptsTarget() => Need(AccessTools.Method(typeof(Persistence), "IncrementCustomWorldAttempts", new[] { typeof(string) }), "Persistence.IncrementCustomWorldAttempts");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static MethodBase SaveProgressConditionsTarget() => Need(AccessTools.PropertyGetter(typeof(scrController), "saveProgressConditions"), "scrController.saveProgressConditions");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static MethodBase SaveCustomTarget() => Need(AccessTools.Method(typeof(scrMistakesManager), "SaveCustom"), "scrMistakesManager.SaveCustom");

    private static MethodBase Need(MethodBase? method, string name) => method ?? throw new MissingMethodException(name);
}

/// <summary>
/// 补丁的处理方法。参数名要和游戏方法的参数名一样（Harmony 按名字传）。出错只记日志、不往游戏里抛。
/// 打歌时每帧、每次判定都会走到这里：不录制、不回放时直接返回；要做事时用不捕获变量的 static lambda（编译器缓存成一个委托）加参数，
/// 判定名按枚举值缓存（2026-12-14 验收：原来每帧分配闭包和委托，每次判定还有一次 HitMargin.ToString()，不录制时也一样）。
/// </summary>
internal static class ReplayHooks
{
    internal static void ProcessKeyInputsPrefix(long eventTick)
    {
        if (ReplayRecorder.IsRecording) // 游戏每帧至少调一次
        {
            Guard(static tick => ReplayRecorder.OnKeyInputs(tick), eventTick);
        }
    }

    internal static void SwitchChosenPrefix(scrPlanet __instance, long? hitTick)
    {
        if (ReplayRecorder.IsRecording)
        {
            Guard(static hit => ReplayRecorder.BeginHit(hit.Planet, hit.Tick), (Planet: __instance, Tick: hitTick));
        }
    }

    internal static void SwitchChosenPostfix(scrPlanet __result)
    {
        if (ReplayRecorder.HitPending || ReplayPlayer.ForcedMargin != null) // 前置里开了一次判定（录制中）或钉了判定（回放中）才要收尾
        {
            Guard(static planet => ReplayRecorder.EndHit(planet), __result);
        }
    }

    internal static void AddHitPostfix(HitMargin hit)
    {
        if (ReplayRecorder.WantsMargin)
        {
            Guard(static margin => ReplayRecorder.OnMargin(MarginName(margin)), hit);
        }
    }

    internal static void OnPlayerDiedPostfix(bool overload, bool multipress) =>
        Guard(static died => ReplayRecorder.OnDied(died.Overload, died.Multipress), (Overload: overload, Multipress: multipress));

    internal static void UpdateInputPrefix()
    {
        if (ReplayPlayer.Active || ReplayPlayer.ExitGuard) // 不在回放、也不在退出回放后挡按键的那一会儿时不用管
        {
            Guard(ReplayPlayer.Inject);
        }
    }

    /// <summary>判定种类的名字（录进回放、和录制的比），按枚举值缓存；认不出的值（游戏以后加的）现取。</summary>
    private static string MarginName(HitMargin margin)
    {
        var names = _marginNames ??= MarginNames();
        var index = (int)margin;
        return index >= 0 && index < names.Length && names[index] is { } name ? name : margin.ToString();
    }

    private static string[]? _marginNames;

    private static string[] MarginNames()
    {
        var values = (HitMargin[])Enum.GetValues(typeof(HitMargin));
        var size = 0;
        foreach (var value in values)
        {
            size = Math.Max(size, (int)value + 1);
        }

        var names = new string[Math.Min(size, 256)]; // 游戏的判定是从 0 连着排的十几个值
        foreach (var value in values)
        {
            if ((int)value >= 0 && (int)value < names.Length)
            {
                names[(int)value] = value.ToString();
            }
        }

        return names;
    }

    /// <summary>返回 false 时不执行游戏原来的 Show。</summary>
    internal static bool PauseMenuShowPrefix() => !ReplayPlayer.SuppressPauseMenu;

    /// <summary>回放中正在判定注入的那一下时，把游戏算出的判定换成录制时的。</summary>
    internal static void HitMarginPostfix(ref HitMargin __result)
    {
        var forced = ReplayPlayer.ForcedMargin;
        if (forced == null)
        {
            return;
        }

        try
        {
            if (Enum.TryParse<HitMargin>(forced, out var margin))
            {
                ReplayPlayer.NoteForced(MarginName(__result) != forced);
                __result = margin;
            }
        }
        catch (Exception ex)
        {
            Main.Mod.Logger.Error($"回放：按录制结果判定出错：{ex.Message}");
        }
    }

    internal static void AnyValidInputPostfix(ref bool __result)
    {
        if (ReplayPlayer.StartPressDue)
        {
            __result = true; // 重开后替玩家按「任意键开始」
            return;
        }

        if (ReplayPlayer.Active || ReplayPlayer.ExitGuard || ReplayHud.PointerOverButton || ReplayController.Launching)
        {
            __result = false;
        }
    }

    /// <summary>回放重开期间（擦黑、等开始）、原地退出回放后的重开完成之前，旧的一局不判死。</summary>
    internal static bool DiePrefix() => !ReplayPlayer.HoldsDeath;

    /// <summary>回放中镜头事件只快进自己开的动画（见 <see cref="CameraScrub"/>）；出错时照游戏原样快进。</summary>
    internal static bool CameraScrubPrefix(ffxCameraPlus __instance, float t) =>
        !ReplayPlayer.Active || Guard(static scrub => CameraScrub.Run(scrub.Fx, scrub.T), (Fx: __instance, T: t), true); // 不在回放里照游戏原样

    /// <summary>游戏按自定义帧率拷图之后，记下这时的摄像机（标记按它换算）。</summary>
    internal static void CustomFramePostfix(scrCamera __instance)
    {
        if (__instance != null && __instance.camobj != null)
        {
            TileProjector.CaptureShown(__instance.camobj);
        }
    }

    /// <summary>
    /// 下一局换了倍速时重建砖块（游戏自己换倍速时就这样重开）。练习模式下回放结束后的第一次重开，先把练习速度换回回放前的
    /// （见 ReplayPlayer.TakePracticeSpeed），变了同样重建。
    /// </summary>
    internal static void ResetCustomLevelPrefix(ref bool remakeFloors)
    {
        if (ReplayPlayer.TakePracticeSpeed() is float practice && ReplayApi.SetPracticeSpeed(practice))
        {
            remakeFloors = true;
        }

        if (!remakeFloors && ReplayApi.SpeedChanges())
        {
            remakeFloors = true;
        }
    }

    /// <summary>回放中、为回放载入关卡时跳过原方法（尝试次数）。</summary>
    internal static bool SkipDuringReplayPrefix() => !ReplayPlayer.Active && !ReplayController.Loading;

    /// <summary>回放中（含原地退出后的重开完成之前）官方关卡不存、不删、不读「继续」进度。</summary>
    internal static void SaveProgressConditionsPostfix(ref bool __result)
    {
        if (ReplayPlayer.GuardsGame)
        {
            __result = false;
        }
    }

    /// <summary>
    /// 回放中（含原地退出后的重开完成之前）不写成绩（自制关卡 SaveCustom、官方关卡 Save 共用）：跳过原方法，结果是「没有新纪录」
    /// （游戏据此不放掌声、不显示新纪录）。
    /// </summary>
    internal static bool SaveCustomPrefix(ref scrMistakesManager.EndLevelInfo __result)
    {
        if (!ReplayPlayer.GuardsGame)
        {
            return true;
        }

        __result = new scrMistakesManager.EndLevelInfo { endLevelType = EndLevelType.None, newBestType = NewBestType.None };
        return false;
    }

    /// <summary>返回 false 时过载条不涨（只在回放中、倍速不是录制时的速度时）。</summary>
    internal static bool FailBarDamagePrefix() => !ReplayPlayer.SuppressOverload;

    private static bool _reported;

    // 下面几个 Guard 接住一切异常：补丁里的意外错误不能让游戏的方法跟着出错，只记一次日志（Failed），之后静默。
    // 传参数而不是捕获变量的写法让调用处不分配（见类的说明）
    private static void Guard(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Failed(ex);
        }
    }

    private static void Guard<T>(Action<T> action, T arg)
    {
        try
        {
            action(arg);
        }
        catch (Exception ex)
        {
            Failed(ex);
        }
    }

    /// <summary>出错时返回 fallback。</summary>
    private static TResult Guard<T, TResult>(Func<T, TResult> func, T arg, TResult fallback)
    {
        try
        {
            return func(arg);
        }
        catch (Exception ex)
        {
            Failed(ex);
            return fallback;
        }
    }

    private static void Failed(Exception ex)
    {
        if (!_reported)
        {
            _reported = true;
            Main.Mod.Logger.Error($"回放：补丁处理出错（之后不再记录）：{ex}");
        }
    }
}
