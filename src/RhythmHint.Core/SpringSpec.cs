using System;

namespace RhythmHint.Core;

/// <summary>界面弹簧。时长是感知时长，弹性 0 表示临界阻尼。位置和速度共用一个解析解，与帧率无关。</summary>
public readonly struct SpringSpec
{
    private readonly double _omega;
    private readonly double _decay;
    private readonly double _frequency;

    public SpringSpec(float duration, float bounce = 0)
    {
        Duration = Math.Max(0.01f, duration);
        // 留出安全余量，界面动画必须能停下来。负值用于比临界阻尼更缓的遮罩。
        Bounce = Math.Max(-0.9f, Math.Min(0.9f, bounce));
        _omega = 2 * Math.PI / Duration;
        var ratio = DampingRatio(Bounce);
        _decay = _omega * ratio;
        _frequency = _omega * Math.Sqrt(Math.Abs(1 - (ratio * ratio)));
    }

    public float Duration { get; }
    public float Bounce { get; }

    private static double DampingRatio(double bounce) => bounce < 0 ? 1 / (1 + bounce) : 1 - bounce;

    /// <summary>持续跟踪的属性。误差和速度都足够小时才吸附，避免把路过目标当成停止。</summary>
    public void Approach(ref float value, ref float velocity, float target, float dt)
    {
        if (value == target && velocity == 0)
        {
            return;
        }

        Step(ref value, ref velocity, target, dt);
        if (Math.Abs(target - value) < 0.0001f && Math.Abs(velocity) < 0.001f)
        {
            value = target;
            velocity = 0;
        }
    }

    /// <summary>从当前值和速度推进一帧。换目标时保留速度，不截断回弹。</summary>
    public void Step(ref float value, ref float velocity, float target, float dt)
    {
        if (dt <= 0)
        {
            return;
        }

        var x = (double)value - target;
        Basis(_decay, _frequency, dt, Bounce < 0, out var c, out var s);
        value = (float)(target + (x * c) + ((velocity + (_decay * x)) * s));
        velocity = (float)((velocity * c) - (((_decay * velocity) + (_omega * _omega * x)) * s));
    }

    private static void Basis(double decay, double frequency, double t, bool overdamped, out double c, out double s)
    {
        if (overdamped)
        {
            // 两个指数的指数项都小于等于零，长帧也不会像 exp × cosh 那样溢出。
            var slow = Math.Exp((-decay + frequency) * t);
            var fast = Math.Exp((-decay - frequency) * t);
            c = (slow + fast) / 2;
            s = (slow - fast) / (2 * frequency);
            return;
        }

        var e = Math.Exp(-decay * t);
        c = frequency == 0 ? e : e * Math.Cos(frequency * t);
        s = frequency == 0 ? t * e : e * Math.Sin(frequency * t) / frequency;
    }

    /// <summary>有固定起止时间的动作。把同一个弹簧从静止出发的位移归一化，保证到点恰好结束。</summary>
    public static double Ease(double progress, double bounce = 0)
    {
        if (progress <= 0 || progress >= 1)
        {
            return progress <= 0 ? 0 : 1;
        }

        // 有硬切点的时间轴在最后 1/4 段把残余速度收至零，首尾都能接静止帧。
        if (progress > 0.75)
        {
            var u = (progress - 0.75) * 4;
            progress += (1 - progress) * u * u;
        }

        const double period = 2 * Math.PI;
        if (Math.Abs(bounce) < 0.000001)
        {
            var t = period * progress;
            return (1 - ((1 + t) * Math.Exp(-t))) / (1 - ((1 + period) * Math.Exp(-period)));
        }

        var damping = DampingRatio(Math.Max(-0.9, Math.Min(0.9, bounce)));
        var frequency = Math.Sqrt(Math.Abs(1 - (damping * damping)));
        double Response(double t)
        {
            Basis(damping, frequency, t, bounce < 0, out var c, out var s);
            return 1 - c - (damping * s);
        }

        return Response(period * progress) / Response(period);
    }
}
