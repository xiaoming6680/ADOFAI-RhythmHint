using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace RhythmHint;

/// <summary>
/// 自动截图脚本的每一步（格式见 docs/自动截图测试.md）。设置窗口、手序编辑器、引导动画的私有成员用反射调用：
/// 这些文件别的会话经常在改，这里不改它们的代码；成员改名后反射找不到，这一步会失败并在状态文件里写明找不到哪个成员。
/// </summary>
internal static partial class AutoShot
{
    private const BindingFlags AnyMember = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    /// <summary>按顺序执行每一步；任何一步出错（包括反射调用的界面代码抛出的异常）就记下原因、还原后退出。</summary>
    internal static IEnumerator Run()
    {
        if (_state == "failed")
        {
            Finish("failed");
            yield break;
        }

        _state = "running";
        for (_step = 0; _step < Steps.Count; _step++)
        {
            var step = Steps[_step];
            var name = (string?)step["do"] ?? string.Empty;
            Logger.Log($"第 {_step + 1}/{Steps.Count} 步：{step.ToString(Formatting.None)}");
            WriteStatus();
            var body = Step(name, step);
            if (body == null)
            {
                Logger.Error($"第 {_step + 1} 步：不认识的步骤 {name}");
                Finish("failed");
                yield break;
            }

            // 自己展开嵌套的等待（不交给 Unity 跑嵌套协程）：嵌套里抛的异常也能接住
            var stack = new Stack<IEnumerator>();
            stack.Push(body);
            while (stack.Count > 0)
            {
                var top = stack.Peek();
                object? current;
                try
                {
                    if (!top.MoveNext())
                    {
                        stack.Pop();
                        continue;
                    }

                    current = top.Current;
                }
                catch (Exception ex)
                {
                    // 反射调到的界面代码可能抛出任何异常：必须接住、写进状态文件并结束，否则协程悄悄停掉，启动脚本只能等到超时
                    Logger.Error($"第 {_step + 1} 步（{name}）出错：{Inner(ex)}");
                    Finish("failed");
                    yield break;
                }

                if (current is IEnumerator nested)
                {
                    stack.Push(nested);
                    continue;
                }

                yield return current;
            }

            if (_finishing)
            {
                yield break;
            }
        }

        Finish("done");
    }

    private static string Inner(Exception ex) =>
        ex is TargetInvocationException { InnerException: { } inner } ? inner.GetType().Name + ": " + inner.Message : ex.GetType().Name + ": " + ex.Message;

