using System;
using RhythmHint.Core;
using UnityEngine;

namespace RhythmHint;

/// <summary>
/// 砖上的标记在摄像机渲染时用 GL 画，不在 OnGUI 里画：OnGUI 总在游戏的界面文字之后，会盖住歌名（2026-12-16 用户）。有两个时机：
/// 平时由 <see cref="MarkCamera"/> 画在游戏画面之后、游戏界面之前；会挪动画面的滤镜开着时画进游戏画面（下一段）。
/// 取不到 UI 默认材质、画出错时这次运行改回在 OnGUI 里画（盖住歌名，但仍在提示面板下面）。
/// <para>
/// 扭曲类滤镜开着时把砖上的标记画进游戏画面（2026-12-14 用户：感官过载第 0 块开着 Distortion_Dream2，提前标记的圈和砖块错开几十像素，
/// 关掉这个滤镜就对齐了）。滤镜在游戏画面的摄像机 camobj 画完以后把整张画面拉扯一遍，算法只在着色器里、算不回去；
/// 所以这时改在 camobj 画完场景、滤镜开始之前（Camera.onPostRender）画进它的画面，滤镜把标记和砖块一起扭。
/// 只在开着会挪动像素的效果时这样画（<see cref="PictureFilters"/>）；调色、模糊、泛光这些只有颜色变的滤镜开着时照旧画在滤镜之后，标记不被调色、模糊。
/// 镜厅开着时画面不清屏，画进去的标记会留残影，也照旧画在滤镜之后。
/// </para>
/// 布局、避让、动画都是同一套（<see cref="DrawTileLabels"/>），只有画和量字宽分两套：摄像机渲染时走 <see cref="PicturePainter"/>。画进游戏画面时
/// 坐标按 camobj 自己的画面换算（TileProjector 的 inPicture），画到贴图、自定义帧率拷图、关卡编辑器试玩都在 camobj 的这次渲染里，自然和看到的画面一致。
/// 这一帧画过了就不再画（<see cref="_paintedFrame"/>）。
/// </summary>
internal sealed partial class ReplayHud
{
    private bool _inPicture;        // 正在画进游戏画面（坐标按 camobj 自己的画面换算）
    private bool _painting;         // 正在摄像机渲染时画（走 PicturePainter），否则是 OnGUI
    private int _paintedFrame = -1;
    private bool _pictureBroken;    // 读不到滤镜接口：只影响画进游戏画面
    private bool _paintBroken;      // GL 这条路用不了：改回 OnGUI
    private string _pictureState = string.Empty;

    private bool _watchingCamera;

    private void WatchReplayCamera(bool active)
    {
        if (active && !_paintBroken && !_labelsBroken) MarkCamera.Show(transform);
        else MarkCamera.Hide();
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
        if (_paintBroken || _labelsBroken || !ReplayPlayer.Active || ReplayPlayer.Recording == null || ReplayPlayer.Analysis is not { } analysis)
        {
            _pictureState = string.Empty; // 下一次回放开着滤镜时重新记一行画法
            return;
        }

        if (MarkCamera.Owns(camera))
        {
            Paint(camera, analysis, false);
        }
        else if (!_pictureBroken && InPicture(camera))
        {
            Paint(camera, analysis, true);
        }
    }

    /// <summary>这是拍游戏画面的摄像机，而且开着会挪动画面的滤镜：标记要画进它的画面。</summary>
    private bool InPicture(Camera camera)
    {
        string? filter;
        bool mirrors;
        try
        {
            filter = PictureFilters.Moving(camera, out mirrors);
        }
        catch (Exception ex) when (ex is TypeLoadException or MissingMemberException)
        {
            _pictureBroken = true;
            Main.Mod.Logger.Warning($"回放：读游戏摄像机上的滤镜的接口缺失（{ex.Message}），这次运行砖上标记都画在滤镜之后");
            return false;
        }

        if (filter == null)
        {
            return false; // 不是游戏画面的摄像机
        }

        NotePictureState(camera, filter, mirrors);
        return filter.Length > 0 && !mirrors;
    }

