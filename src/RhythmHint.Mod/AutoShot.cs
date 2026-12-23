using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using HarmonyLib;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace RhythmHint;

/// <summary>
/// 开发用的后台静音自动截图（用法和限制见 docs/自动截图测试.md）：只有带启动参数 <c>-rhythmhint-autoshot 脚本.json</c> 时生效，
/// 按脚本打开设置窗口、手序编辑器、引导动画并截图，做完自己结束。用户授权：做 Mod 时静音后台测试，不影响前台。所以生效以后：
/// 一直静音（AudioListener.volume 每帧保持 0）；不抢前台（焦点交还给启动前的窗口，游戏窗口挪到屏幕外、放到最底层）；
/// 不改玩家的任何设置（Mod 设置不落盘，引导动画和设置向导「看过」只在内存里改；Unity 存在注册表里的窗口大小、全屏这些值结束前写回原样；
/// 编辑进度、录制和帧记录只写这次运行的独立目录）。没有这个参数时 Main.Load 里只看一眼命令行就返回，其余代码都不跑。
/// 这一部分：命令行、开始时的准备、日志和状态文件、结束；窗口和注册表在 AutoShot.Window.cs，脚本的每一步在 AutoShot.Steps.cs。
/// </summary>
internal static partial class AutoShot
{
    private const string ScriptArg = "-rhythmhint-autoshot";
    private const string RefocusArg = "-rhythmhint-refocus";
    private const float DefaultTimeout = 300;

    private static Stopwatch? _clock;
    private static string _runDir = string.Empty;
    private static string _statusPath = string.Empty;
    private static string _runLog = string.Empty;
    private static string _outputDir = string.Empty;
    private static string _state = "starting";
    private static string _message = string.Empty;
    private static int _step = -1;
    private static float _timeout = DefaultTimeout;
    private static bool _finishing;
    private static AutoShotRunner? _runner;
    private static readonly List<JObject> Steps = new();
    private static readonly JArray Shots = new();
    private static readonly JArray Errors = new();
    private static readonly JObject Checks = new();

    // 设置文件里原来的「看过」版本号（这次运行只在内存里调高，不落盘）
    private static int _introOnDisk;
    private static int _guideOnDisk;

    /// <summary>正在自动截图：设置不落盘（见 <see cref="Settings.Save"/>）。</summary>
    public static bool Active { get; private set; }
    internal static List<string>? RatingFolders { get; private set; }
    internal static bool CancelFirstRatingCheck { get; private set; }

    internal static void ReportPrewarm(string name, bool success)
    {
        if (Active) Checks[name + "Prewarmed"] = success;
    }

    internal static bool TestingImport { get; private set; }

    /// <summary>
    /// Main.Load 里读完设置后调用（在迁移默认值那次保存之前）：命令行里没有 -rhythmhint-autoshot 就直接返回。
    /// 有的话马上静音、挡住设置保存、记下屏幕设置、交还焦点、把窗口挪到屏幕外，再读脚本、挂上执行脚本的物体。
    /// </summary>
    public static void Start()
    {
        var args = Environment.GetCommandLineArgs();
        var at = IndexOf(args, ScriptArg);
        if (at < 0)
        {
            return;
        }

        // 第一件事：静音、挡住设置保存（后面任何一步出错都不能出声、不能改设置）
        Active = true;
        AudioListener.volume = 0;
        _clock = Stopwatch.StartNew();
        var script = at + 1 < args.Length ? args[at + 1] : string.Empty;

        // 准备时任何一步出错都不能让 Main.Load 失败（Mod 停用后就没人保持静音、还原设置、结束进程了），所以下面几段都接住所有异常：
        // 记下原因、标成失败，执行者照常挂上，第一帧就还原并结束
        try
        {
            _runDir = SafeDirectory(script);
            PrepareFolders();
            _statusPath = Path.Combine(_runDir, "status.json");
            _runLog = Path.Combine(_runDir, "run.log");
            Logger.Log($"开始：脚本 {script}，命令行 {string.Join(" ", args)}");
            MuteGame();
            PatchPlay();

            var refocusAt = IndexOf(args, RefocusArg);
            var refocus = refocusAt >= 0 && refocusAt + 1 < args.Length && long.TryParse(args[refocusAt + 1], out var hwnd) ? hwnd : 0;
            _foregroundFullscreen = IndexOf(args, "-rhythmhint-fullscreen") >= 0;
            if (!_foregroundFullscreen) StartWindow(refocus);
        }
        catch (Exception ex)
        {
            Logger.Error($"静音、交还焦点或挪走窗口时出错：{ex.GetType().Name}: {ex.Message}");
            _state = "failed";
        }

        try
        {
            StartScreenPrefs();
        }
        catch (Exception ex)
        {
            Logger.Error($"读屏幕设置时出错：{ex.GetType().Name}: {ex.Message}");
            _state = "failed";
        }

        try
        {
            PinSettings();
            ReadScript(script);
            CheckFolders();
        }
        catch (Exception ex)
        {
            Logger.Error($"准备自动截图时出错（脚本 {script}）：{ex.GetType().Name}: {ex.Message}");
            _state = "failed";
        }

        try
        {
            ChooseScreenTarget();
        }
        catch (Exception ex)
        {
            Logger.Error($"定屏幕设置的还原目标时出错：{ex.GetType().Name}: {ex.Message}");
            _state = "failed";
        }

        if (_state == "failed")
        {
            Steps.Clear();
        }

        var host = new GameObject("RhythmHint.AutoShot");
        UnityEngine.Object.DontDestroyOnLoad(host);
        _runner = host.AddComponent<AutoShotRunner>();
        WriteStatus();
    }