    private static IEnumerator? Step(string name, JObject step) => name switch
    {
        "motionCheck" => TestMotionCheck(step),
        "waitReady" => WaitReady(Num(step, "timeout", 120), Num(step, "settle", 1)),
        "wait" => Wait(Num(step, "seconds", 1)),
        "shot" => Shot(Text(step, "name", "shot")),
        "perf" => MeasureFrames(step),
        "nativeEditor" => NativeEditor(step),
        "motion" => TraceMotion(step),
        "viewport" => ViewportShot(step),
        "awaitSummary" => AwaitSummary(Num(step, "timeout", 180)),
        "trialResult" => TrialResult(Num(step, "timeout", 30)),
        "settings" => OpenSettings(Text(step, "page", "overview"), (int)Num(step, "step", 1), Num(step, "settle", 1.5f), Text(step, "row", string.Empty)),
        "closeSettings" => CloseSettings(Num(step, "settle", 0.6f)),
        "editorLibrary" => EditorLibrary(Num(step, "timeout", 30), Num(step, "settle", 2.5f)),
        "editorOpenLevel" => EditorOpenLevel(ExpandPath(Text(step, "path", string.Empty)), Num(step, "timeout", 60), Num(step, "settle", 2.5f)),
        "editorSelectNote" => EditorSelectNote((int)Num(step, "note", 1), Num(step, "settle", 1.2f)),
        "editorPosition" or "editorSaveName" => EditorInput(name, step),
        "editTools" => EditTools(step),
        "followFingering" => FollowFingering((bool?)step["repair"] == true),
        "batchImport" => TestBatchImport(),
        "importEntry" => TestImportEntry(),
        "editorStart" => TestIntroAudio(),
        "editorLoop" => TestEditorLoop(),
        "folderTabs" => TestFolderTabs(step),
        "libraryListen" => TestListen(ExpandPath(Text(step, "path", ""))),
        "ratings" => CheckRatings(step),
        "libraryScale" => CheckLibraryScale(step),
        "ratingControls" => TestRatingControls(),
        "shareImport" => TestSharedLevel((bool?)step["capture"] == true, (bool?)step["play"] == true),
        "closeEditor" => CloseEditor(Num(step, "settle", 1)),
        "intro" => PlayIntro(step),
        "set" => SetSettings(step, Num(step, "settle", 1)),
        "playLevel" => PlayLevel(step),
        "panelJudgment" => TestPanelJudgment(step),
        "cursorCheck" => CheckCursor(step),
        "libraryPerf" => TestLibraryPerformance(step),
        "appearance" => TestAppearance(step),
        "stopLevel" => StopLevelStep(Num(step, "settle", 0.5f)),
        "openReplay" => OpenReplay(step),
        "replaySession" => WatchSession(step),
        "replayDetail" => ReplayDetail(),
        "escapeCloses" => EscapeCloses(),
        "textInk" => MeasureInk(),
        "playOn" => PlayOn(),
        "dragSlider" => DragSlider(step),
        "slideThrough" => SlideThrough(step),
        "planDrawer" => PlanDrawer((bool?)step["open"] ?? true, Num(step, "settle", 0.8f)),
        "recordSession" => RecordSession(step),
        "editorReturn" => EditorReturn(step),
        "quit" => Quit(),
        _ => null,
    };

    private static float Num(JObject step, string key, float fallback) => (float?)step[key] ?? fallback;

    private static string Text(JObject step, string key, string fallback) => (string?)step[key] ?? fallback;

    // ---------- 等待 ----------

    private static IEnumerator Wait(float seconds)
    {
        var until = Time.realtimeSinceStartup + seconds;
        while (Time.realtimeSinceStartup < until)
        {
            yield return null;
        }
    }

    /// <summary>上一次 <see cref="WaitFor"/> 为什么没等到：等到了为 null，超时为 "timeout"，条件抛异常时是异常的类型和消息。</summary>
    private static string? _waitProblem;

    /// <summary>
    /// 等到 ready 为真，最多 timeout 秒。没等到时 <see cref="_waitProblem"/> 写明原因，由调用的一步写日志（日志要写清在等什么）并结束。
    /// </summary>
    private static IEnumerator WaitFor(Func<bool> ready, float timeout)
    {
        _waitProblem = null;
        var until = Time.realtimeSinceStartup + timeout;
        while (true)
        {
            try
            {
                if (ready())
                {
                    yield break;
                }
            }
            catch (Exception ex)
            {
                // 条件里读的是反射拿到的界面状态，抛什么都可能：交给调用的一步记下原因、结束
                _waitProblem = Inner(ex);
                yield break;
            }

            if (Time.realtimeSinceStartup > until)
            {
                _waitProblem = "timeout " + timeout + " s";
                yield break;
            }

            yield return null;
        }
    }

