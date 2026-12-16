using System;

namespace RhythmHint.Core;

/// <summary>仅在首次进入菜单时采样。用实际帧间隔评估流畅性，单次加载尖峰不能决定结果。</summary>
public sealed class MotionAssessment
{
    private double _settling = 0.6;
    private double _duration;
    private int _frames;
    private int _slow;
    private int _stalls;
    private int _smoothWindows;
    private int _roughWindows;

    /// <summary>未完成时返回 null，完成后 true 表示精简，false 表示完整。</summary>
    public bool? Sample(double seconds)
    {
        if (_roughWindows == 2 || _smoothWindows == 2) return _roughWindows == 2;
        if (!(seconds > 0) || double.IsInfinity(seconds)) return null;
        // 首帧可能跨越一次切场景、切回前台或窗口缩放，不能用它抵掉整段等待。
        var elapsed = Math.Min(seconds, 0.1);
        if (_settling > 0)
        {
            _settling -= elapsed;
            return null;
        }

        _duration += elapsed;
        _frames++;
        if (seconds > 0.020) _slow++;
        if (seconds > 0.033) _stalls++;
        if (_duration < 0.75) return null;

        // 多数帧能在 20 ms 内完成，并且没有反复超过约两帧（按 60 Hz 计算）的停顿。
        var rough = _slow * 4 >= _frames || (_stalls >= 3 && _stalls * 20 >= _frames);
        if (rough) _roughWindows++;
        else _smoothWindows++;
        _duration = 0;
        _frames = _slow = _stalls = 0;
        if (_roughWindows < 2 && _smoothWindows < 2) return null;
        return _roughWindows == 2;
    }
}
