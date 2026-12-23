using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RhythmHint.Core;
using SkyHook;
using UnityEngine;

namespace RhythmHint;

/// <summary>
/// 设置窗口开着时不让游戏收到按键和鼠标点击（2026-12-08 起先在搜索框打字、录按键时挡；2026-12-13 用户：在设置界面操作时屏蔽游戏操作，改成窗口开着就挡）。
/// 游戏读键盘有异步输入 SkyHook（scrController.UpdateInput 从队列取）和按帧读的 RDInput（RDInputType_Keyboard，同步输入、菜单、选关）两条路，两边都补；
/// 「按任意键继续」的画面（死亡、通关）另走 scrPlayerManager.AnyValidInputWasTriggered，一起补。
/// 鼠标滚轮同样在窗口开着时挡住（Input.mouseScrollDelta，选曲列表、关卡编辑器读它）。
/// Mod 自己的快捷键（打开设置、观看回放、打开手序编辑器）平时也不交给游戏（2026-12-13 用户：按 F8 打开设置面板时游戏可能会收到一次按键）：
/// 异步输入队列里只挑出这几个键的事件扔掉，按帧读的那条路在这几个键按着、刚松开的那一帧当作没按。
/// 补丁只在 <see cref="Capturing"/> 为真或按着 Mod 的快捷键时起作用，平时原样放行；装不上时 <see cref="Ready"/> 为假，
/// 设置窗口退回不打字的做法（搜索框只能点「遇到问题」，键位用屏幕键盘选），其他功能照常。
/// </summary>
internal static class GameInputBlock
{
    private const string HarmonyId = "RhythmHint.SettingsInput";

    /// <summary>
    /// HarmonyLib.Harmony 的实例。字段用 object，Harmony 的类型只出现在不内联的方法里：Harmony 整个加载不了时只有那几个方法抛，
    /// 设置窗口每帧读写的 Capturing、Ready 这些不受牵连。
    /// </summary>
    private static object? _harmony;

    /// <summary>两个补丁都装上了：设置窗口可以放输入框、录按键。</summary>
    public static bool Ready { get; private set; }

    /// <summary>设置窗口开着，游戏的输入要挡住。每帧由设置窗口写。</summary>
    public static bool Capturing { get; set; }

    /// <summary>打开设置窗口的快捷键（Overlay 读设置时写）。</summary>
    public static KeyCode SettingsKey { get; set; } = KeyCode.None;

    /// <summary>游戏内手序编辑器盖着屏幕（或试玩后的结果卡片在等玩家选）：和设置窗口开着一样挡住游戏的输入。每帧由编辑器写。</summary>
    public static bool EditorOpen { get; set; }

    /// <summary>打开手序编辑器的快捷键（编辑器读设置时写）。</summary>
    public static KeyCode EditorKey { get; set; } = KeyCode.None;

    private static bool _escapeTaken;

    /// <summary>
    /// 这一下 Esc 已经用来关设置窗口：直到松开，游戏都当作没按 Esc，否则关窗口的同一下会让游戏暂停或继续。
    /// 只挡 Esc，别的键照常（窗口可以在打歌途中关）。
    /// </summary>
    public static void TakeEscape() => _escapeTaken = true;

    /// <summary>
    /// 每帧调用：Esc 松开了就不再挡。不能等到有按键进来再看：开着异步输入时下一个进来的往往就是下一次 Esc，
    /// 那时它又按着，会被当成同一下扔掉，要按两次才能暂停（2026-12-16 自动验收发现）。
    /// </summary>
    public static void Tick() => EscapeTaken();

    /// <summary>游戏现在不该收到 Esc：设置窗口开着、编辑器盖着，或这一下 Esc 已经用来关窗口。回放中也挡（回放放行的是重演的按键，不含 Esc）。</summary>
    private static bool EscapeBlocked => Capturing || EditorOpen || EscapeTaken();

    private static bool EscapeTaken()
    {
        if (!_escapeTaken || _inputBroken)
        {
            return false;
        }

        try
        {
            _escapeTaken = Input.GetKey(KeyCode.Escape) || Input.GetKeyDown(KeyCode.Escape) || Input.GetKeyUp(KeyCode.Escape);
            return _escapeTaken;
        }
        catch (InvalidOperationException)
        {
            _inputBroken = true; // 同 OwnKeyActive：旧版输入系统关掉了，读不到
            return false;
        }
    }