    /// <summary>等游戏载入完：Mod 的加载提示收起、没有加载界面和引导动画、在主菜单（选关世界）里。</summary>
    private static IEnumerator WaitReady(float timeout, float settle)
    {
        var nextLog = Time.realtimeSinceStartup + 10;
        yield return WaitFor(() =>
        {
            var ready = Main.Overlay != null && StartupToast.Finished && !LoadingScreen.Active && !Intro.Active && InMenu();
            if (!ready && Time.realtimeSinceStartup > nextLog)
            {
                nextLog = Time.realtimeSinceStartup + 10;
                Logger.Log($"还在等游戏载入：场景 {SceneName()}，加载提示{(StartupToast.Finished ? "已收起" : "未收起")}，加载界面{(LoadingScreen.Active ? "盖着" : "没有")}");
            }

            return ready;
        }, timeout);
        if (_waitProblem != null)
        {
            Logger.Error($"没等到游戏进入主菜单（{_waitProblem}，场景 {SceneName()}）");
            Finish("failed");
            yield break;
        }

        Logger.Log($"游戏已载入（场景 {SceneName()}）");
        yield return Wait(settle);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool InMenu() => ADOBase.isLevelSelect;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string SceneName() => ADOBase.sceneName ?? string.Empty;

    // ---------- 截图 ----------

    private static IEnumerator Shot(string name)
    {
        yield return new WaitForEndOfFrame();
        Capture(name, null);
    }

    /// <summary>
    /// 在一帧画完以后（WaitForEndOfFrame）读出整个画面存成 PNG：读的是后台缓冲，窗口在屏幕外、不在前台也一样。
    /// 同步写文件，写完马上记进状态文件；顺便算平均亮度，几乎全黑时警告（窗口不渲染时会这样）。
    /// </summary>
    private static void Capture(string name, JObject? extra)
    {
        var w = Screen.width;
        var h = Screen.height;
        var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
        var saved = RenderTexture.active;
        RenderTexture.active = null;
        try
        {
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0, false);
            tex.Apply(false);
            var png = tex.EncodeToPNG();
            var file = UniqueFile(name);
            File.WriteAllBytes(file, png);
            var luma = MeanLuma(tex);
            var info = new JObject
            {
                ["name"] = name,
                ["file"] = file,
                ["width"] = w,
                ["height"] = h,
                ["bytes"] = png.Length,
                ["meanLuma"] = Math.Round(luma, 1),
                ["keyCount"] = Main.Overlay?.Frame.Keys,
                ["tier"] = Main.Overlay?.Frame.DifficultyTier,
                ["levelTier"] = Main.Overlay?.Current.Snapshot?.Tier,
                ["estimate"] = Main.Overlay?.Current.Snapshot?.Estimate,
                ["tuf"] = Main.Overlay?.Current.Snapshot?.Difficulty.Official?.Name,
                ["tufId"] = Main.Overlay?.Current.Snapshot?.Difficulty.Official?.LevelId,
                ["tufPlanned"] = Main.Overlay?.Current.Snapshot?.PlanDifficulty.Official?.Name,
                ["tufBadge"] = Main.Overlay?.Frame.Official?.Name,
                ["demoTier"] = Main.Overlay?.Frame.DemoTier,
                ["demoBadge"] = Main.Overlay?.Frame.LevelTier == null,
                ["choice"] = Main.Overlay?.Current.Snapshot?.Fingering.KeyChoice.Reason.ToString(),
                ["elapsed"] = Math.Round(Elapsed, 2),
            };
            if (extra != null)
            {
                info.Merge(extra);
            }

            Shots.Add(info);
            Logger.Log($"截图 {name}：{file}（{w}×{h}，{png.Length / 1024} KB，平均亮度 {luma:0.0}）");
            if (luma < 1)
            {
                Logger.Warning($"截图 {name} 几乎全黑：窗口可能没有在渲染");
            }
        }
        finally
        {
            RenderTexture.active = saved;
            UnityEngine.Object.Destroy(tex);
        }

        WriteStatus();
    }

    private static double MeanLuma(Texture2D tex)
    {
        var pixels = tex.GetPixels32();
        long sum = 0;
        var count = 0;
        for (var i = 0; i < pixels.Length; i += 97)
        {
            var p = pixels[i];
            sum += ((p.r * 299) + (p.g * 587) + (p.b * 114)) / 1000;
            count++;
        }

        return count == 0 ? 0 : (double)sum / count;
    }

