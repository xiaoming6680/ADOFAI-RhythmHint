using UnityEngine;

namespace RhythmHint;

/// <summary>三种音符外观共用一条时间轴。中途改选第三种时，当前两种的透明度和速度会延续。</summary>
internal readonly struct SkinMix
{
    private readonly Vector3 _weights;

    private SkinMix(Vector3 weights) => _weights = weights;

    public float Bars => _weights.x;
    public float Balls => _weights.y;
    public float Arrows => _weights.z;
    public bool Changing => Bars < 1 && Balls < 1 && Arrows < 1;

    public static SkinMix Fixed(bool round, bool arrow) =>
        new(arrow ? Vector3.forward : round ? Vector3.up : Vector3.right);

    private static int _frame = -1;
    private static SkinMix _current;

    public static SkinMix Sample(Settings settings)
    {
        if (!ReferenceEquals(settings, Main.Settings)) return Fixed(settings.BallNotes, settings.ArrowNotes);
        if (_frame != Time.frameCount)
        {
            _frame = Time.frameCount;
            _current = Advance(settings);
        }
        return _current;
    }

    private static SkinMix Advance(Settings settings)
    {
        var target = Fixed(settings.BallNotes, settings.ArrowNotes);
        var weights = target._weights;
        if (Motion.Reduced)
        {
            Motion.Set("skin:bar", weights.x);
            Motion.Set("skin:ball", weights.y);
            Motion.Set("skin:arrow", weights.z);
            return target;
        }
        var v = new Vector3(
            Mathf.Clamp01(Motion.Animate("skin:bar", weights.x, Motion.Page)),
            Mathf.Clamp01(Motion.Animate("skin:ball", weights.y, Motion.Page)),
            Mathf.Clamp01(Motion.Animate("skin:arrow", weights.z, Motion.Page)));
        var sum = v.x + v.y + v.z;
        return sum > 0 ? new SkinMix(v / sum) : target;
    }

    // 避免每帧分配数组和迭代器。切换完成后只有当前样式进入绘制。
    public Enumerator GetEnumerator() => new(_weights);

    public struct Enumerator
    {
        private readonly Vector3 _weights;
        private int _index;

        public Enumerator(Vector3 weights)
        {
            _weights = weights;
            _index = -1;
        }

        public SkinLayer Current => new(_index, _weights[_index]);

        public bool MoveNext()
        {
            while (++_index < 3)
                if (_weights[_index] > 0) return true;
            return false;
        }
    }
}

internal readonly struct SkinLayer
{
    private readonly int _shape;
    public float Weight { get; }
    public bool ArrowNotes => _shape == 2;
    public bool BallNotes => _shape == 1;

    public SkinLayer(int shape, float weight)
    {
        _shape = shape;
        Weight = weight;
    }
}
