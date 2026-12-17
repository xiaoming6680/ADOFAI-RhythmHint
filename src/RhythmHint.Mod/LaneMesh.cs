using System;
using System.Collections.Generic;
using RhythmHint.Core;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace RhythmHint;

/// <summary>
/// 屏幕上的下落面板投到主相机前方，跟游戏的透明物件一起排序。同一张纹理相邻的四边形只提交一次。
/// 不拷贝游戏画面，也不用等到 OnGUI 画好下一帧再贴回场景。
/// </summary>
internal sealed class LaneMesh : IDisposable
{
    private static readonly int MainTex = Shader.PropertyToID("_MainTex");
    private readonly List<Vector3> _positions = new();
    private readonly List<Vector2> _uv = new();
    private readonly List<Color32> _colors = new();
    private readonly List<int> _indices = new();
    private readonly List<(Texture Texture, int Start)> _runs = new();
    private readonly List<Material> _materials = new();
    private readonly MaterialPropertyBlock _props = new();
    private readonly Mesh _mesh;
    private readonly MeshRenderer _renderer;
    private readonly Material _material;
    private readonly GameObject _object;
    private Vector3 _right;
    private Vector3 _down;
    private float _width;
    private float _height;
    private readonly bool _linear;

    public LaneMesh(int layer)
    {
        var shader = Shader.Find("Sprites/Default");
        if (shader == null || !shader.isSupported || SortingLayer.NameToID("Bg") == 0)
        {
            throw new InvalidOperationException("Sprites/Default or the Bg sorting layer is unavailable.");
        }

        _linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
        _material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
        _mesh = new Mesh { name = "RhythmHint lanes", hideFlags = HideFlags.HideAndDontSave, indexFormat = IndexFormat.UInt32 };
        _mesh.MarkDynamic();
        _object = new GameObject("RhythmHint lanes") { hideFlags = HideFlags.HideAndDontSave, layer = layer };
        Object.DontDestroyOnLoad(_object);
        _object.AddComponent<MeshFilter>().sharedMesh = _mesh;
        _renderer = _object.AddComponent<MeshRenderer>();
        _renderer.enabled = false;
        _renderer.shadowCastingMode = ShadowCastingMode.Off;
        _renderer.receiveShadows = false;
        _renderer.lightProbeUsage = LightProbeUsage.Off;
        _renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
        _renderer.allowOcclusionWhenDynamic = false;
        // 主相机也画后景装饰（Bg，顺序为 -depth）。排在这些装饰前面、Floor 和 Planet 后面。
        _renderer.sortingLayerName = "Bg";
        _renderer.sortingOrder = short.MaxValue;
    }

    /// <param name="view">这台相机的画面最终在屏幕上占的区域，左上角为原点。</param>
    public void Begin(Camera camera, Rect view, Rect panel)
    {
        Hide();
        _positions.Clear();
        _uv.Clear();
        _colors.Clear();
        _indices.Clear();
        _runs.Clear();
        _width = panel.width;
        _height = panel.height;
        // 在剔除之前取这一帧最终的投影。用画幅两端相减，避免大坐标下相邻像素相减损失精度。
        var z = camera.nearClipPlane + Mathf.Min(1f, (camera.farClipPlane - camera.nearClipPlane) * .5f);
        var corner = camera.ViewportToWorldPoint(new Vector3(0, 1, z));
        _right = (camera.ViewportToWorldPoint(new Vector3(1, 1, z)) - corner) / view.width;
        _down = (camera.ViewportToWorldPoint(new Vector3(0, 0, z)) - corner) / view.height;
        _object.transform.position = corner + _right * (panel.x - view.x) + _down * (panel.y - view.y);
    }

    public void Box(Rect r, Color color, float radius, float border)
    {
        if (r.width <= 0 || r.height <= 0 || color.a <= 0) return;
        var edge = Mathf.Min(radius, Mathf.Min(r.width, r.height) / 2);
        if (edge < .5f)
        {
            Image(r, Texture2D.whiteTexture, color);
            return;
        }

        var mask = NoteSprites.RoundedMask(border / edge);
        const float cut = 16f / 34f;
        for (var row = 0; row < 3; row++)
        {
            var y = Slice(r.height, edge, row);
            var nextY = Slice(r.height, edge, row + 1);
            if (nextY <= y) continue;
            for (var col = 0; col < 3; col++)
            {
                var x = Slice(r.width, edge, col);
                var nextX = Slice(r.width, edge, col + 1);
                if (nextX <= x) continue;
                Image(new Rect(r.x + x, r.y + y, nextX - x, nextY - y), mask, color,
                    Slice(1, cut, col), Slice(1, cut, row), Slice(1, cut, col + 1), Slice(1, cut, row + 1));
            }
        }
    }

    private static float Slice(float length, float edge, int i) =>
        i switch { 0 => 0, 1 => edge, 2 => length - edge, _ => length };

    public void Image(Rect r, Texture texture, Color tint, float left = 0, float top = 0, float right = 1, float bottom = 1)
    {
        if (tint.a <= 0 ||
            !LaneLayers.Clip(r.x, r.width, _width, out var x0, out var x1, out var a, out var b) ||
            !LaneLayers.Clip(r.y, r.height, _height, out var y0, out var y1, out var c, out var d)) return;

        if (_runs.Count == 0 || _runs[_runs.Count - 1].Texture != texture)
        {
            _runs.Add((texture, _indices.Count));
        }

        var i = _positions.Count;
        var u0 = Mathf.Lerp(left, right, a);
        var u1 = Mathf.Lerp(left, right, b);
        var v0 = 1 - Mathf.Lerp(top, bottom, c);
        var v1 = 1 - Mathf.Lerp(top, bottom, d);
        Color32 color = _linear ? tint.linear : tint;
        Vertex(x0, y0, u0, v0, color);
        Vertex(x1, y0, u1, v0, color);
        Vertex(x1, y1, u1, v1, color);
        Vertex(x0, y1, u0, v1, color);
        _indices.Add(i);
        _indices.Add(i + 1);
        _indices.Add(i + 2);
        _indices.Add(i);
        _indices.Add(i + 2);
        _indices.Add(i + 3);
    }

    private void Vertex(float x, float y, float u, float v, Color32 color)
    {
        _positions.Add(_right * x + _down * y);
        _colors.Add(color);
        _uv.Add(new Vector2(u, v));
    }

    public bool Show()
    {
        if (_runs.Count == 0) return false;
        _mesh.Clear();
        _mesh.SetVertices(_positions);
        _mesh.SetColors(_colors);
        _mesh.SetUVs(0, _uv);
        _mesh.subMeshCount = _runs.Count;
        if (_materials.Count != _runs.Count)
        {
            _materials.Clear();
            for (var i = 0; i < _runs.Count; i++) _materials.Add(_material);
            _renderer.SetSharedMaterials(_materials);
        }

        for (var i = 0; i < _runs.Count; i++)
        {
            var (texture, start) = _runs[i];
            var end = i + 1 == _runs.Count ? _indices.Count : _runs[i + 1].Start;
            _mesh.SetTriangles(_indices, start, end - start, i, false);
            _props.SetTexture(MainTex, texture);
            _renderer.SetPropertyBlock(_props, i);
        }

        _mesh.RecalculateBounds();
        _renderer.enabled = true;
        return true;
    }

    public void Hide()
    {
        if (_renderer != null) _renderer.enabled = false;
    }

    public void Dispose()
    {
        Hide();
        Object.Destroy(_object);
        Object.Destroy(_mesh);
        Object.Destroy(_material);
    }
}