    private static string UniqueFile(string name)
    {
        var clean = new string(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray()).Trim();
        if (clean.Length == 0)
        {
            clean = "shot";
        }

        var file = Path.Combine(_outputDir, clean + ".png");
        for (var i = 2; File.Exists(file); i++)
        {
            file = Path.Combine(_outputDir, $"{clean}-{i}.png");
        }

        return file;
    }

    // ---------- 设置窗口 ----------

    private static SettingsWindow Window(Overlay overlay) =>
        (SettingsWindow?)GetField(overlay, typeof(Overlay), "_window") ?? throw new MissingFieldException(nameof(Overlay), "_window");

    private static IEnumerator OpenSettings(string page, int wizardStep, float settle, string row = "")
    {
        yield return LeaveEditorAndIntro();
        var overlay = Main.Overlay ?? throw new InvalidOperationException("Overlay is not running");
        var window = Window(overlay);
        if (!window.Visible)
        {
            overlay.OpenSettings();
        }

        var type = typeof(SettingsWindow);
        var wizard = (int)(GetField(window, type, "_wizard") ?? -1);
        if (page == "wizard")
        {
            if (wizard < 0)
            {
                Call(window, type, "StartWizard");
            }

            Call(window, type, "WizardStep", Mathf.Max(0, wizardStep - 1));
        }
        else
        {
            if (wizard >= 0)
            {
                Call(window, type, "EndWizard"); // 向导里要存「看过」：设置不落盘，只改内存
            }

            if (page == "overview")
            {
                Call(window, type, "GoHome");
            }
            else
            {
                var category = type.GetNestedType("Category", AnyMember) ?? throw new MissingMemberException(nameof(SettingsWindow), "Category");
                Call(window, type, "Open", Enum.Parse(category, CategoryName(page)), null, row.Length > 0 ? new[] { row } : Array.Empty<string>());
            }
        }

        Logger.Log($"设置窗口：{page}{(page == "wizard" ? " 第 " + wizardStep + " 步" : string.Empty)}");
        yield return Wait(settle);
    }

    /// <summary>脚本里的页名 → SettingsWindow.Category 的成员名。</summary>
    private static string CategoryName(string page) => page switch
    {
        "display" or "look" => "Look",
        "keys" => "Keys",
        "rules" or "fingering" => "Rules",
        "custom" => "Custom",
        "replay" => "Replay",
        "calib" or "calibration" => "Calib",
        "general" => "General",
        _ => throw new ArgumentException("unknown settings page: " + page + " (overview, display, keys, rules, custom, replay, calib, general, wizard)"),
    };

    private static IEnumerator CloseSettings(float settle)
    {
        Main.Overlay?.CloseSettingsWindow();
        yield return Wait(settle);
    }

    /// <summary>手序编辑器开着就关上，引导动画在播就等它放完（它们都盖在设置窗口上面或下面，截图会乱）。</summary>
    private static IEnumerator LeaveEditorAndIntro()
    {
        if (EditorLayer.Covering)
        {
            EditorLayer.Instance?.Close();
            yield return Wait(0.8f);
        }

        yield return IntroOver(20);
    }

    /// <summary>引导动画在播就等它放完；没等到就记下、结束。</summary>
    private static IEnumerator IntroOver(float timeout)
    {
        if (!Intro.Active)
        {
            yield break;
        }

        yield return WaitFor(() => !Intro.Active, timeout);
        if (_waitProblem != null)
        {
            Logger.Error($"没等到引导动画放完（{_waitProblem}）");
            Finish("failed");
        }
    }

    // ---------- 手序编辑器 ----------

    private static EditorLayer Editor() => EditorLayer.Instance ?? throw new InvalidOperationException("EditorLayer is not running");

    private static string Page(EditorLayer editor) => GetField(editor, typeof(EditorLayer), "_page")?.ToString() ?? string.Empty;

