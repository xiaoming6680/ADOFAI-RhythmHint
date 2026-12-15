using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace RhythmHint;

/// <summary>
/// 自动截图的窗口和注册表：交还焦点、把游戏窗口挪到屏幕外并放到最底层、保持窗口模式，
/// 以及 Unity 存在注册表里的窗口大小、全屏模式这些值：结束前写回启动前的样子。
/// </summary>
internal static partial class AutoShot
{
    // ---------- 屏幕设置（注册表） ----------
    // Unity 把窗口大小、全屏模式、窗口位置存在 HKCU\Software\<公司>\<产品> 下名字以「Screenmanager 」开头的值里（名字后面带 _h 哈希）。
    // 2026-12-14 实测（docs/自动截图测试.md）：带 -screen-width / -screen-height / -screen-fullscreen 启动时，Unity 在 Mod 载入之前就把
    // 分辨率、窗口模式的宽高、全屏模式、Use Native 写进了注册表（用 1600×900 启动，Mod 载入时注册表里已经是 1600×900），所以 Mod 载入时读到的不是原值。
    // 原值由启动脚本在启动游戏前用 WMI 读真实的注册表，放进脚本的 screenPrefs 交给这里，结束前写回；没有 screenPrefs 时只能写回 Mod 载入时的值（已经被改过，会警告）。
    // 这里直接读写注册表，不经过 PlayerPrefs（游戏里 PlayerPrefs.GetInt 读到的是 Unity 内存里的值，可能和注册表不同），也不调 PlayerPrefs.Save。
    // 结束时直接结束进程，Unity 退出时也不会再写。

    private static Dictionary<string, int>? _registryAtLoad;   // Mod 载入时注册表里的值
    private static Dictionary<string, int>? _scriptPrefs;      // 脚本指定的还原目标（screenPrefs）
    private static Dictionary<string, int>? _screenTarget;     // 结束前要写回的值

    /// <summary>上一次自动截图还原后的值，下一次启动时和读到的值对比（验证上次退出后没有再被改）。</summary>
    private static string ScreenRecordFile => Path.Combine(AutoShotsRoot, "screen-prefs-last.json");

    /// <summary>这一次要还原成的值，还原成功后删掉；下一次启动时还在，说明上一次没走到还原（被结束进程、崩溃）。</summary>
    private static string ScreenPendingFile => Path.Combine(AutoShotsRoot, "screen-prefs-pending.json");

    private static string PrefsKeyPath => @"Software\" + Application.companyName + @"\" + Application.productName;

    private static bool IsScreenValue(string name) =>
        name.StartsWith("Screenmanager ", StringComparison.Ordinal) || name.StartsWith("UnitySelectMonitor", StringComparison.Ordinal);

    /// <summary>注册表里所有屏幕设置（DWORD）：完整的值名（带哈希）→ 值。</summary>
    private static Dictionary<string, int> ReadRegistry()
    {
        var values = new Dictionary<string, int>(StringComparer.Ordinal);
        using var key = Registry.CurrentUser.OpenSubKey(PrefsKeyPath, false);
        if (key == null)
        {
            return values;
        }

        foreach (var name in key.GetValueNames())
        {
            if (IsScreenValue(name) && key.GetValueKind(name) == RegistryValueKind.DWord && key.GetValue(name) is int value)
            {
                values[name] = value;
            }
        }

        return values;
    }

    /// <summary>值名去掉 _h 哈希（日志里好认）。</summary>
    private static string Short(string name) => Regex.Replace(name, @"_h\d+$", string.Empty);

    private static int? Find(Dictionary<string, int> values, string shortName)
    {
        foreach (var pair in values)
        {
            if (Short(pair.Key) == shortName)
            {
                return pair.Value;
            }
        }

        return null;
    }

    private static JObject ToJson(Dictionary<string, int> values)
    {
        var json = new JObject();
        foreach (var pair in values.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            json[pair.Key] = pair.Value;
        }

        return json;
    }

