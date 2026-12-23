#if RHYTHMHINT_DEV
using System;
using System.Collections;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace RhythmHint;

/// <summary>
/// escapeCloses：打歌中（先 playLevel）或回放中（先 openReplay，带 keepFocus）核对 Esc 关设置窗口、这一下不交给游戏（2026-12-16 用户：F8 窗口按 Esc 也能关闭）。
/// 窗口在屏幕外、没有焦点，真按键进不来（给窗口发按键消息 Unity 也不认），所以只在这个测试进程里模拟：补 UnityEngine.Input 的三个读键方法，
/// 同时往游戏的异步输入队列放一对 Esc 按下、松开，游戏的两条读键路都收到。
/// 打歌中关上窗口以后再按一次，游戏应当暂停：说明 Esc 真的到得了游戏，前一次没暂停不是因为没收到。回放中游戏收不到真按键（回放只放录下的），不做这一步。
/// </summary>
internal static partial class AutoShot
{
    private static bool _testKeysPatched;
    private static int _escapesSeen;
    private static int _escapeDownAt = -1;
    private static int _escapeUpAt = -1;
    private static int _escapeEvent; // 要放进异步队列的 Esc：1 按下，-1 松开（EnterUpdateInput 里放）

    private static IEnumerator EscapeCloses()
    {
        KeepFocus();
        PatchTestKeys();
        var running = _gameRunning;
        _gameRunning = true; // 平时每帧把键盘标成被占着（EndOfFrames），Esc 会一直被挡住
        yield return CheckEscape();
        _gameRunning = running;
    }

    private static IEnumerator CheckEscape()
    {
        var window = Window(Main.Overlay ?? throw new InvalidOperationException("Overlay is not running"));
        var replay = ReplayPlayer.Active;
        var name = replay ? "escapeReplay" : "escapePlay";
        yield return PlayOn();
        var playing = !ReplayApi.Paused();
        yield return OpenSettings("keys", 1, 1);
        playing &= window.Visible && !ReplayApi.Paused();
        _escapesSeen = 0;
        yield return PressEscape();
        Checks[name + "Ready"] = playing && _escapesSeen == 1;
        Checks[name + "Closed"] = !window.Visible;
        Checks[name + "KeptPlaying"] = !ReplayApi.Paused();
        if (replay)
        {
            yield break;
        }

        yield return PressEscape();
        Checks[name + "PausesWhenClosed"] = _escapesSeen == 2 && ReplayApi.Paused();
    }

    /// <summary>
    /// dragSlider：打开 page 页、滚到 id 这条滑条，当作正按着它拖（窗口只留这一行），按 values 改内存里的设置，截一张；松手后再截一张。
    /// </summary>
    private static IEnumerator DragSlider(JObject step)
    {
        var id = Text(step, "id", "panelop");
        var name = Text(step, "name", "drag-" + id);
        yield return OpenSettings(Text(step, "page", "display"), (int)Num(step, "step", 1), 3.2f, Text(step, "page", "display") is "wizard" or "overview" ? string.Empty : id);
        var ui = GetField(Window(Main.Overlay!), typeof(SettingsWindow), "_ui") ?? throw new MissingFieldException(nameof(SettingsWindow), "_ui");
        GUIUtility.hotControl = 987654;
        SetField(ui, typeof(Ui), "_soloId", id);
        SetField(ui, typeof(Ui), "_soloHeld", true);
        yield return SetSettings(step, 0.8f);
        Checks[name + "Hidden"] = ((Ui)ui).Solo;
        yield return Shot(name);
        GUIUtility.hotControl = 0;
        yield return Wait(0.8f);
        Checks[name + "Back"] = ((Ui)ui).Solo;
        yield return Shot(name + "-released");
    }

    /// <summary>planDrawer：展开或收起排键页顶上选排法的下拉框（先用 settings 打开排键页）。</summary>
    private static IEnumerator PlanDrawer(bool open, float settle)
    {
        SetField(Window(Main.Overlay!), typeof(SettingsWindow), "_planOpen", open);
        yield return Wait(settle);
    }

    /// <summary>playOn：回放停着时接着播。</summary>
    private static IEnumerator PlayOn()
    {
        for (var i = 0; i < 5 && ReplayPlayer.Active && ReplayPlayer.Paused; i++)
        {
            ReplayPlayer.PlayOrPause();
            yield return Wait(0.5f);
        }
    }

    /// <summary>textInk：量各种字体在框里偏了多少（正数是偏下，占字号的百分之几），写进检查项 ink。</summary>
    private static IEnumerator MeasureInk()
    {
        foreach (var face in new[] { WindowSkin.Face.Body, WindowSkin.Face.Display, WindowSkin.Face.Mono })
        {
            foreach (var bold in new[] { false, true })
            {
                foreach (var sample in new[] { "0", "\u56fd", "0\u56fd" })
                {
                    TextInk.Span(face, bold, 20, sample);
                }
            }
        }

        yield return Wait(0.5f);
        var found = new Newtonsoft.Json.Linq.JObject();
        foreach (var (name, low) in TextInk.Results())
        {
            found[name] = low;
        }

        Checks["ink"] = found;
    }

    private static IEnumerator PressEscape()
    {
        _escapeDownAt = Time.frameCount + 1;
        _escapeUpAt = _escapeDownAt + 8;
        _escapeEvent = 1; // 下一帧游戏取按键时放进队列，同一帧 Input 也读到按下
        while (Time.frameCount <= _escapeUpAt)
        {
            yield return null;
            if (Time.frameCount == _escapeUpAt - 1)
            {
                _escapeEvent = -1;
            }

            if (Input.GetKeyDown(KeyCode.Escape))
            {
                _escapesSeen++;
            }
        }

        yield return Wait(0.6f);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void PatchTestKeys()
    {
        if (_testKeysPatched)
        {
            return;
        }

        _testKeysPatched = true;
        foreach (var (method, hook) in new[] { ("GetKeyDown", nameof(TestKeyDown)), ("GetKey", nameof(EscapeHeld)), ("GetKeyUp", nameof(EscapeUp)) })
        {
            Patcher().Patch(AccessTools.Method(typeof(Input), method, new[] { typeof(KeyCode) }), postfix: Hook(hook));
        }
    }

    private static int _spaceAt = -1;

    private static void TestKeyDown(KeyCode __0, ref bool __result) =>
        __result |= (__0 == KeyCode.Escape && Time.frameCount == _escapeDownAt)
            || (__0 == KeyCode.Space && Time.frameCount == _spaceAt);

    private static void EscapeHeld(KeyCode __0, ref bool __result) =>
        __result |= __0 == KeyCode.Escape && _escapeDownAt >= 0 && Time.frameCount >= _escapeDownAt && Time.frameCount < _escapeUpAt;

    private static void EscapeUp(KeyCode __0, ref bool __result) => __result |= __0 == KeyCode.Escape && Time.frameCount == _escapeUpAt;
}
#endif