    /// <summary>打开编辑器（关卡外打开的是曲库），等加载界面揭开。</summary>
    private static IEnumerator OpenEditor(float timeout)
    {
        yield return IntroOver(20);
        var editor = Editor();
        if (!EditorLayer.Covering)
        {
            Main.Overlay?.CloseSettingsWindow();
            editor.Open();
        }

        yield return WaitFor(() => EditorLayer.Covering && !LoadingScreen.Active, timeout);
        if (_waitProblem != null)
        {
            Logger.Error($"没等到手序编辑器打开（{_waitProblem}）");
            Finish("failed");
        }
    }

    private static IEnumerator EditorLibrary(float timeout, float settle)
    {
        yield return OpenEditor(timeout);
        var editor = Editor();
        if (Page(editor) != "Library")
        {
            Call(editor, typeof(EditorLayer), "ShowLibrary", false);
        }

        Logger.Log("手序编辑器：曲库");
        yield return Wait(settle);
    }

    private static IEnumerator EditorOpenLevel(string path, float timeout, float settle)
    {
        if (!File.Exists(path))
        {
            Logger.Error($"关卡文件不存在：{path}");
            Finish("failed");
            yield break;
        }

        yield return OpenEditor(30);
        var editor = Editor();
        var type = typeof(EditorLayer);
        Call(editor, type, "OpenFile", path);
        var started = Time.realtimeSinceStartup;
        yield return WaitFor(() =>
        {
            var idle = !LoadingScreen.Active && GetField(editor, type, "_loadingPath") == null;
            if (idle && Page(editor) == "Edit")
            {
                return true;
            }

            // 载入失败时编辑器回到曲库、顶上一条提示：把提示写进失败原因
            if (idle && Time.realtimeSinceStartup - started > 2 && Page(editor) == "Library")
            {
                throw new InvalidOperationException("editor went back to the library: " + GetField(editor, type, "_toast"));
            }

            return false;
        }, timeout);
        if (_waitProblem != null)
        {
            Logger.Error($"没等到关卡载入、进入编辑页（{_waitProblem}）：{path}");
            Finish("failed");
            yield break;
        }

        var session = GetField(editor, type, "_session") as EditSession;
        Logger.Log($"手序编辑器：编辑页 {path}（{session?.Doc.Notes.Count ?? 0} 个音符）");
        yield return Wait(settle);
    }

    private static IEnumerator EditorInput(string name, JObject step)
    {
        if (name == "editorPosition")
        {
            Editor().SamplePosition(Num(step, "time", 0), (bool?)step["play"] ?? false, (bool?)step["keepSelection"] ?? false);
        }
        else
        {
            Editor().SampleSaveName(Text(step, "text", string.Empty));
        }

        yield return Wait(Num(step, "settle", 0.5f));
    }

    private static IEnumerator EditorSelectNote(int note, float settle)
    {
        var editor = Editor();
        var type = typeof(EditorLayer);
        if (GetField(editor, type, "_session") is not EditSession session || Page(editor) != "Edit")
        {
            Logger.Error("选音符前要先进入编辑页（editorOpenLevel）");
            Finish("failed");
            yield break;
        }

        var notes = session.Doc.Notes;
        var index = Mathf.Clamp(note - 1, 0, notes.Count - 1);
        session.Tab.Select(index);
        var time = notes[index].HintTime;
        if (type.GetMethods(AnyMember).Any(m => m.Name == "Reveal" && m.GetParameters().Length == 2)) // 还有一个 Reveal(文件夹)，按参数个数认
        {
            Call(editor, type, "Reveal", session, time); // 同键盘换选中：不在视野里就平滑滚过去
        }
        else
        {
            session.ViewTime = time;
        }

        Logger.Log($"手序编辑器：选中第 {index + 1} 个音符（共 {notes.Count} 个，{time:0.000} 秒）");
        yield return Wait(settle);
    }

    private static IEnumerator CloseEditor(float settle)
    {
        EditorLayer.Instance?.Close();
        yield return Wait(settle);
    }

    // ---------- 引导动画 ----------