    private static bool _inputBroken;
    private static int _ownFrame = -1;
    private static bool _ownActive;
    private static (KeyCode Settings, KeyCode Replay, KeyCode Editor) _labelKeys;
    private static ushort[] _labels = Array.Empty<ushort>();

    /// <summary>
    /// 装补丁。补丁装不上时只关输入屏蔽（<see cref="Ready"/> 为假：设置窗口不放搜索框、键位退回屏幕键盘），不往外抛；
    /// Harmony 整个加载不了时同样（Overlay.Awake 也另包了一层）。
    /// </summary>
    public static void Apply()
    {
        if (_harmony != null)
        {
            return;
        }

        object harmony;
        try
        {
            harmony = NewHarmony();
        }
        catch (Exception ex) when (ex is TypeLoadException or System.IO.FileNotFoundException or System.IO.FileLoadException or BadImageFormatException)
        {
            // UMM 自带的 Harmony 加载不了（UMM 太旧、文件缺失）：一个补丁都装不上，设置窗口退回不打字的做法
            Main.Mod.Logger.Warning($"设置窗口：加载不了 Harmony（{ex.Message}），搜索框不能输入，键位改用屏幕键盘选择");
            Ready = false;
            return;
        }

        _harmony = harmony;
        try
        {
            PatchInput(harmony);
            Ready = true;
        }
        // 接住全部异常：旧版游戏、游戏更新改了名（MissingMemberException）或加了重载（AmbiguousMatchException）之外，
        // Harmony 2.3 在补丁参数名对不上、__result 类型不符时抛的是普通 Exception（生成替换方法时抛，只有改写机器码那一步才包成 HarmonyException）。
        // 原来只接几种具体类型，其余一路抛出 Overlay.Awake。这里记日志，只关输入框和录键，设置窗口其余部分照常
        catch (Exception ex)
        {
            Main.Mod.Logger.Warning($"设置窗口：挡住游戏按键的补丁装不上（{ex.GetType().Name}：{ex.Message}），搜索框不能输入，键位改用屏幕键盘选择");
            Ready = false;
            try
            {
                Unpatch(harmony);
            }
            catch (Exception unpatchEx)
            {
                // 同上不能往外抛。撤不掉的补丁只在窗口开着、编辑器盖着时挡输入，平时原样放行
                Main.Mod.Logger.Warning($"设置窗口：撤掉已装的输入补丁时出错（{unpatchEx.GetType().Name}：{unpatchEx.Message}）");
            }
        }

        try
        {
            PatchScroll(harmony);
        }
        catch (Exception ex)
        {
            // 同上接住全部异常：装不上只关这一项，其余照常
            Main.Mod.Logger.Warning($"设置窗口：挡住滚轮的补丁装不上（{ex.GetType().Name}：{ex.Message}），在窗口里滚动时游戏的列表可能跟着滚");
        }

        try
        {
            PatchEditor(harmony);
        }
        catch (Exception ex)
        {
            // 同上：装不上只关这一项
            Main.Mod.Logger.Warning($"设置窗口：挡住关卡编辑器快捷键的补丁装不上（{ex.GetType().Name}：{ex.Message}），在编辑器里按 Esc 关窗口时可能同时退出试玩");
        }
    }

