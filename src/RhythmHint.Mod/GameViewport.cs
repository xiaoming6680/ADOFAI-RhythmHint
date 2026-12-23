using System.Collections.Generic;
using RhythmHint.Core;
using UnityEngine;

namespace RhythmHint;

/// <summary>
/// 自适应游戏画幅：提示面板出现时，把游戏画面（所有直接画到屏幕上的摄像机）缩到面板让出来的区域，面板收起时还原。
/// 具体规则（不越缩越小、游戏改了以游戏为准、改画到贴图的马上还原）见 Core 的 ViewportShrinker。
/// 「屏幕空间 - 覆盖」的界面文字交给 GameCanvases 一起缩。
/// </summary>
internal sealed class GameViewport
{
    private readonly ViewportShrinker<Camera> _shrinker = new(
        cam =>
        {
            var rect = cam.rect;
            return new ViewRect(rect.x, rect.y, rect.width, rect.height);
        },
        (cam, r) => cam.rect = ToRect(r),
        cam => cam.targetTexture != null,
        cam => cam); // Unity 里已销毁的对象转成 bool 是 false

    private readonly GameCanvases _canvases;
    private readonly List<Camera> _cameras = new();
    private Camera[] _all = new Camera[8];

    /// <param name="own">Mod 自己的对象：界面文字用的摄像机挂在它下面。</param>
    public GameViewport(Transform own) => _canvases = new GameCanvases(own);

    /// <summary>被让出来的四边（像素），用来在面板下面铺黑底。</summary>
    public ScreenMargins Freed { get; private set; }

    /// <summary>只要面板占用边缘，游戏相机和根画布都按同一块区域显示，包含关卡外的演示。</summary>
    public void Apply(OverlayFrame frame, Settings settings, bool demo, bool preparing = false)
    {
#if RHYTHMHINT_DEV
        using var timer = AutoShot.Measure(AutoShot.Section.Viewport);
#endif
        var presence = frame.Presence;
        if (!settings.ShrinkGameView || presence <= 0 || Screen.width <= 0 || Screen.height <= 0)
        {
            if (!preparing) Restore();
            return;
        }

        var layout = new OverlayLayout(settings, frame.Keys, PanelMotion.Pose);
        // 让出来的区域取整到整数像素，和面板边缘对齐（不留缝）。面板在中间时左右都不让（盖在画面上）；
        // 换位置、开关下落面板和太鼓条的途中按份量让（StripHeight 跟着太鼓条显示了多少变）
        var lanes = Mathf.Round(layout.PanelWidth * PanelMotion.LanesShown * presence);
        var (left, right) = layout.SideMargins(lanes);
        var caption = demo && frame.Caption.Source.Length > 0 ? layout.CaptionHeight : 0;
        var bar = Mathf.Round((layout.StripHeight + caption) * presence);
        var bottom = Mathf.Round(bar * layout.Pose.Bottom);
        var f = new ScreenMargins(left, right, bar - bottom, bottom);
        if (f == default || f.Left + f.Right >= Screen.width || f.Top + f.Bottom >= Screen.height)
        {
            if (!preparing) Restore();
            return;
        }

        var margins = new ScreenMargins(f.Left / Screen.width, f.Right / Screen.width, f.Top / Screen.height, f.Bottom / Screen.height);
        if (preparing)
        {
            Prepare(f, margins);
            return;
        }

        Freed = f;
        var cameras = GameCameras();
        _shrinker.Apply(cameras, margins);
        _canvases.Apply(f, cameras);
    }

    private void Prepare(ScreenMargins freed, ScreenMargins margins)
    {
        // 在离屏预画阶段把相机枚举、缩放和复原也走一遍，只操作 Mod 自己尚未启用的相机。
        var own = _canvases.Prepare();
        if (own.enabled) return;
        GameCameras();
        _cameras.Clear();
        _cameras.Add(own);
        try
        {
            _shrinker.Apply(_cameras, margins);
            _canvases.PrepareLayout(freed, _cameras);
        }
        finally
        {
            _shrinker.Restore();
            _cameras.Clear();
        }
    }

    public void Restore()
    {
        _shrinker.Restore();
        _canvases.Restore();
        Freed = default;
    }

    /// <summary>
    /// 正在用的摄像机（不含自己的：界面文字、回放的砖上标记各一台），每帧调用：Camera.allCameras 每次新建数组，
    /// 这里用 GetAllCameras 填进复用的数组和列表，不每帧分配。
    /// </summary>
    private List<Camera> GameCameras()
    {
        if (_all.Length < Camera.allCamerasCount)
        {
            _all = new Camera[Camera.allCamerasCount + 4];
        }

        var count = Camera.GetAllCameras(_all);
        _cameras.Clear();
        for (var i = 0; i < count; i++)
        {
            if (!_canvases.Owns(_all[i]) && !MarkCamera.Owns(_all[i]))
            {
                _cameras.Add(_all[i]);
            }
        }

        System.Array.Clear(_all, 0, count); // 不留着已经不用的摄像机的引用
        return _cameras;
    }

    private static Rect ToRect(ViewRect r) => new((float)r.X, (float)r.Y, (float)r.Width, (float)r.Height);
}
