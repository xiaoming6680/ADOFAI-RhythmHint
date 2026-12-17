using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;

namespace RhythmHint;

/// <summary>
/// 只监听地砖原有的可见性回调。切换关卡、重建轨道或中途开启混合模式时补录一次已在镜头里的砖。
/// 游戏版本没有这些回调时，退回直接检查当前关卡的渲染器。
/// </summary>
internal sealed class LaneVisibility : IDisposable
{
    private const string PatchId = "RhythmHint.LaneVisibility";
    private static HashSet<scrFloor>? _listener;
    private readonly HashSet<scrFloor> _visible = new();
    private object? _harmony;
    private List<scrFloor>? _source;
    private scrFloor? _first;
    private int _count;

    public HashSet<scrFloor>? Visible => _source != null ? _visible : null;

    public void Install()
    {
        try
        {
            _harmony = Create();
            Subscribe(_harmony);
        }
        catch (Exception ex)
        {
            Dispose();
            Main.Mod.Logger.Warning($"下落渲染：改用逐砖检查可见性。{ex.Message}");
        }
    }

    public void Track(List<scrFloor>? floors)
    {
        if (_harmony == null) return;
        if (floors == null || floors.Count == 0)
        {
            if (_source == null) return;
            if (ReferenceEquals(_listener, _visible)) _listener = null;
            _source = null;
            _first = null;
            _visible.Clear();
            return;
        }

        if (_source == floors && _count == floors.Count && ReferenceEquals(_first, floors[0])) return;
        _source = floors;
        _count = floors.Count;
        _first = floors[0];
        _visible.Clear();
        _listener = _visible;
        foreach (var floor in floors)
        {
            if (floor is null) continue;
            var renderer = floor.floorRenderer?.renderer;
            if (renderer != null && renderer.isVisible) _visible.Add(floor);
        }
    }

    public void Dispose()
    {
        Track(null);
        var instance = _harmony;
        _harmony = null;
        if (instance == null) return;
        try { Unsubscribe(instance); }
        catch (Exception ex) { Main.Mod.Logger.Warning($"下落渲染：停止跟踪地砖后未能移除回调。{ex.Message}"); }
    }

    private static void Enter(scrFloor __instance) => _listener?.Add(__instance);
    private static void Leave(scrFloor __instance) => _listener?.Remove(__instance);

    // 与输入补丁一样，Harmony 组件缺失时只影响这项优化。
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object Create() => new Harmony(PatchId);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Subscribe(object instance)
    {
        Patch("OnBecameVisible", nameof(Enter));
        Patch("OnBecameInvisible", nameof(Leave));
        void Patch(string method, string hook)
        {
            var target = AccessTools.DeclaredMethod(typeof(scrFloor), method) ?? throw new MissingMethodException(method);
            ((Harmony)instance).Patch(target, postfix: new HarmonyMethod(typeof(LaneVisibility), hook));
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Unsubscribe(object instance) => ((Harmony)instance).UnpatchAll(PatchId);
}