    // 下面几个用到 Harmony 的类型（Harmony、HarmonyMethod、AccessTools），不内联：Harmony 加载不了时只在调用处抛
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object NewHarmony() => new Harmony(HarmonyId);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Unpatch(object harmony) => ((Harmony)harmony).UnpatchAll(HarmonyId);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void PatchInput(object instance)
    {
        var harmony = (Harmony)instance;
        // scrController.UpdateInput()：游戏每帧在这里读按键（异步输入从 AsyncInputManager.keyQueue 取）。
        // 这里只过滤队列。游戏同时在这里推进星球、长按和漏按判定，窗口开着或快捷键按住时也不能跳过。
        harmony.Patch(UpdateInputTarget(), prefix: Hook(nameof(UpdateInputPrefix)));
        // scrPlayerManager.AnyValidInputWasTriggered()：死亡、通关画面「按任意键重来 / 继续」用它，打字时当作没按
        harmony.Patch(AnyValidInputTarget(), postfix: Hook(nameof(AnyValidInputPostfix)));
        // RDInputType_Keyboard：同步输入（关掉异步输入时）和菜单、选关界面按帧读键盘走这里（2026-12-09 用户实测：只补 UpdateInput 时录键位，菜单里的星球还会动）。
        // Main / MainIgnoreActive 是「这一帧按了几个游戏键」，CheckKeyState / CheckAnyKeyState 是某个（某几个）键的状态，打字时都当作没按
        harmony.Patch(KeyboardTarget("Main"), prefix: Hook(nameof(CountPrefix)));
        harmony.Patch(KeyboardTarget("MainIgnoreActive"), prefix: Hook(nameof(CountPrefix)));
        harmony.Patch(KeyboardTarget("CheckKeyState"), prefix: Hook(nameof(StatePrefix)));
        // 同一个方法再挂一个只管 Esc 的：暂停（RDInput.cancelPress）从这里读，回放中上面那个放行，开着设置窗口按 Esc 会连游戏一起暂停
        harmony.Patch(KeyboardTarget("CheckKeyState"), prefix: Hook(nameof(EscapePrefix)));
        harmony.Patch(KeyboardTarget("CheckAnyKeyState"), prefix: Hook(nameof(StatePrefix)));
        // 鼠标、手柄的游戏按键不经过键盘队列。这里只拦按钮读取，不改变设备的启用状态。
        foreach (var name in new[] { "RDInputType_Mouse", "RDInputType_Joystick" })
        {
            var device = typeof(RDInputType).Assembly.GetType(name);
            if (device == null) continue;
            foreach (var method in device.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
            {
                var args = method.GetParameters();
                if (args.Length != 1 || args[0].ParameterType != typeof(ButtonState)) continue;
                if (method.Name == "Main" && method.ReturnType == typeof(int))
                    harmony.Patch(method, prefix: Hook(nameof(CountPrefix)));
                else if (method.ReturnType == typeof(bool))
                    harmony.Patch(method, prefix: Hook(nameof(StatePrefix)));
            }
        }
    }

    /// <summary>
    /// UnityEngine.Input.mouseScrollDelta：创意工坊选曲（scnCLS.Update）直接读它滚动关卡列表，关卡编辑器（scnEditor）也读
    /// （2026-12-13 用户：在设置窗口里上下滚动时选曲列表跟着滚）。非补不可：scnCLS.Update 还做别的事，不能整个跳过；
    /// 窗口开着时返回 0。Mod 自己的窗口用 IMGUI 的滚轮事件（Event.ScrollWheel），不受影响。
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void PatchScroll(object instance) =>
        ((Harmony)instance).Patch(AccessTools.PropertyGetter(typeof(Input), nameof(Input.mouseScrollDelta)), postfix: Hook(nameof(ScrollPostfix)));

    /// <summary>
    /// 关卡编辑器直接读 UnityEngine.Input，不经过上面的 RDInput，要另外补：scnEditor.Update 里试玩时按 Esc 调 SwitchToEditMode 回到编辑，
    /// 自动播放时的空格也在 Update 里直接切换暂停，早于 HandleKeyboardActions。后者只处理编辑时的快捷键。
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void PatchEditor(object instance)
    {
        var harmony = (Harmony)instance;
        harmony.Patch(AccessTools.Method(typeof(scnEditor), "SwitchToEditMode") ?? throw new MissingMethodException("scnEditor.SwitchToEditMode"),
            prefix: Hook(nameof(EditorExitPrefix)));
        harmony.Patch(AccessTools.Method(typeof(scnEditor), "HandleKeyboardActions") ?? throw new MissingMethodException("scnEditor.HandleKeyboardActions"),
            prefix: Hook(nameof(EditorKeysPrefix)));
        harmony.Patch(AccessTools.Method(typeof(scnEditor), "Update") ?? throw new MissingMethodException("scnEditor.Update"),
            prefix: Hook(nameof(EditorUpdatePrefix)));
    }

    // 原生试玩直接读空格。只跳过被窗口消费的按下帧，其他帧仍让编辑器更新和自动备份。
    private static bool EditorUpdatePrefix(scnEditor __instance) =>
        !(EditorOpen || Capturing) || !__instance.playMode || !Input.GetKeyDown(KeyCode.Space);

    /// <summary>只拦这一帧按下 Esc 引起的退出试玩；回放、Mod 自己调用的照常。</summary>
    private static bool EditorExitPrefix() => !(EscapeBlocked && Input.GetKeyDown(KeyCode.Escape));

    private static bool EditorKeysPrefix() => !EscapeBlocked;

    /// <summary>窗口开着时游戏读到的滚轮为 0（回放中照常）。</summary>
    private static void ScrollPostfix(ref Vector2 __result)
    {
        if ((Capturing || EditorOpen) && !ReplayPlayer.Active)
        {
            __result = Vector2.zero;
        }
    }

    public static void Remove()
    {
        Ready = false;
        Capturing = false;
        EditorOpen = false;
        var harmony = _harmony;
        _harmony = null;
        if (harmony != null)
        {
            Unpatch(harmony); // 没装过（Harmony 加载不了）时不碰 Harmony 的类型
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static HarmonyMethod Hook(string name) =>
        new(typeof(GameInputBlock).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic));

    /// <summary>只滤输入，不接管游戏更新。回放的队列完全交由重演补丁处理。</summary>
    private static void UpdateInputPrefix()
    {
        if (ReplayPlayer.Active) return;
        try
        {
            FilterKeyQueue(Capturing || EditorOpen);
        }
        catch (Exception ex) when (ex is TypeLoadException or MissingMemberException)
        {
            // 没有异步输入的旧版游戏：仍由 RDInput 的补丁挡住按帧读取的按键。
        }
    }

    /// <summary>
    /// Mod 快捷键在异步输入里的键（SkyHook 的 KeyLabel 的值，ushort；键名大多和 Unity 的 KeyCode 同名，不同名的见 <see cref="KeyBindings.AsyncLabel"/>）。
    /// 每帧都要用：键没变就用上次的，不每帧分配。存成数值而不是 KeyLabel：静态字段里不放 SkyHook 的类型（没有异步输入的旧版游戏里，
    /// 整个类都会跟着加载失败）。
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ushort[] OwnLabels()
    {
        var keys = (SettingsKey, ReplayController.Hotkey, EditorKey);
        if (keys != _labelKeys)
        {
            _labelKeys = keys;
            var labels = new List<ushort>(3);
            foreach (var key in new[] { keys.SettingsKey, keys.Hotkey, keys.EditorKey })
            {
                if (key != KeyCode.None && Enum.TryParse<KeyLabel>(KeyBindings.AsyncLabel(key.ToString()), out var label))
                {
                    labels.Add((ushort)label);
                }
            }

            _labels = labels.ToArray();
        }

        return _labels;
    }

    /// <summary>
    /// 平时过滤快捷键，窗口内只保留游戏已经认下的键的松开事件。原来先枚举并发队列看一眼、每个事件 Label.ToString() 再比字符串，
    /// 有按键的帧都要分配（枚举器、装箱）（2026-12-14 验收）。现在比 KeyLabel 的数值；整个取空再把别的放回，不枚举：
    /// 并发队列的枚举器要分配，有的实现还会让下一次入队另开一段。游戏的 UpdateInput 取按键时按时间戳排序，放回的先后不影响。
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void FilterKeyQueue(bool capture)
    {
        var queue = AsyncInputManager.keyQueue;
        if (queue.IsEmpty)
        {
            return;
        }

        var labels = OwnLabels();
        var escape = EscapeTaken();
        if (!capture && !escape && labels.Length == 0)
        {
            return;
        }

        var kept = AsyncKeys.Kept;
        kept.Clear();
        while (queue.TryDequeue(out var e))
        {
            // 进窗口前游戏已经认下的长按仍要能松开，否则会卡键、吞掉下次按下。
            // 在窗口内开始的一对按下/松开都不送给游戏，也就不会被录进回放。
            if (capture ? e.Type == SkyHook.EventType.KeyReleased && AsyncInputManager.keyMask.Contains(new AsyncKeyCode(e.Key, e.Label))
                        : !IsOwn(labels, (ushort)e.Label) && !(escape && e.Label == KeyLabel.Escape))
            {
                kept.Add(e);
            }
        }

        for (var i = 0; i < kept.Count; i++)
        {
            queue.Enqueue(kept[i]);
        }

        kept.Clear();
    }

    private static bool IsOwn(ushort[] labels, ushort label)
    {
        for (var i = 0; i < labels.Length; i++)
        {
            if (labels[i] == label)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>用到 SkyHook 类型的静态缓存放在单独的类里：只有异步输入那几条路（不内联）第一次用到时才加载，没有异步输入的旧版游戏不受牵连。</summary>
    private static class AsyncKeys
    {
        /// <summary>扔掉快捷键时暂存要放回队列的事件（复用，不每帧分配）。</summary>
        public static readonly List<SkyHookEvent> Kept = new();
    }

    /// <summary>
    /// Mod 的快捷键这一帧按着、刚按下或刚松开（按帧读键盘的那条路这一帧当作没按）。
    /// 游戏一帧里会为每个键问好几次，按帧记住结果。
    /// </summary>
    private static bool OwnKeyActive()
    {
        if (_inputBroken)
        {
            return false;
        }

        if (_ownFrame == Time.frameCount)
        {
            return _ownActive;
        }

        try
        {
            _ownFrame = Time.frameCount;
            _ownActive = Active(SettingsKey) || Active(ReplayController.Hotkey) || Active(EditorKey);
            return _ownActive;
        }
        catch (InvalidOperationException)
        {
            // 游戏关掉了旧版输入系统：读不到按键状态，只靠异步队列那条路（Overlay 读快捷键时已记日志）
            _inputBroken = true;
            return false;
        }

        static bool Active(KeyCode key) => key != KeyCode.None && (Input.GetKey(key) || Input.GetKeyDown(key) || Input.GetKeyUp(key));
    }

    /// <summary>键盘这一帧按了几个键：打字、录键时当作 0。</summary>
    private static bool CountPrefix(ref int __result)
    {
        if (!Blocking)
        {
            return true;
        }

        __result = 0;
        return false;
    }

    /// <summary>某个键的状态：打字、录键时当作没按。</summary>
    private static bool StatePrefix(ref bool __result)
    {
        if (!Blocking)
        {
            return true;
        }

        __result = false;
        return false;
    }

    /// <summary>Esc 的状态：见 <see cref="EscapeBlocked"/>。参数按位置取（__0 是哪个键），不依赖游戏里的参数名。</summary>
    private static bool EscapePrefix(KeyCode __0, ref bool __result)
    {
        if (__0 != KeyCode.Escape || !EscapeBlocked)
        {
            return true;
        }

        __result = false;
        return false;
    }

    /// <summary>要不要挡：设置窗口开着、手序编辑器盖着屏幕或按着 Mod 的快捷键，且不在回放（回放靠游戏照常读键重演）。</summary>
    private static bool Blocking => (Capturing || EditorOpen || OwnKeyActive()) && !ReplayPlayer.Active;

    private static void AnyValidInputPostfix(ref bool __result)
    {
        if (Blocking)
        {
            __result = false;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static MethodBase UpdateInputTarget() =>
        AccessTools.Method(typeof(scrController), "UpdateInput", Type.EmptyTypes) ?? throw new MissingMethodException("scrController.UpdateInput");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static MethodBase KeyboardTarget(string name) =>
        AccessTools.Method(typeof(RDInputType_Keyboard), name) ?? throw new MissingMethodException("RDInputType_Keyboard." + name);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static MethodBase AnyValidInputTarget() =>
        AccessTools.Method(typeof(scrPlayerManager), "AnyValidInputWasTriggered", Type.EmptyTypes)
        ?? throw new MissingMethodException("scrPlayerManager.AnyValidInputWasTriggered");
}
