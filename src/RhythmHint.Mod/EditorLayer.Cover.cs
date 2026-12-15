using System;
using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

/// <summary>
/// 进编辑器、编辑器里载入关卡、从此处试玩时盖上 Mod 统一的加载界面（<see cref="LoadingScreen"/>；2026-12-14 用户：所有过渡的地方都套用 Mod 专属的加载界面）。
/// 先盖上，盖满后才真正动手（打开编辑器、让游戏载入关卡、重开关卡），动手的那一步报准备好以后加载界面自己揭开；
/// 编辑器的页面等揭开时才开始分批搭起来（盖着的时候搭完了就看不到了）。
/// 从试玩回到编辑器只是游戏暂停、不载入，不盖（来回试玩要快），用编辑器自己的幕布。
/// </summary>
internal sealed partial class EditorLayer
{
    private Action? _onCovered;                     // 盖满后要做的事（做完清空）
    private Func<bool> _coverReady = () => true;     // 做完以后什么时候可以揭开
    private Func<float> _coverProgress = () => 1;    // 加载条填到哪
    private bool _awaitReveal;                       // 揭开时页面开始搭

    /// <summary>加载界面正在盖上，盖满前还没动手。</summary>
    private bool CoverPending => _onCovered != null;

    /// <summary>
    /// 盖上加载界面，盖满后做 whenCovered；ready 为真时揭开，progress 是加载条（0–1）。
    /// ready 在动手失败、编辑器被关掉时也要为真，免得一直盖着。
    /// </summary>
    private void Cover(string title, string note, Action whenCovered, Func<bool> ready, Func<float> progress)
    {
        _onCovered = whenCovered;
        _coverReady = ready;
        _coverProgress = progress;
        if (LoadingScreen.Begin(Ok, Lang.T("手序编辑器"), title, note, string.Empty, CoverStatus))
        {
            RunCovered(); // 上一次还没揭开：已经盖满，马上动手
        }
    }

    private LoadingScreen.Status CoverStatus() =>
        _onCovered != null ? new LoadingScreen.Status(0.08f, false) : new LoadingScreen.Status(Mathf.Clamp01(_coverProgress()), _coverReady());

    /// <summary>每帧：盖满了就动手；开始揭开时让页面从现在开始搭。</summary>
    private void TickCover()
    {
        if (_onCovered != null)
        {
            if (LoadingScreen.Covered)
            {
                RunCovered();
            }

            return;
        }

        if (_awaitReveal && (!LoadingScreen.Active || !LoadingScreen.Covered))
        {
            _awaitReveal = false;
            _pageAt = Now + LoadingScreen.RevealDelay;
            _listAt = _pageAt;
        }
    }

    private void RunCovered()
    {
        var run = _onCovered;
        _onCovered = null;
        _awaitReveal = true;
        run?.Invoke();
    }

    /// <summary>出错时：不再等，让加载界面揭开。</summary>
    private void ReleaseCover()
    {
        _onCovered = null;
        _coverReady = () => true;
        _coverProgress = () => 1;
    }

    private string? _preparedLanguage;
    private int _preparedDialogs;

    // Unity 的文字测量与 Font.RequestCharactersInTexture 有各自的缓存。
    // 在幕布完全盖住时每帧预排一个子窗口；不打开输入框，不读写草稿，也不触发文件夹扫描。
    private void PrepareDialogs(Rect whole)
    {
        if (_preparedLanguage != Lang.Current)
        {
            _preparedLanguage = Lang.Current;
            _preparedDialogs = 0;
        }

        if (_preparedDialogs >= 3 || (_preparedDialogs == 2 && _session == null))
        {
            return;
        }

        // 只在 Repaint，且禁用真实输入。让 IMGUI 也预排 TextField / TextArea，而不是普通标签。
        var saved = (Alpha, _ui.Interactive, _ui.Scope, _ui.Clip, _ui.Hue, GUI.enabled);
        GUI.enabled = false;
        _ui.Interactive = true;
        _ui.Scope = "ed:";
        _ui.Clip = whole;
        Alpha = 0;
        try
        {
            switch (_preparedDialogs++)
            {
                case 0:
                    DrawerContents(null, new Rect(whole.xMax - DrawerWidth + 44, 40, DrawerWidth - 88, whole.height - 80));
                    break;
                case 1:
                    if (!_browsing)
                    {
                        DrawBrowser(whole);
                    }

                    break;
                case 2:
                    if (!_saving && _session != null)
                    {
                        DrawSaveDialog(whole, _session);
                    }

                    break;
            }
        }
        finally
        {
            (Alpha, _ui.Interactive, _ui.Scope, _ui.Clip, _ui.Hue, GUI.enabled) = saved;
        }
    }

    /// <summary>页面等揭开时再搭：盖着的时候先推到很远以后（揭开时 <see cref="TickCover"/> 改回现在）。</summary>
    private void DeferPage()
    {
        _editorMotion.Snap(true); // 加载界面已经盖着，不用编辑器自己的幕布
        _directSwap = false;
        _pageAt = Now + 1000;
    }
}