    /// <summary>
    /// 播放引导动画并在指定时刻截图。走「重播」的路子（先预画再开始，同通用页的重播按钮），firstRun 为真时改成第一次自动播放的样子
    /// （收尾有「接下来完成基础设置」、放完打开设置向导）。「看过」的版本号只在内存里改（设置不落盘）。
    /// 截图时刻是动画自己的时间：每帧走 min(帧时间, 1/30) 秒，要跨过目标的那一帧先把时间往回拨一点，让这一帧正好落在目标上。
    /// </summary>
    private static IEnumerator PlayIntro(JObject step)
    {
        if (EditorLayer.Covering)
        {
            EditorLayer.Instance?.Close();
            yield return Wait(0.8f);
        }

        Main.Overlay?.CloseSettingsWindow(); // 设置窗口是 GUI 窗口，会盖在引导动画上面
        yield return Wait(0.5f);
        var shots = ParseShots(step, "intro");
        var firstRun = (bool?)step["firstRun"] ?? true;
        Intro.Replay();
        yield return WaitFor(() => Intro.Active, 30);
        if (_waitProblem != null)
        {
            Logger.Error($"引导动画没有开始播放（{_waitProblem}）");
            Finish("failed");
            yield break;
        }

        if (firstRun)
        {
            SetField(null, typeof(Intro), "_replay", false);
        }

        Logger.Log($"引导动画开始（{(firstRun ? "第一次播放的样子" : "重播")}），要截 {shots.Count} 张");
        foreach (var (at, name) in shots)
        {
            while (true)
            {
                if (!Intro.Active)
                {
                    Logger.Error($"引导动画在第 {at} 秒之前就结束了");
                    Finish("failed");
                    yield break;
                }

                var t = IntroTime();
                var advance = Mathf.Min(Time.unscaledDeltaTime, 1f / 30f); // 同 Intro.Advance 这一帧要走的时间
                if (t + advance >= at)
                {
                    if (t < at)
                    {
                        SetField(null, typeof(Intro), "_t", at - advance);
                    }

                    break;
                }

                yield return null;
            }

            yield return new WaitForEndOfFrame();
            var actual = IntroTime();
            Capture(name, new JObject { ["introTime"] = Math.Round(actual, 3) });
            if (Mathf.Abs(actual - at) > 0.02f)
            {
                Logger.Warning($"截图 {name} 落在动画第 {actual:0.000} 秒（要的是 {at}）");
            }
        }

        yield return IntroOver(15);
        yield return Wait(Num(step, "after", 1));
    }

    private static float IntroTime() => (float)(GetField(null, typeof(Intro), "_t") ?? -1f);

    private static IEnumerator Quit()
    {
        Finish("done");
        yield break;
    }

    /// <summary>每帧画完以后让游戏收不到按键：游戏的异步输入在后台也可能收到全局按键（玩家在别的窗口打字），不能让它在主菜单里乱走、开始关卡。</summary>
    internal static IEnumerator EndOfFrames()
    {
        var end = new WaitForEndOfFrame();
        while (true)
        {
            yield return end;
            GameInputBlock.Capturing = !_gameRunning || Intro.Blocking || (Main.Overlay is { } overlay && Window(overlay).Visible);
        }
    }

    // ---------- 反射 ----------

    private static object? GetField(object? target, Type type, string name) =>
        (type.GetField(name, AnyMember) ?? throw new MissingFieldException(type.Name, name)).GetValue(target);

    private static void SetField(object? target, Type type, string name, object value) =>
        (type.GetField(name, AnyMember) ?? throw new MissingFieldException(type.Name, name)).SetValue(target, value);

    /// <summary>按名字和参数个数找方法调用（私有的也行）。</summary>
    private static object? Call(object? target, Type type, string name, params object?[] args)
    {
        var method = type.GetMethods(AnyMember).FirstOrDefault(m => m.Name == name && m.GetParameters().Length == args.Length)
            ?? throw new MissingMethodException(type.Name, name);
        return method.Invoke(target, args);
    }
}
