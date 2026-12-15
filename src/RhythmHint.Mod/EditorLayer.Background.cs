using System;
using System.Collections;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace RhythmHint;

internal sealed partial class EditorLayer
{
    // 编辑器本身由 IMGUI 绘制，轨道预览另用 CommandBuffer。只有完全不透明、关卡已停稳后，
    // 才在本帧的渲染阶段跳过游戏自己的关卡相机。Update、切场景和试玩仍能看到原来的相机。
    private Camera? _world, _output;
    private Coroutine? _restoreLoop;
    private bool _backgroundFailed;

    // 编辑页已经拿到独立快照。载入新关、回曲库、试玩和退出过渡都恢复实时跟踪。
    internal static bool EditingSnapshot => Instance != null && Instance._page == Page.Edit &&
        Instance._session != null && Instance.CoveredLevel;

    private bool CoveredLevel => isActiveAndEnabled && _visible && _loadingPath == null && _pendingPause == null && _trial == null
        && !LoadingScreen.Active && !CoverPending && !ReplayPlayer.Active
        && _editorMotion.Opacity >= 1 && (Motion.Reduced || _editorMotion.Position >= 1)
        && ADOBase.isScnGame && !ADOBase.isLevelEditor;

#if RHYTHMHINT_DEV
    internal static bool KeepBackground;
    internal int SkippedWorldFrames { get; private set; }
#endif

    private void SkipCoveredLevel()
    {
        if (!_visible || _backgroundFailed || !CoveredLevel) return;
#if RHYTHMHINT_DEV
        if (KeepBackground) return;
#endif
        try
        {
            HideCameras();
            if (_restoreLoop == null && (_world != null || _output != null))
            {
                _restoreLoop = StartCoroutine(RestoreAfterRendering());
                if (_restoreLoop == null) RestoreCameras();
            }
        }
        catch (Exception ex)
        {
            RestoreCameras();
            _backgroundFailed = true;
            Main.Mod.Logger.Warning($"手序编辑器：保留后台关卡绘制（{ex.Message}）");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void HideCameras()
    {
        var controller = ADOBase.controller;
        if (controller == null || (!controller.paused && controller.state != States.Start)) return;
        var game = controller.camy;
        if (game == null) return;
        Disable(game.camobj, ref _world);
        Disable(game.Overlaycam, ref _output);
#if RHYTHMHINT_DEV
        if (_world != null) SkippedWorldFrames++;
#endif
    }

    private static void Disable(Camera? camera, ref Camera? saved)
    {
        if (camera == null || !camera.isActiveAndEnabled) return;
        saved = camera;
        camera.enabled = false;
    }

    private IEnumerator RestoreAfterRendering()
    {
        var end = new WaitForEndOfFrame();
        while (true)
        {
            yield return end;
            RestoreCameras();
            if (!_visible || !isActiveAndEnabled)
            {
                _restoreLoop = null;
                yield break;
            }
        }
    }

    private void RestoreCameras()
    {
        if (_world != null) _world.enabled = true;
        if (_output != null) _output.enabled = true;
        _world = _output = null;
    }
}
