using System;
using UnityEngine;

namespace RhythmHint;

/// <summary>
/// 扭曲类滤镜开着时把砖上的标记画进游戏画面（2026-12-14 用户：感官过载第 0 块开着 Distortion_Dream2，提前标记的圈和砖块错开几十像素，
/// 关掉这个滤镜就对齐了）。滤镜在游戏画面的摄像机 camobj 画完以后把整张画面拉扯一遍，算法只在着色器里、算不回去；
/// 所以这时不在 OnGUI 里画在最上层，改在 camobj 画完场景、滤镜开始之前（Camera.onPostRender）用 GL 画进它的画面，滤镜把标记和砖块一起扭。
/// 只在开着会挪动像素的效果时这样画（<see cref="PictureFilters"/>）；调色、模糊、泛光这些只有颜色变的滤镜开着时照旧画在最上层，标记不被调色、模糊。
/// 镜厅开着时画面不清屏，画进去的标记会留残影，也照旧画在最上层。
/// 布局、避让、动画都是同一套（<see cref="DrawTileLabels"/>），只有画和量字宽分两套：画进画面时走 <see cref="PicturePainter"/>，
/// 坐标按 camobj 自己的画面换算（TileProjector 的 inPicture），画到贴图、自定义帧率拷图、关卡编辑器试玩都在 camobj 的这次渲染里，自然和看到的画面一致。
/// 这一帧画进了画面，OnGUI 里就不再画（<see cref="_pictureFrame"/>）；画进画面出错时这次运行改回画在最上层。
/// </summary>
internal sealed partial class ReplayHud
{
    private bool _inPicture;
    private int _pictureFrame = -1;
    private bool _pictureBroken;
    private string _pictureState = string.Empty;

    private bool _watchingCamera;

    private void WatchReplayCamera(bool active)
    {
        if (_watchingCamera == active) return;
        _watchingCamera = active;
        if (active) Camera.onPostRender += OnCameraPostRender;
        else
        {
            Camera.onPostRender -= OnCameraPostRender;
            _pictureState = string.Empty;
        }
    }

    private void OnDisable() => WatchReplayCamera(false);

    private void OnCameraPostRender(Camera camera)
    {
        if (_pictureBroken || _labelsBroken || !ReplayPlayer.Active || ReplayPlayer.Recording == null || ReplayPlayer.Analysis is not { } analysis)
        {
            _pictureState = string.Empty; // 下一次回放开着滤镜时重新记一行画法
            return;
        }

        string? filter;
        bool mirrors;
        try
        {
            filter = PictureFilters.Moving(camera, out mirrors);
        }
        catch (Exception ex) when (ex is TypeLoadException or MissingMemberException)
        {
            _pictureBroken = true;
            Main.Mod.Logger.Warning($"回放：读游戏摄像机上的滤镜的接口缺失（{ex.Message}），这次运行砖上标记都画在最上层");
            return;
        }

        if (filter == null)
        {
            return; // 不是游戏画面的摄像机
        }

        NotePictureState(camera, filter, mirrors);
        if (filter.Length == 0 || mirrors || WindowSkin.FontOf(WindowSkin.Face.Body) == null)
        {
            return;
        }

        if (!PicturePainter.Begin(camera))
        {
            _pictureBroken = true;
            Main.Mod.Logger.Warning("回放：取不到 UI 默认材质，无法把砖上标记画进游戏画面，这次运行都画在最上层");
            return;
        }

        var savedAlpha = WindowSkin.Alpha;
        WindowSkin.Alpha = 1;
        _inPicture = true;
        try
        {
            DrawTileLabels(analysis, ReplayPlayer.Now);
            _pictureFrame = Time.frameCount;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            // 画进画面这条路出错时退回画在最上层（OnGUI 里照常画），不让回放的其他部分受影响
            _pictureBroken = true;
            Main.Mod.Logger.Warning($"回放：把砖上标记画进游戏画面时出错（{ex.Message}），这次运行改回画在最上层");
        }
        finally
        {
            _inPicture = false;
            WindowSkin.Alpha = savedAlpha;
            PicturePainter.End();
        }
    }

