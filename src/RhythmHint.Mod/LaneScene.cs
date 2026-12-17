using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using RhythmHint.Core;
using UnityEngine;

namespace RhythmHint;

/// <summary>
/// 只在本帧游戏相机剔除前显示网格，画完马上隐藏，避免被暂停、缩略图和其他相机再画一次。
/// OnGUI 以实际完成的帧为准，没画进场景时自动画完整的前景面板。
/// </summary>
internal sealed class LaneScene : IDisposable
{
    private LaneMesh? _mesh;
    private readonly LaneObstacles _obstacles = new();
    internal LaneVisibility Visibility { get; } = new();
    private List<scrFloor>? _floors;
    private bool _maskBroken;
    private OverlayFrame? _frame;
    private Camera? _drawing;
    private int _prepared = -1;
    private int _rendered = -1;
    private int _mode;
    private bool _broken;
    private string? _lastState;

    private Rect _covered;
    internal readonly record struct Pass(int Mode, Rect Covered, LaneOcclusion? Occlusion);
    public Pass Rendered => _rendered == Time.frameCount
        ? new Pass(_mode, _covered, _mode == LaneLayers.Hybrid && !_maskBroken ? _obstacles.Mask : null)
        : default;

    public void Prepare(OverlayFrame frame, Settings s, bool inLevel, List<scrFloor>? floors)
    {
        var mode = s.ActiveLaneRenderMode;
        if (_broken || !inLevel || !LaneLayers.InScene(mode) || frame.Presence * PanelMotion.LanesShown <= .001f)
        {
            Stop();
            return;
        }

        if (_frame == null)
        {
            Camera.onPreCull += BeforeCamera;
            Camera.onPostRender += AfterCamera;
        }
        else if (_drawing != null)
        {
            // 上一次相机中途停用、没有收到 PostRender 时，也要清掉旧网格。
            _mesh?.Hide();
            _drawing = null;
        }

        _frame = frame;
        _floors = floors;
        _mode = mode;
        Visibility.Track(_mode == LaneLayers.Hybrid && !_maskBroken ? floors : null);
        _prepared = Time.frameCount;
        _rendered = -1;
    }

    public void Stop()
    {
        if (_frame == null) return;
        Camera.onPreCull -= BeforeCamera;
        Camera.onPostRender -= AfterCamera;
        _mesh?.Hide();
        _frame = null;
        _floors = null;
        Visibility.Track(null);
        _drawing = null;
        _prepared = _rendered = -1;
        _lastState = null;
    }

    public void Dispose()
    {
        Stop();
        Visibility.Dispose();
        _mesh?.Dispose();
        _mesh = null;
    }

    private void BeforeCamera(Camera camera)
    {
        if (_prepared != Time.frameCount || _frame == null || _drawing != null) return;
        try
        {
            Draw(camera, _frame);
        }
        catch (Exception ex)
        {
            // 老游戏缺接口、材质不可用等只影响后置。不能让异常打断相机或下落提示。
            _broken = true;
            Dispose();
            Main.Mod.Logger.Warning($"下落渲染：无法画进场景，本次运行使用前景叠加。{ex.Message}");
            Main.Mod.Logger.LogException(ex);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Draw(Camera camera, OverlayFrame frame)
    {
        var controller = ADOBase.controller;
        var game = controller != null ? controller.camy : null;
        if (game == null || camera != game.camobj) return;
        _rendered = -1;
        if (game.enableCustomFPS)
        {
            Report("Overlay (level frame rate override)");
            return;
        }

        var moving = PictureFilters.Moving(camera, out var mirrors);
        if (mirrors || !string.IsNullOrEmpty(moving))
        {
            Report("Overlay (hall of mirrors or distortion)");
            return;
        }

        var layer = LayerMask.NameToLayer("Floor");
        if (layer < 0 || (camera.cullingMask & (1 << layer)) == 0 || !TryView(game, camera, out var view))
        {
            Report("Overlay (camera viewport or layer unavailable)");
            return;
        }

        var s = Main.Settings;
        var l = new OverlayLayout(s, frame.Keys, PanelMotion.Pose);
        var shown = frame.Presence * PanelMotion.LanesShown;
        var offset = l.PanelOffset(shown);
        var panel = new Rect(l.PanelX + offset.x, l.PanelY + offset.y, l.PanelWidth, l.PanelHeight);
        // 保持纵横比的游戏贴图可能在侧边留下黑边。只让 OnGUI 补全画幅外的部分。
        var (x0, x1) = LaneLayers.CameraSpan(panel.x, panel.width, view.xMin, view.xMax, Screen.width);
        var (y0, y1) = LaneLayers.CameraSpan(panel.y, panel.height, view.yMin, view.yMax, Screen.height);
        if (x0 >= x1 || y0 >= y1) return;
        _covered = Rect.MinMaxRect(x0, y0, x1, y1);

        _mesh ??= new LaneMesh(layer);
        _mesh.Begin(camera, view, panel);
        if (_mode == LaneLayers.Hybrid && !_maskBroken) _obstacles.Begin(camera, view, panel, _covered);
        LaneView.DrawField(_mesh, frame, l, s, shown);
        if (_mesh.Show())
        {
            _drawing = camera;
            Report(_mode == LaneLayers.Hybrid ? "Hybrid" : "Behind");
        }
    }

    private void AfterCamera(Camera camera)
    {
        if (camera != _drawing) return;
        _mesh?.Hide();
        _drawing = null;
        _rendered = Time.frameCount;
        if (_mode != LaneLayers.Hybrid || _maskBroken) return;
        try
        {
            // 这时 isVisible 已经反映本帧的剔除结果。只读取这一台游戏相机，不碰其他相机。
            _obstacles.Capture(_floors, Visibility.Visible);
        }
        catch (Exception ex)
        {
            _maskBroken = true;
            Main.Mod.Logger.Warning($"下落渲染：本次运行停用遮挡描边，继续使用轨道后置。{ex.Message}");
            Main.Mod.Logger.LogException(ex);
        }
    }

    private void Report(string state)
    {
        if (_lastState == state) return;
        _lastState = state;
        Main.Mod.Logger.Log($"下落渲染：{state}");
    }

    // 使用贴图的关卡由 Overlaycam 显示 quad，游戏相机自己的 pixelRect 不是最终屏幕位置。
    private static bool TryView(scrCamera game, Camera camera, out Rect view)
    {
        view = camera.pixelRect;
        if (camera.targetTexture != null)
        {
            var display = game.Overlaycam;
            var quad = game.quad;
            if (display == null || !display.isActiveAndEnabled || quad == null || !quad.activeInHierarchy) return false;
            var tr = quad.transform;
            var r = camera.rect;
            var origin = new Vector3(r.x - .5f, r.y - .5f, 0);
            var bl = display.WorldToScreenPoint(tr.TransformPoint(origin));
            var br = display.WorldToScreenPoint(tr.TransformPoint(origin + Vector3.right * r.width));
            var tl = display.WorldToScreenPoint(tr.TransformPoint(origin + Vector3.up * r.height));
            if (bl.z <= 0 || Mathf.Abs(bl.x - tl.x) > .5f || Mathf.Abs(bl.y - br.y) > .5f) return false;
            view = Rect.MinMaxRect(bl.x, bl.y, br.x, tl.y);
        }

        view.y = Screen.height - view.yMax;
        return view.width > 0 && view.height > 0;
    }
}