    private static Dictionary<string, int> FromJson(JObject json)
    {
        var values = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var property in json.Properties())
        {
            if (IsScreenValue(property.Name) && property.Value.Type == JTokenType.Integer)
            {
                values[property.Name] = (int)property.Value;
            }
        }

        return values;
    }

    // 日志里的摘要用英文键名（这些字符串不在日志语句里，TranslationTests 不许界面代码里出现没翻译的中文）
    private static string Describe(Dictionary<string, int> values) =>
        $"resolution {Show(values, "Screenmanager Resolution Width")}x{Show(values, "Screenmanager Resolution Height")}, "
        + $"fullscreen mode {Show(values, "Screenmanager Fullscreen mode")}, window {Show(values, "Screenmanager Resolution Window Width")}x{Show(values, "Screenmanager Resolution Window Height")}, "
        + $"position {Show(values, "Screenmanager Window Position X")},{Show(values, "Screenmanager Window Position Y")} ({values.Count} values)";

    private static string Show(Dictionary<string, int> values, string shortName) => Find(values, shortName)?.ToString() ?? "(none)";

    /// <summary>两份值不一样的地方：「名字 a → b」，没有的写 (none)。</summary>
    private static List<string> Diff(Dictionary<string, int> from, Dictionary<string, int> to)
    {
        var diffs = new List<string>();
        foreach (var name in from.Keys.Union(to.Keys).OrderBy(n => n, StringComparer.Ordinal))
        {
            var a = from.TryGetValue(name, out var x) ? x.ToString() : "(none)";
            var b = to.TryGetValue(name, out var y) ? y.ToString() : "(none)";
            if (a != b)
            {
                diffs.Add($"{Short(name)} {a} -> {b}");
            }
        }

        return diffs;
    }

    /// <summary>
    /// Mod 载入时：读注册表里的屏幕设置（这时 Unity 已经按启动参数改过其中几项，只作对照）；上一次没走到还原时把当时要还原的值写进日志和状态文件。
    /// Unity 内存里的值（PlayerPrefs）也记一笔，方便对照。
    /// </summary>
    private static void StartScreenPrefs()
    {
        _registryAtLoad = ReadRegistry();
        Checks["screenPrefsAtLoad"] = ToJson(_registryAtLoad);
        Logger.Log($"屏幕设置（注册表）Mod 载入时：{Describe(_registryAtLoad)}");
        Logger.Log($"屏幕设置（Unity 内存里的 PlayerPrefs，只读不写）：{PlayerPrefs.GetInt("Screenmanager Resolution Width", -1)}x{PlayerPrefs.GetInt("Screenmanager Resolution Height", -1)}，"
            + $"全屏模式 {PlayerPrefs.GetInt("Screenmanager Fullscreen mode", -1)}；现在窗口 {Screen.width}×{Screen.height}、{Screen.fullScreenMode}");
        Directory.CreateDirectory(AutoShotsRoot);
        if (File.Exists(ScreenPendingFile))
        {
            var pending = File.ReadAllText(ScreenPendingFile, Encoding.UTF8);
            Checks["screenPrefsPreviousRunNotRestored"] = JObject.Parse(pending);
            Logger.Warning($"上一次自动截图没走到还原屏幕设置这一步，当时要还原成：{pending.Replace("\r", string.Empty).Replace("\n", " ")}");
        }
    }

    /// <summary>
    /// 读完脚本后定还原目标：脚本给了 screenPrefs（启动脚本在启动前用 WMI 读的真实值）就用它，Unity 启动时改了哪些写进日志；
    /// 否则只能用 Mod 载入时的值（已经被 Unity 改过，警告）。再拿启动前的值和上一次自动截图还原后的记录对比：一样说明上次结束后没有再被改（这就是验证）。
    /// </summary>
    private static void ChooseScreenTarget()
    {
        if (_registryAtLoad == null)
        {
            return;
        }

        _screenTarget = _registryAtLoad;
        if (_scriptPrefs is { Count: > 0 } given)
        {
            _screenTarget = given;
            var stamped = Diff(given, _registryAtLoad);
            Checks["screenPrefsBeforeLaunch"] = ToJson(given);
            Checks["screenPrefsChangedBeforeLoad"] = new JArray(stamped);
            Logger.Log(stamped.Count == 0
                ? $"启动前的屏幕设置（脚本 screenPrefs）和 Mod 载入时一致：{Describe(given)}"
                : $"启动前的屏幕设置（脚本 screenPrefs）：{Describe(given)}；Unity 启动时改了：{string.Join("; ", stamped)}；结束前写回启动前的值");
        }
        else
        {
            Logger.Warning("脚本里没有启动前的屏幕设置（screenPrefs，经 tools/autoshot.ps1 启动时会自动填），结束前只能写回 Mod 载入时的值，而 Unity 启动时已经按启动参数改过其中几项");
        }

        Checks["screenPrefsTarget"] = ToJson(_screenTarget);
        File.WriteAllText(ScreenPendingFile, new JObject { ["time"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), ["target"] = ToJson(_screenTarget) }.ToString(Formatting.Indented), new UTF8Encoding(false));

        if (!File.Exists(ScreenRecordFile))
        {
            Logger.Log("没有上一次自动截图还原屏幕设置的记录（第一次运行）");
            return;
        }

        var last = JObject.Parse(File.ReadAllText(ScreenRecordFile, Encoding.UTF8));
        var restored = FromJson(last["restored"] as JObject ?? new JObject());
        var diffs = Diff(restored, _screenTarget);
        Checks["screenPrefsLastRestore"] = ToJson(restored);
        Checks["screenPrefsSameAsLastRestore"] = diffs.Count == 0;
        if (diffs.Count == 0)
        {
            Logger.Log($"启动前的屏幕设置和上一次自动截图（{(string?)last["time"]}）还原后的一致：上次结束后没有再被改");
        }
        else
        {
            Logger.Warning($"启动前的屏幕设置和上一次自动截图（{(string?)last["time"]}）还原后的不一样（玩家之后改过，或者上次结束后又被改了）：{string.Join("; ", diffs)}");
        }
    }

    /// <summary>结束前：注册表里的屏幕设置写回目标值（多出来的删掉），再读一遍核对，记下来给下一次对比。</summary>
    private static void RestoreScreenPrefs()
    {
        if (_screenTarget == null)
        {
            return;
        }

        var before = ReadRegistry();
        Checks["screenPrefsBeforeRestore"] = ToJson(before);
        var changes = Diff(before, _screenTarget);
        if (changes.Count > 0)
        {
            using var key = Registry.CurrentUser.CreateSubKey(PrefsKeyPath);
            foreach (var pair in _screenTarget)
            {
                if (!before.TryGetValue(pair.Key, out var now) || now != pair.Value)
                {
                    key.SetValue(pair.Key, pair.Value, RegistryValueKind.DWord);
                }
            }

            foreach (var name in before.Keys)
            {
                if (!_screenTarget.ContainsKey(name))
                {
                    key.DeleteValue(name, false);
                }
            }
        }

        var after = ReadRegistry();
        var left = Diff(after, _screenTarget);
        Checks["screenPrefsChangedDuringRun"] = new JArray(changes);
        Checks["screenPrefsAfterRestore"] = ToJson(after);
        Checks["screenPrefsRestored"] = left.Count == 0;
        Logger.Log(changes.Count == 0
            ? $"屏幕设置（注册表）这次运行中没被改过：{Describe(after)}"
            : $"屏幕设置（注册表）已写回：{string.Join("; ", changes)}");
        if (left.Count > 0)
        {
            Logger.Error($"屏幕设置写回后核对不一致：{string.Join("; ", left)}");
            return;
        }

        var record = new JObject
        {
            ["time"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            ["restored"] = ToJson(after),
        };
        File.WriteAllText(ScreenRecordFile, record.ToString(Formatting.Indented), new UTF8Encoding(false));
        File.Delete(ScreenPendingFile);
    }

    // ---------- 焦点和窗口 ----------

    private static IntPtr _window;          // 游戏自己的窗口
    private static IntPtr _giveBackTo;      // 焦点交还给谁：启动前的前台窗口，之后跟着玩家最近用的非游戏窗口
    private static int _focusTaken;         // 发现游戏窗口在前台的次数
    private static int _focusReturned;      // 交还成功的次数
    private static int _focusFailed;
    private static int _moves;              // 窗口被挪回屏幕里、又挪出去的次数
    private static int _fullscreenFixes;
    private static float _nextWindowCheck;
    private static bool _foregroundFullscreen;
    private static uint _ownPid;

    /// <summary>本进程的编号（每帧都要比，第一次用时取一次）。</summary>
    private static uint OwnPid => _ownPid != 0 ? _ownPid : _ownPid = (uint)Process.GetCurrentProcess().Id;

    private static void StartWindow(long refocus)
    {
        _giveBackTo = new IntPtr(refocus);
        Logger.Log(refocus != 0
            ? $"启动前的前台窗口 {refocus}（{(IsWindow(_giveBackTo) ? "还在" : "已不存在")}），游戏窗口拿到前台就交还给它"
            : "没有给 -rhythmhint-refocus：游戏窗口拿到前台时只能交还给之后看到的其他窗口");
        FindWindow();
        GiveBackFocus();
        MoveAway(true);
        KeepWindowed();
    }

    /// <summary>每帧：游戏窗口在前台就交还焦点、UMM 的窗口开着就关上；每 0.5 秒看一次窗口有没有回到屏幕里、有没有变成全屏。</summary>
    private static void TickWindow()
    {
        if (_foregroundFullscreen)
        {
            if (Application.isFocused) _focusTaken++;
            HideUmmWindow();
            return;
        }
        GiveBackFocus();
        HideUmmWindow();
        if (Time.unscaledTime < _nextWindowCheck)
        {
            return;
        }

        _nextWindowCheck = Time.unscaledTime + 0.5f;
        if (_window == IntPtr.Zero || !IsWindow(_window))
        {
            FindWindow();
        }

        MoveAway(false);
        KeepWindowed();
    }

    /// <summary>找游戏自己的主窗口：本进程里看得见的 UnityWndClass 窗口。</summary>
    private static void FindWindow()
    {
        var pid = OwnPid;
        var found = IntPtr.Zero;
        var name = new StringBuilder(64);
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var owner);
            if (owner != pid || !IsWindowVisible(hwnd))
            {
                return true;
            }

            name.Length = 0;
            GetClassName(hwnd, name, name.Capacity);
            if (name.ToString() == "UnityWndClass")
            {
                found = hwnd;
                return false;
            }

            return true;
        }, IntPtr.Zero);
        if (found != _window)
        {
            _window = found;
            Logger.Log(found != IntPtr.Zero ? $"游戏窗口句柄 {found}" : "还没找到游戏窗口");
        }
    }

    private static bool Ours(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        GetWindowThreadProcessId(hwnd, out var owner);
        return owner == OwnPid;
    }

    /// <summary>
    /// 游戏窗口在前台时把焦点交还给启动前的窗口（游戏是前台进程，有权交出前台）；前台是别的窗口时记下它，下次交还给它
    /// （玩家中途换了窗口，就还给玩家正在用的那个）。
    /// </summary>
    private static void GiveBackFocus()
    {
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero)
        {
            return;
        }

        if (!Ours(fg))
        {
            _giveBackTo = fg;
            return;
        }

        _focusTaken++;
        if (_giveBackTo == IntPtr.Zero || !IsWindow(_giveBackTo))
        {
            if (_focusFailed++ == 0)
            {
                Logger.Warning("游戏窗口在前台，但不知道该把焦点还给谁（启动前的窗口已关闭，或没有给 -rhythmhint-refocus）");
            }

            return;
        }

        var ok = SetForegroundWindow(_giveBackTo) && GetForegroundWindow() == _giveBackTo;
        if (ok)
        {
            _focusReturned++;
            if (_focusReturned <= 5)
            {
                Logger.Log($"游戏窗口拿到了前台，已把焦点交还给 {_giveBackTo}（第 {_focusReturned} 次）");
            }
        }
        else if (_focusFailed++ < 5)
        {
            Logger.Warning($"把焦点交还给 {_giveBackTo} 失败（前台现在是 {GetForegroundWindow()}）");
        }
    }

    /// <summary>把游戏窗口挪到所有屏幕的右边外面、放到最底层（不激活）；已经在外面就不动。</summary>
    private static void MoveAway(bool first)
    {
        if (_window == IntPtr.Zero || !GetWindowRect(_window, out var rect))
        {
            return;
        }

        var left = GetSystemMetrics(SmXVirtualScreen);
        var top = GetSystemMetrics(SmYVirtualScreen);
        var right = left + GetSystemMetrics(SmCxVirtualScreen);
        if (rect.Left >= right)
        {
            return;
        }

        var x = right + 200;
        var y = top + 40;
        var ok = SetWindowPos(_window, HwndBottom, x, y, 0, 0, SwpNoSize | SwpNoActivate | SwpNoOwnerZOrder);
        _moves++;
        if (first || _moves <= 5)
        {
            Logger.Log($"游戏窗口（{rect.Left},{rect.Top}–{rect.Right},{rect.Bottom}）挪到屏幕外 {x},{y} 并放到最底层：{(ok ? "成功" : "失败 " + Marshal.GetLastWin32Error())}");
        }
    }

    private static int _ummClosed;

    /// <summary>
    /// UMM 自己的窗口（UMM 设了「启动时显示」时进游戏就打开）会盖在截图上：开着就关上。ToggleWindow 只改这次运行的开关状态，
    /// 不存 UMM 的设置（2026-12-14 反编译 UMM 0.33.3 核实）。
    /// </summary>
    private static void HideUmmWindow()
    {
        var ui = UnityModManagerNet.UnityModManager.UI.Instance;
        if (ui == null || !ui.Opened)
        {
            return;
        }

        ui.ToggleWindow(false);
        if (++_ummClosed <= 3)
        {
            Logger.Log("关上了 UMM 的窗口（会盖住截图；只关这次运行的窗口，不改 UMM 的「启动时显示」设置）");
        }
    }

    /// <summary>游戏或 Unity 切成了全屏：改回窗口模式（全屏会盖住玩家的屏幕）。结束前屏幕设置会写回原值。</summary>
    private static void KeepWindowed()
    {
        if (Screen.fullScreenMode == FullScreenMode.Windowed)
        {
            return;
        }

        _fullscreenFixes++;
        Logger.Warning($"游戏是 {Screen.fullScreenMode}，改回窗口模式（第 {_fullscreenFixes} 次）");
        Screen.fullScreenMode = FullScreenMode.Windowed;
    }

    /// <summary>结束时把焦点、窗口的情况写进状态文件。</summary>
    private static void WindowChecks()
    {
        Checks["foregroundFullscreen"] = _foregroundFullscreen;
        Checks["window"] = _window.ToInt64();
        Checks["focusTakenFrames"] = _focusTaken;
        Checks["focusReturned"] = _focusReturned;
        Checks["focusReturnFailed"] = _focusFailed;
        Checks["windowMoves"] = _moves;
        Checks["fullscreenFixes"] = _fullscreenFixes;
        var offscreen = _window != IntPtr.Zero && GetWindowRect(_window, out var rect)
            && rect.Left >= GetSystemMetrics(SmXVirtualScreen) + GetSystemMetrics(SmCxVirtualScreen);
        Checks["windowOffscreen"] = offscreen;
        Logger.Log($"焦点：游戏窗口在前台 {_focusTaken} 帧，交还成功 {_focusReturned} 次、失败 {_focusFailed} 次；窗口挪到屏幕外 {_moves} 次，现在{(offscreen ? "在" : "不在")}屏幕外；改回窗口模式 {_fullscreenFixes} 次");
    }

    // ---------- user32 ----------

    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpNoOwnerZOrder = 0x0200;
    private static readonly IntPtr HwndBottom = new(1);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect32
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr param);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr param);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect32 rect);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
}
