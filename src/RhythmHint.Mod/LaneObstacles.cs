using System;
using System.Collections.Generic;
using RhythmHint.Core;
using UnityEngine;

namespace RhythmHint;

/// <summary>
/// 把这一帧实际可见的轨道和行星投影到下落面板。和 LaneMesh 共用最终画幅，包含相机缩放、旋转和面板滑入。
/// 只读游戏的轮廓缓存，不生成碰撞体，不读回屏幕，也不改变游戏物体的透明度或层级。
/// </summary>
internal sealed class LaneObstacles
{
    private static readonly Vector2[] Circle = UnitCircle();
    private (float X, float Y)[] _points = new (float, float)[64];
    private Matrix4x4 _projection;
    private Vector2 _origin, _scale;
    private int _layers;

    public LaneOcclusion Mask { get; } = new();

    public void Begin(Camera camera, Rect view, Rect panel, Rect covered)
    {
        Mask.Begin(covered.xMin, covered.yMin, covered.xMax, covered.yMax);
        _layers = camera.cullingMask;
        _projection = camera.projectionMatrix * camera.worldToCameraMatrix;
        _origin = view.center - panel.position;
        _scale = new Vector2(view.width * .5f, view.height * -.5f);
    }

    public void Capture(List<scrFloor>? floors, HashSet<scrFloor>? visible)
    {
        if (visible != null)
        {
            foreach (var floor in visible) Floor(floor);
        }
        else if (floors != null)
        {
            foreach (var floor in floors) Floor(floor);
        }

        var manager = ADOBase.playerManager;
        if (manager == null || manager.players == null) return;
        foreach (var player in manager.players)
        {
            if (player == null || player.planetarySystem == null) continue;
            var system = player.planetarySystem;
            if (system.planetList == null) continue;
            foreach (var planet in system.planetList)
                if (planet != null) Planet(planet.planetRenderer);
        }
    }

    private void Floor(scrFloor floor)
    {
        if (floor is null || floor.opacity <= 0 || floor.floorRenderer is not { } body) return;
        var renderer = body.renderer;
        if (!Visible(renderer)) return;
        // 关卡会用 scrFloor 做装饰。排在面板后面的背景砖无法遮住音符。
        if (floor.isFake && renderer.sortingLayerID == SortingLayer.NameToID("Bg")) return;
        var alpha = floor.opacity * body.color.a;
        if (alpha <= 0) return;
        if (body is FloorMeshRenderer mesh && mesh.floorMesh != null &&
            mesh.floorMesh.cacheKey is { } key && FloorMesh.cache.TryGetValue(key, out var entry) &&
            entry.polygon is { Length: >= 3 } polygon)
        {
            // 同一形状的砖共用局部顶点，移动砖和变轨只需套用本帧变换。
            Polygon(renderer.localToWorldMatrix, polygon, alpha);
        }
        else
        {
            // 老式精灵砖没有 FloorMesh，按随砖一起旋转的局部外框估计。
            Box(renderer, alpha);
        }

        if (floor.dummyPlanets is { Count: > 0 } extra)
            foreach (var planet in extra) Planet(planet);
    }

    private bool Visible(Renderer renderer) =>
        renderer != null && renderer.isVisible && renderer.enabled && !renderer.forceRenderingOff && renderer.gameObject.activeInHierarchy &&
        (_layers & (1 << renderer.gameObject.layer)) != 0;

    private void Planet(PlanetRenderer planet)
    {
        if (planet == null || planet.onlyRing || planet.sprite == null) return;
        var renderer = planet.sprite.meshRenderer;
        if (!Visible(renderer) || renderer.color.a <= 0) return;
        var bounds = renderer.localBounds;
        var local = Matrix4x4.TRS(bounds.center, Quaternion.identity, bounds.extents);
        Polygon(renderer.localToWorldMatrix * local, Circle, renderer.color.a);
    }

    private void Box(Renderer renderer, float alpha)
    {
        var m = _projection * renderer.localToWorldMatrix;
        var b = renderer.localBounds;
        var a = b.min;
        var z = b.max;
        if (Project(ref m, a.x, a.y, 0) && Project(ref m, z.x, a.y, 1) &&
            Project(ref m, z.x, z.y, 2) && Project(ref m, a.x, z.y, 3))
            Mask.Add(_points, 4, alpha);
    }

    private void Polygon(Matrix4x4 matrix, Vector2[] polygon, float alpha)
    {
        var m = _projection * matrix;
        if (polygon.Length > _points.Length) Array.Resize(ref _points, polygon.Length * 2);
        for (var i = 0; i < polygon.Length; i++)
            if (!Project(ref m, polygon[i].x, polygon[i].y, i)) return;
        Mask.Add(_points, polygon.Length, alpha);
    }

    private bool Project(ref Matrix4x4 m, float x, float y, int index)
    {
        var w = m.m30 * x + m.m31 * y + m.m33;
        if (!(w > 0)) return false;
        var nx = (m.m00 * x + m.m01 * y + m.m03) / w;
        var ny = (m.m10 * x + m.m11 * y + m.m13) / w;
        _points[index] = (_origin.x + nx * _scale.x, _origin.y + ny * _scale.y);
        return true;
    }

    private static Vector2[] UnitCircle()
    {
        var result = new Vector2[32];
        for (var i = 0; i < result.Length; i++)
        {
            var angle = i * Mathf.PI * 2 / result.Length;
            result[i] = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
        }
        return result;
    }
}