    /// <summary>命令行里某个参数的位置（不分大小写）；没有为 -1。</summary>
    private static int IndexOf(string[] args, string name)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>脚本所在的文件夹（状态文件、run.log 写在这里）；脚本路径不合法时用 文档\RhythmHint\AutoShots。</summary>
    private static string SafeDirectory(string script)
    {
        try
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(script));
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
                return dir;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // 路径不合法：退回默认文件夹，读脚本那一步会再报出具体原因
        }

        var fallback = Path.Combine(AutoShotsRoot, "unknown-run");
        Directory.CreateDirectory(fallback);
        return fallback;
    }

    /// <summary>文档\RhythmHint\AutoShots：默认截图位置，也放上一次还原的屏幕设置记录。</summary>
    private static string AutoShotsRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "RhythmHint", "AutoShots");

    /// <summary>脚本里的路径：{Documents} 换成文档文件夹，%变量% 换成环境变量（脚本里不用写死本机的用户名）；空的为空串。</summary>
    private static string ExpandPath(string? path) =>
        string.IsNullOrWhiteSpace(path) ? string.Empty
        : Environment.ExpandEnvironmentVariables(path!.Trim().Replace("{Documents}", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)));

    /// <summary>读脚本：输出文件夹、状态文件、总超时和步骤（格式见 docs/自动截图测试.md）。</summary>
    private static void ReadScript(string path)
    {
        var root = JObject.Parse(File.ReadAllText(path, Encoding.UTF8));
        // 自动检查只处理脚本指定的曲库。启动前填好旧版缓存才能验证不开 F9 的升级。
        if (root["ratingFolders"] is JArray folders)
        {
            CancelFirstRatingCheck = (bool?)root["cancelFirstRatingCheck"] == true;
            RatingFolders = new List<string>();
            foreach (var value in folders)
                RatingFolders.Add(Path.GetFullPath(ExpandPath((string?)value)));
            Main.Settings.EditorFolders = string.Join("|", RatingFolders);
            Main.Settings.PreferTuf = (bool?)root["preferTuf"] ?? true;
            if (root["ratingFixture"] is JValue fixture)
            {
                var source = Path.GetFullPath(ExpandPath((string?)fixture));
                Directory.CreateDirectory(EditSession.ProgressFolder);
                foreach (var name in new[] { "level-stats.tsv", "tuf-ratings-v1.tsv", "recent.json" })
                {
                    var input = Path.Combine(source, name);
                    if (File.Exists(input)) File.Copy(input, Path.Combine(EditSession.ProgressFolder, name));
                }
            }
        }
        var status = ExpandPath((string?)root["status"]);
        if (status.Length > 0)
        {
            _statusPath = Path.GetFullPath(status);
            Directory.CreateDirectory(Path.GetDirectoryName(_statusPath)!);
        }

        var output = ExpandPath((string?)root["output"]);
        _outputDir = output.Length == 0 ? Path.Combine(AutoShotsRoot, DateTime.Now.ToString("yyyyMMdd-HHmmss")) : Path.GetFullPath(output);
        Directory.CreateDirectory(_outputDir);
        _timeout = (float?)root["timeout"] ?? DefaultTimeout;
        if (root["screenPrefs"] is JObject prefs)
        {
            _scriptPrefs = FromJson(prefs); // 指定的屏幕设置还原目标（修复以前被改坏的值时用，见 ChooseScreenTarget）
        }

        foreach (var step in root["steps"] as JArray ?? new JArray())
        {
            if (step is JObject item && item["do"] != null)
            {
                Steps.Add(item);
            }
        }

        if (Steps.Find(s => (string?)s["do"] == "motionCheck") is { } motion)
        {
            Main.Settings.MotionConfigured = Main.Settings.ReduceMotion = false;
            if ((bool?)motion["intro"] == true) Main.Settings.IntroVersion = Main.Settings.GuideVersion = 0;
        }

        TestingImport = Steps.Exists(step => (string?)step["do"] is "shareImport" or "batchImport" or "followFingering"
            || ((string?)step["do"] == "nativeEditor" && (bool?)step["checkReopen"] == true));
        if (Steps.Exists(step => (string?)step["do"] == "recordSession")) ReplaySandbox = ReplayOutput;
        _showHistory = RatingFolders == null && !TestingImport && !Steps.Exists(step =>
            (string?)step["do"] is "editTools" or "panelJudgment" or "editorStart" or "editorLoop" or "nativeEditor");
        Logger.Log($"脚本有 {Steps.Count} 步，截图存到 {_outputDir}，状态文件 {_statusPath}，总超时 {_timeout} 秒");
    }

    /// <summary>
    /// 引导动画、设置向导「看过」的版本号只在内存里调高（设置不落盘），免得进游戏几秒后自动播引导、弹向导，打乱脚本；
    /// 设置文件里的原值不变。脚本里要看引导动画时直接播（见 intro 一步）。
    /// </summary>
    private static void PinSettings()
    {
        var s = Main.Settings;
        s.MotionConfigured = true; // 屏幕外的自动截图不代表玩家机器的正常帧率
        _introOnDisk = s.IntroVersion;
        _guideOnDisk = s.GuideVersion;
        s.IntroVersion = Math.Max(s.IntroVersion, Intro.IntroRevision);
        s.GuideVersion = Math.Max(s.GuideVersion, 1000);
        Checks["introVersionOnDisk"] = _introOnDisk;
        Checks["guideVersionOnDisk"] = _guideOnDisk;
        Logger.Log($"设置不落盘；内存里引导动画版本 {_introOnDisk} → {s.IntroVersion}、设置向导版本 {_guideOnDisk} → {s.GuideVersion}（不写进设置文件）");
    }

    // ---------- 状态文件 ----------

    private static float Elapsed => _clock == null ? 0 : (float)_clock.Elapsed.TotalSeconds;

    /// <summary>状态文件（启动脚本读它判断做完没有）：先写临时文件再换上，读的一方不会读到半份。</summary>
    private static void WriteStatus()
    {
        try
        {
            var status = new JObject
            {
                ["state"] = _state,
                ["step"] = _step + 1,
                ["steps"] = Steps.Count,
                ["message"] = _message,
                ["elapsed"] = Math.Round(Elapsed, 2),
                ["output"] = _outputDir,
                ["runLog"] = _runLog,
                ["shots"] = Shots,
                ["errors"] = Errors,
                ["checks"] = Checks,
            };
            // 启动脚本同时轮询。原子替换，避免删旧文件与移新文件之间读不到状态。
            Core.AtomicFile.WriteAllText(_statusPath, status.ToString(Formatting.Indented));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 状态文件写不了（启动脚本会超时）：只记日志，脚本照常往下做
            Main.Mod.Logger.Warning($"自动截图：状态文件写不了：{ex.Message}");
        }
    }

    /// <summary>
    /// 日志：同时写进 UMM 日志、Player.log 和这次运行的 run.log（UMM 日志半秒才写一次盘，直接结束进程前最后几行可能来不及）。
    /// 叫 Logger 是因为 TranslationTests 把 Logger.Log / Warning / Error 里的中文当作日志、不要求翻译（日志一律中文）。
    /// </summary>
    private static class Logger
    {
        public static void Log(string text) => Write(text, 0);

        public static void Warning(string text) => Write(text, 1);

        public static void Error(string text) => Write(text, 2);

        private static void Write(string text, int level)
        {
            _message = text;
            if (level == 2)
            {
                Errors.Add(text); // 出错的原因也进状态文件
            }

            var line = $"[{Elapsed,7:0.00}s] {text}";
            switch (level)
            {
                case 2:
                    Main.Mod.Logger.Error("自动截图：" + line);
                    break;
                case 1:
                    Main.Mod.Logger.Warning("自动截图：" + line);
                    break;
                default:
                    Main.Mod.Logger.Log("自动截图：" + line);
                    break;
            }

            UnityEngine.Debug.Log("[RhythmHint AutoShot] " + line);
            try
            {
                if (_runLog.Length > 0)
                {
                    File.AppendAllText(_runLog, (level == 2 ? "[ERROR] " : level == 1 ? "[WARN] " : string.Empty) + line + "\n", Encoding.UTF8);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // run.log 写不了：UMM 日志和 Player.log 里照样有
            }
        }
    }

    // ---------- 每帧和结束 ----------

    /// <summary>每帧（AutoShotRunner.Update）：保持静音、看住焦点和窗口、总超时。</summary>
    internal static void Tick()
    {
        KeepMuted();
        TickWindow();
        if (!_finishing && Elapsed > _timeout)
        {
            Logger.Error($"整个脚本超过 {_timeout} 秒还没做完");
            Finish("failed");
        }
    }

    private static int _mutedFrames;
    private static int _volumeResets;
    private static bool _volumeFallback; // 补丁装不上：改用把游戏这次运行的音量设为 0
    private static Harmony? _harmony;

    /// <summary>
    /// 静音：AudioListener.volume 设为 0，并跳过游戏每帧把它设回去的 scrController.UpdateListenerVolume（补丁装不上时改成把游戏内存里的音量设为 0）。
    /// 都是运行时的值，不写存档。
    /// </summary>
    private static void MuteGame()
    {
        AudioListener.volume = 0;
        try
        {
            PatchListenerVolume();
            Logger.Log("已静音：AudioListener.volume = 0，并跳过游戏每帧按自己的音量改回它的 scrController.UpdateListenerVolume");
        }
        catch (Exception ex) when (ex is MissingMethodException or HarmonyException or ArgumentException or TypeLoadException or NullReferenceException or InvalidOperationException)
        {
            _volumeFallback = true;
            ZeroGameVolume();
            Logger.Warning($"跳过游戏设音量的补丁装不上（{ex.GetType().Name}: {ex.Message}），改成把游戏这次运行的音量（scrController.volume，只改内存）设为 0：画面上会出现游戏的静音图标");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void PatchListenerVolume()
    {
        var target = AccessTools.Method(typeof(scrController), "UpdateListenerVolume")
            ?? throw new MissingMethodException(nameof(scrController), "UpdateListenerVolume");

        // scrController.UpdateListenerVolume()：游戏每帧在 LateUpdate 里按自己的音量（scrController.volume）设 AudioListener.volume。
        // 非补不可：Mod 在 Update 里设 0 没用，游戏的 LateUpdate 在后面又设回去，混音用的是游戏设的值（2026-12-14 第一次实测：每帧都被改回 0.18）。
        // 只在自动截图时装；自动截图结束时直接结束进程，不用卸
        Patcher().Patch(target, prefix: Hook(nameof(SkipListenerVolume)));
    }

    /// <summary>自动截图自己的 Harmony（静音、游戏存档、替玩家开始一局这几个补丁），第一次用时建。</summary>
    private static Harmony Patcher() => _harmony ??= new Harmony("rhythmhint.autoshot");

    /// <summary>本类里的私有静态方法做补丁。</summary>
    private static HarmonyMethod Hook(string name) =>
        new(typeof(AutoShot).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic) ?? throw new MissingMethodException(nameof(AutoShot), name));

    /// <summary>补丁：不让游戏按它的音量设 AudioListener.volume，一直保持 0。</summary>
    private static bool SkipListenerVolume()
    {
        AudioListener.volume = 0;
        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ZeroGameVolume() => scrController.volume = 0;

    private static void KeepMuted()
    {
        if (_volumeFallback)
        {
            ZeroGameVolume();
        }

        if (AudioListener.volume != 0)
        {
            _volumeResets++;
            if (_volumeResets <= 5)
            {
                Logger.Warning($"发现 AudioListener.volume 被改成 {AudioListener.volume}，已改回 0");
            }

            AudioListener.volume = 0;
        }

        _mutedFrames++;
    }

    /// <summary>
    /// 结束：停下脚本，过一小会儿（等后台写完）把编辑器进度文件夹、屏幕设置还原，写最后的状态，然后直接结束进程。
    /// 不用 Application.Quit：Unity 在 OnApplicationQuit 之后还会把当前窗口大小、全屏模式写回注册表，盖掉刚还原的值；
    /// 游戏和 UMM 退出时也会各自存一遍设置。直接结束进程这些都不会发生（游戏这次运行没有要存的东西：没玩关卡、没改设置）。
    /// </summary>
    internal static void Finish(string state)
    {
        if (_finishing)
        {
            return;
        }

        _finishing = true;
        if (_state != "failed")
        {
            _state = state;
        }

        Logger.Log(state == "done" ? "脚本做完，准备还原并退出" : "脚本失败，准备还原并退出");
        if (_runner != null)
        {
            _runner.StopAllCoroutines();
            _runner.StartCoroutine(FinishRoutine());
        }
        else
        {
            FinishNow();
        }
    }

    private static System.Collections.IEnumerator FinishRoutine()
    {
        yield return new WaitForSecondsRealtime(0.6f);
        FinishNow();
    }

    private static void FinishNow()
    {
        try
        {
            BackgroundWork.Finish(); // 等测试文件落盘
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            Logger.Warning($"等后台写文件时出错：{ex.Message}");
        }

        // 下面每一段出什么错都要接着往下走：最后一定要结束进程（不然游戏留在后台，启动脚本只能等超时再强制结束，那样就不还原了）
        try
        {
            EndPlay();
        }
        catch (Exception ex)
        {
            Logger.Error($"关掉自动播放时出错：{ex.GetType().Name}: {ex.Message}");
        }

        try
        {
            RestoreScreenPrefs();
        }
        catch (Exception ex)
        {
            Logger.Error($"还原屏幕设置时出错：{ex.GetType().Name}: {ex.Message}");
        }

        try
        {
            Checks["muted"] = _volumeResets == 0;
            Checks["mutedFrames"] = _mutedFrames;
            Checks["volumeResets"] = _volumeResets;
            Checks["settingsSaveBlocked"] = _blockedSaves;
            Checks["gameSavesBlocked"] = _blockedGameSaves;
            Checks["introVersionMemory"] = Main.Settings.IntroVersion;
            Checks["guideVersionMemory"] = Main.Settings.GuideVersion;
            WindowChecks();
            Logger.Log($"静音：检查了 {_mutedFrames} 帧，AudioListener.volume 被改回 {_volumeResets} 次；拦下设置保存 {_blockedSaves} 次、游戏存档 {_blockedGameSaves} 次");
            Logger.Log($"结束（{_state}），截图 {Shots.Count} 张，直接结束进程");
            WriteStatus();
            FlushUmmLog();
        }
        catch (Exception ex)
        {
            Logger.Error($"写最后的状态时出错：{ex.GetType().Name}: {ex.Message}");
        }

        Process.GetCurrentProcess().Kill();
    }

    private static int _blockedSaves;

    /// <summary>Settings.Save 被拦下时调用（记个数，第一次写日志）。</summary>
    internal static void CountBlockedSave()
    {
        _blockedSaves++;
        if (_blockedSaves == 1)
        {
            Logger.Log("拦下一次设置保存（自动截图期间设置不落盘）");
        }
    }

    /// <summary>UMM 日志每半秒才写一次盘：结束进程前让它把缓冲写出去（内部方法，找不到就算了，run.log 里有全部内容）。</summary>
    private static void FlushUmmLog()
    {
        try
        {
            var logger = typeof(UnityModManagerNet.UnityModManager).GetNestedType("Logger", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
            logger?.GetMethod("WriteBuffers", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)?.Invoke(null, null);
        }
        catch (Exception ex) when (ex is System.Reflection.TargetInvocationException or MemberAccessException or ArgumentException)
        {
            // 只是让 UMM 日志完整一点：失败也不影响退出
        }
    }
}

/// <summary>
/// 自动截图（<see cref="AutoShot"/>）挂在 DontDestroyOnLoad 物体上的执行者：Update 每帧看住静音和窗口，协程按顺序执行脚本的每一步。
/// 单独放在顶层（Unity 的组件不放进嵌套类）。
/// </summary>
internal sealed class AutoShotRunner : MonoBehaviour
{
    private void Start()
    {
        StartCoroutine(AutoShot.EndOfFrames());
        StartCoroutine(AutoShot.Run());
    }

    private void Update() => AutoShot.Tick();
}
