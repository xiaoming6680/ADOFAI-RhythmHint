using System;

namespace RhythmHint.Core;

/// <summary>
/// 窗口的开关只改变目标。位移或缩放、前景、背景遮罩各有自己的速度，反向时不归零。
/// 是否接受输入、是否可保存等由窗口的业务状态决定，动画只决定还要不要画。
/// </summary>
public sealed class WindowMotion
{
    private static readonly SpringSpec DimIn = new(0.26f, -0.08f);
    private static readonly SpringSpec DimOut = new(0.16f);
    private static readonly SpringSpec ReducedFade = new(0.12f);
    private readonly SpringSpec _enter;
    private readonly SpringSpec _exit;
    private readonly SpringSpec _show;
    private readonly SpringSpec _hide;
    private float _position;
    private float _speed;
    private float _alpha;
    private float _alphaSpeed;
    private float _dim;
    private float _dimSpeed;
    private int _lastFrame = -1;

    public WindowMotion(SpringSpec enter, SpringSpec exit, float fadeIn = 0.19f, float fadeOut = 0.16f)
    {
        _enter = enter;
        _exit = exit;
        _show = new SpringSpec(fadeIn);
        _hide = new SpringSpec(fadeOut);
    }

    /// <summary>可越过 0 或 1，给缩放、位移用。裁剪和颜色要另行限幅。</summary>
    public float Position => _position;
    public float Velocity => _speed;
    public float Opacity => Math.Min(1, Math.Max(0, _alpha));
    public float Dim => Math.Min(1, Math.Max(0, _dim));
    public bool Drawing => _alpha > 0 || _dim > 0;

    /// <summary>
    /// 以中心缩放时，将长边相对原尺寸的变化对齐到半个屏幕像素。每侧最多差 1/8 像素。
    /// 只处理绘制比例，保留原始弹簧位置和速度，反向开关时照常衔接。
    /// </summary>
    public static float AlignCenteredZoom(float zoom, float longSidePixels)
    {
        if (zoom == 1 || longSidePixels < 1) return zoom;
        var steps = 2 * longSidePixels;
        return 1 + ((float)Math.Round((zoom - 1) * steps) / steps);
    }

    /// <summary>只在切换场景且被完全盖住、出错或销毁时直接设值。</summary>
    public void Snap(bool open)
    {
        _position = _alpha = _dim = open ? 1 : 0;
        _speed = _alphaSpeed = _dimSpeed = 0;
    }

    /// <summary>同一帧多个 IMGUI 事件共用一个样本。精简动效只保留短淡变。</summary>
    public void Advance(int frame, float dt, bool open, bool reduced)
    {
        if (frame == _lastFrame)
        {
            return;
        }

        _lastFrame = frame;
        if (!open && !Drawing)
        {
            return;
        }

        var target = open ? 1f : 0f;
        if (reduced)
        {
            _position = target;
            _speed = 0;
        }
        else
        {
            (open ? _enter : _exit).Approach(ref _position, ref _speed, target, dt);
        }

        (reduced ? ReducedFade : open ? _show : _hide).Approach(ref _alpha, ref _alphaSpeed, target, dt);
        (reduced ? ReducedFade : open ? DimIn : DimOut).Approach(ref _dim, ref _dimSpeed, target, dt);
        if (!open && _alpha < 0.001f && _dim < 0.001f)
        {
            // 已经不足一个灰阶，不用等弹簧长尾完全静止才释放画面。
            Snap(false);
        }
    }
}

/// <summary>估算拖动末速度。连续采样的权重按真实时间算，停住再松手就不带惯性。</summary>
public struct DragVelocity
{
    private double _time;
    private float _value;
    private float _speed;
    private bool _sampled;

    public void Begin(float value, double time)
    {
        _value = value;
        _time = time;
        _speed = 0;
        _sampled = false;
    }

    public void Sample(float value, double time)
    {
        var dt = time - _time;
        if (dt < 0.001)
        {
            return; // 同一次屏幕刷新可能分发多个事件，保留起点一起算
        }

        var instant = (float)((value - _value) / dt);
        var weight = _sampled ? (float)(1 - Math.Exp(-dt / 0.026)) : 1;
        _speed = dt > 0.12 ? 0 : _speed + ((instant - _speed) * weight);
        _sampled = true;
        _time = time;
        _value = value;
    }

    public float Release(double time, float limit)
    {
        var hold = Math.Max(0, time - _time - 0.018);
        var remaining = (float)Math.Max(0, 1 - (hold / 0.065));
        return Math.Max(-limit, Math.Min(limit, _speed)) * remaining;
    }
}