    /// <summary>画法换了时记一行日志（开着哪个滤镜、画到多大的画面上、色彩空间），用户实测时对照。</summary>
    private void NotePictureState(Camera camera, string filter, bool mirrors)
    {
        var state = filter.Length == 0 ? string.Empty : mirrors ? filter + "|mirrors" : filter;
        if (state == _pictureState)
        {
            return;
        }

        _pictureState = state;
        var target = camera.targetTexture;
        Main.Mod.Logger.Log(filter.Length == 0
            ? "回放：没有会挪动画面的滤镜，砖上标记画在最上层"
            : mirrors
                ? $"回放：开着会挪动画面的滤镜 {filter}，但镜厅也开着（画面不清屏，画进去会留残影），砖上标记照旧画在最上层"
                : $"回放：开着会挪动画面的滤镜 {filter}，砖上标记改为画进游戏画面（滤镜之前；"
                    + (target != null ? $"贴图 {target.width}×{target.height}" : $"屏幕 {Screen.width}×{Screen.height}")
                    + $"，视口 {camera.pixelRect}，色彩空间 {QualitySettings.activeColorSpace}）");
    }

    // ---------- 砖上标记的画法：画进画面时走 PicturePainter，否则同回放界面的其他部分（IMGUI） ----------

    private void MarkFill(Rect r, Color c, float radius)
    {
        if (_inPicture)
        {
            PicturePainter.Fill(r, WindowSkin.Fade(c), radius);
        }
        else
        {
            WindowSkin.Fill(r, c, radius);
        }
    }

    private void MarkStroke(Rect r, Color c, float width, float radius)
    {
        if (_inPicture)
        {
            PicturePainter.Stroke(r, WindowSkin.Fade(c), width, radius);
        }
        else
        {
            WindowSkin.Stroke(r, c, width, radius);
        }
    }

    /// <summary>标签底下的一圈淡淡的暗边（小字压在游戏画面上时看得清），按当前画法画。</summary>
    private void MarkShadow(Rect r, float radius, float strength)
    {
        for (var i = 1; i <= 3; i++)
        {
            var grow = S(2.5f) * i;
            MarkFill(new Rect(r.x - grow, r.y - grow + S(2), r.width + (grow * 2), r.height + (grow * 2)), new Color(0, 0, 0, 0.09f * strength / i), radius + grow);
        }
    }

    private void MarkText(Rect r, string text, int size, Color color, WindowSkin.Face face = WindowSkin.Face.Body, bool bold = false, TextAnchor anchor = TextAnchor.MiddleLeft)
    {
        if (!_inPicture)
        {
            Text(r, text, size, color, face, bold, anchor);
        }
        else if (WindowSkin.FontOf(face) is { } font)
        {
            PicturePainter.Text(r, text, font, size, MarkStyle(face, bold), anchor, WindowSkin.Fade(color));
        }
    }

    /// <summary>一段字的宽度：画进画面时按 TextGenerator 量（和画出来的一致），否则同 <see cref="MeasureText"/>。</summary>
    private float MarkWidth(string text, int size, WindowSkin.Face face = WindowSkin.Face.Body, bool bold = false) =>
        _inPicture && WindowSkin.FontOf(face) is { } font
            ? PicturePainter.Width(text, font, size, MarkStyle(face, bold))
            : MeasureText(text, size, face, bold).x;

    /// <summary>之后画的标记绕 pivot 缩放（弹入弹出、避不开时缩小），返回要还原的 GUI 矩阵；用 <see cref="MarkUnscale"/> 还原。</summary>
    private Matrix4x4 MarkScale(Vector2 pivot, float scale)
    {
        if (_inPicture)
        {
            PicturePainter.PushScale(pivot, scale);
            return Matrix4x4.identity;
        }

        var saved = GUI.matrix;
        GUIUtility.ScaleAroundPivot(new Vector2(scale, scale), pivot);
        return saved;
    }

    private void MarkUnscale(Matrix4x4 saved)
    {
        if (_inPicture)
        {
            PicturePainter.PopScale();
        }
        else
        {
            GUI.matrix = saved;
        }
    }

    /// <summary>同 <see cref="TextStyle"/> 的粗细：标题字体和要加粗的用粗体。</summary>
    private static FontStyle MarkStyle(WindowSkin.Face face, bool bold) => bold || face == WindowSkin.Face.Display ? FontStyle.Bold : FontStyle.Normal;
}