    private void Paint(Camera camera, ReplayAnalysis analysis, bool inPicture)
    {
        if (WindowSkin.FontOf(WindowSkin.Face.Body) == null)
        {
            return; // 字体还没准备好（OnGUI 里准备），这一帧由 OnGUI 画
        }

#if RHYTHMHINT_DEV
        using var timer = AutoShot.Measure(AutoShot.Section.Replay);
#endif
        if (!PicturePainter.Begin(camera))
        {
            _paintBroken = true;
            Main.Mod.Logger.Warning("回放：取不到 UI 默认材质，这次运行砖上标记改在 OnGUI 里画，会盖住歌名");
            return;
        }

        var savedAlpha = WindowSkin.Alpha;
        WindowSkin.Alpha = 1;
        _s = HudScale;
        _painting = true;
        _inPicture = inPicture;
        try
        {
            DrawTileLabels(analysis, ReplayPlayer.Now);
            _paintedFrame = Time.frameCount;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            // 出错时退回在 OnGUI 里画，不让回放的其他部分受影响
            _paintBroken = true;
            Main.Mod.Logger.Warning($"回放：在摄像机渲染时画砖上标记出错（{ex.Message}），这次运行改在 OnGUI 里画，会盖住歌名");
        }
        finally
        {
            _painting = false;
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
            ? "回放：没有会挪动画面的滤镜，砖上标记画在滤镜之后、游戏界面之前"
            : mirrors
                ? $"回放：开着会挪动画面的滤镜 {filter}，但镜厅也开着（画面不清屏，画进去会留残影），砖上标记照旧画在滤镜之后"
                : $"回放：开着会挪动画面的滤镜 {filter}，砖上标记改为画进游戏画面（滤镜之前；"
                    + (target != null ? $"贴图 {target.width}×{target.height}" : $"屏幕 {Screen.width}×{Screen.height}")
                    + $"，视口 {camera.pixelRect}，色彩空间 {QualitySettings.activeColorSpace}）");
    }

    // ---------- 砖上标记的画法：摄像机渲染时走 PicturePainter，否则同回放界面的其他部分（IMGUI） ----------

    private void MarkFill(Rect r, Color c, float radius)
    {
        if (_painting)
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
        if (_painting)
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
        if (_painting)
        {
            // 三层叠起来差不多就是一条软边，一层画完（失误多的谱一屏几十个标签，原来光暗影就占一小半时间）
            PicturePainter.Soft(new Rect(r.x, r.y + S(2), r.width, r.height), WindowSkin.Fade(new Color(0, 0, 0, 0.16f * strength)), S(7.5f), radius);
            return;
        }

        for (var i = 1; i <= 3; i++)
        {
            var grow = S(2.5f) * i;
            MarkFill(new Rect(r.x - grow, r.y - grow + S(2), r.width + (grow * 2), r.height + (grow * 2)), new Color(0, 0, 0, 0.09f * strength / i), radius + grow);
        }
    }

    private void MarkText(Rect r, string text, int size, Color color, WindowSkin.Face face = WindowSkin.Face.Body, bool bold = false, TextAnchor anchor = TextAnchor.MiddleLeft)
    {
        if (!_painting)
        {
            Text(r, text, size, color, face, bold, anchor);
        }
        else if (WindowSkin.FontOf(face) is { } font)
        {
            PicturePainter.Text(r, text, font, size, MarkStyle(face, bold), anchor, WindowSkin.Fade(color));
        }
    }

    /// <summary>一段字的宽度：走 PicturePainter 时按 TextGenerator 量（和画出来的一致），否则同 <see cref="MeasureText"/>。</summary>
    private float MarkWidth(string text, int size, WindowSkin.Face face = WindowSkin.Face.Body, bool bold = false) =>
        _painting && WindowSkin.FontOf(face) is { } font
            ? PicturePainter.Width(text, font, size, MarkStyle(face, bold))
            : MeasureText(text, size, face, bold).x;

    /// <summary>之后画的标记绕 pivot 缩放（弹入弹出、避不开时缩小），返回要还原的 GUI 矩阵；用 <see cref="MarkUnscale"/> 还原。</summary>
    private Matrix4x4 MarkScale(Vector2 pivot, float scale)
    {
        if (_painting)
        {
            PicturePainter.PushScale(pivot, scale);
            return Matrix4x4.identity;
        }

        var saved = GUI.matrix;
        GUIUtility.ScaleAroundPivot(new Vector2(scale, scale), pivot);
        return saved;
    }

    /// <summary>前面画的先落定，后面的盖在上面：摄像机渲染时形状和字是攒着一起画的（见 PicturePainter）。</summary>
    private void MarkLayer()
    {
        if (_painting)
        {
            PicturePainter.Flush();
        }
    }

    private void MarkUnscale(Matrix4x4 saved)
    {
        if (_painting)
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
