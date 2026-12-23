using System;
using System.Collections.Generic;

namespace RhythmHint.Core;

/// <summary>
/// 把直接画到屏幕上的摄像机缩到面板让出来的区域，面板收起时还原（游戏画面自适应缩放）。
/// 不依赖 Unity：摄像机怎么读写显示区域、是不是画到贴图上，由调用方用委托告诉它，方便单测。
/// <list type="bullet">
/// <item>每次都从「原始区域」算，不会越缩越小；游戏自己改了显示区域（例如加上下黑边）时以游戏的新值为原始值</item>
/// <item>画到贴图上的摄像机不缩；缩过之后游戏让它改画到贴图（关卡里的「先画到贴图再整体显示」）就马上还原，
/// 否则贴图里只有缩小的那块有画面，其余是没清过的显存，显示出来是彩色花屏</item>
/// </list>
/// </summary>
/// <typeparam name="TCamera">摄像机类型（游戏里是 UnityEngine.Camera）。</typeparam>
public sealed class ViewportShrinker<TCamera>
    where TCamera : class
{
    private readonly Func<TCamera, ViewRect> _getRect;
    private readonly Action<TCamera, ViewRect> _setRect;
    private readonly Func<TCamera, bool> _rendersToTexture;
    private readonly Func<TCamera, bool> _isAlive;
    private readonly Dictionary<TCamera, (ViewRect Original, ViewRect Applied, ScreenMargins Margins)> _cameras = new();
    private readonly List<TCamera> _removed = new();

    /// <param name="isAlive">摄像机还在（Unity 里已销毁的对象要跳过）。</param>
    public ViewportShrinker(Func<TCamera, ViewRect> getRect, Action<TCamera, ViewRect> setRect, Func<TCamera, bool> rendersToTexture, Func<TCamera, bool> isAlive)
    {
        _getRect = getRect;
        _setRect = setRect;
        _rendersToTexture = rendersToTexture;
        _isAlive = isAlive;
    }

    /// <param name="cameras">当前在用的摄像机（可以含画到贴图上的，会被跳过）。</param>
    /// <param name="left">左侧让出来的宽度占屏幕的比例。</param>
    /// <param name="top">顶部让出来的高度占屏幕的比例。</param>
    public void Apply(IEnumerable<TCamera> cameras, double left, double top) => Apply(cameras, new ScreenMargins(left, 0, top, 0));

    /// <param name="cameras">当前在用的摄像机（可以含画到贴图上的，会被跳过）。</param>
    /// <param name="margins">四边让出来的比例。</param>
    public void Apply(IEnumerable<TCamera> cameras, ScreenMargins margins)
    {
        Forget(all: false);
        // 游戏传入复用的 List，接口枚举会把枚举器装箱。
        if (cameras is List<TCamera> list)
        {
            for (var i = 0; i < list.Count; i++) ApplyOne(list[i], margins);
        }
        else
        {
            foreach (var camera in cameras) ApplyOne(camera, margins);
        }
    }

    private void ApplyOne(TCamera cam, ScreenMargins margins)
    {
        if (!_isAlive(cam) || _rendersToTexture(cam)) return;
        var current = _getRect(cam);
        var original = current;
        if (_cameras.TryGetValue(cam, out var known) && known.Applied == current)
        {
            // 比较引擎读回的实际值，避免 float 舍入导致每帧都重写。游戏自行改过时以新区域为准。
            if (known.Margins == margins) return;
            original = known.Original;
        }

        _setRect(cam, ViewportMath.Shrink(original, margins));
        _cameras[cam] = (original, _getRect(cam), margins);
    }

    /// <summary>全部还原（面板收起、Mod 关掉时）。游戏在这期间改过的摄像机保持游戏的值。</summary>
    public void Restore() => Forget(all: true);

    private void Forget(bool all)
    {
        foreach (var kv in _cameras)
        {
            var alive = _isAlive(kv.Key);
            if (alive && !all && !_rendersToTexture(kv.Key)) continue;
            if (alive && _getRect(kv.Key) == kv.Value.Applied)
                _setRect(kv.Key, kv.Value.Original);
            _removed.Add(kv.Key);
        }

        foreach (var cam in _removed) _cameras.Remove(cam);
        _removed.Clear();
    }
}
