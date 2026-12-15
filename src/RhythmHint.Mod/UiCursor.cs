using System;
using UnityEngine;

namespace RhythmHint;

/// <summary>
/// 游戏可在载入关卡、重开或切换暂停时再次隐藏鼠标。所有可操作界面在每帧结束前统一决定是否需要显示光标，
/// 避免从回放切到设置、再进编辑器时互相藏掉鼠标。不更改游戏设置，也不接管输入。
/// </summary>
[DefaultExecutionOrder(10000)]
internal sealed class UiCursor : MonoBehaviour
{
    private ReplayHud? _replay;
    private bool _shownByUs;

    private void Start() => _replay = GetComponent<ReplayHud>();

    private void LateUpdate()
    {
        if (EditorLayer.WantsCursor || Main.Overlay?.SettingsVisible == true || Intro.Blocking ||
            (_replay != null && _replay.isActiveAndEnabled && _replay.WantsCursor))
        {
            if (!Cursor.visible)
            {
                Cursor.visible = true;
                _shownByUs = true;
            }

            return;
        }

        Release();
    }

    private void OnDisable() => Release();

    private void Release()
    {
        if (!_shownByUs) return;
        _shownByUs = false;

        // 暂停菜单、选关、原生编辑界面都需要光标，不能按打开前的旧状态一概隐藏。
        var controller = scrController.instance;
        if (controller == null || controller.paused || !Cursor.visible) return;
        var editing = ADOBase.isLevelEditor;
        if (editing && (ADOBase.editor == null || !ADOBase.editor.playMode)) return;
        if (!editing && !ADOBase.isScnGame) return;

        var state = controller.stateMachine != null && controller.stateMachine.GetState() is States current
            ? current : controller.currentState;
        if ((editing || state is States.PlayerControl or States.Countdown or States.Start or States.Checkpoint) && GameHidesCursor())
            Cursor.visible = false;
    }

    private static bool _hideCursorMissing;

    /// <summary>
    /// 游戏的「游玩时隐藏光标」设置。旧版游戏没有这个接口时（MissingMethodException）退回原来的做法：当作开着，打歌时藏回去；只记一次日志。
    /// 读游戏接口单独放在不内联的方法里，找不到时只在这里抛，接得住（同项目里读游戏接口的规矩）。
    /// </summary>
    private static bool GameHidesCursor()
    {
        if (_hideCursorMissing)
        {
            return true;
        }

        try
        {
            return ReadHideCursor();
        }
        catch (MissingMethodException ex)
        {
            _hideCursorMissing = true;
            Main.Mod.Logger.Log($"光标：这一版游戏没有「游玩时隐藏光标」的接口，打歌时一律藏回光标（{ex.Message}）");
            return true;
        }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static bool ReadHideCursor() => Persistence.GetHideCursorWhilePlaying();
}
