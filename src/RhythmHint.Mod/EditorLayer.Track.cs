using System;
using System.Collections.Generic;
using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

/// <summary>
/// 轨道预览（示意页 v2 右栏）。2026-12-14 用户：「轨道预览做的也太垃圾了……自己写一套，不要用游戏原生的，因为游戏原生的没法倒退……
/// 做的跟游戏越像越好……利用上所有能用的资源」。
/// 画法见 <see cref="TrackRenderer"/>：游戏的砖块网格、材质（轨道样式、图标）和星球贴图，位置、颜色、出现消失全按时间算，往前往后拖、播放、跳转都对得上；
/// 镜头只跟着星球（2026-11-18 用户定，谱面自带的镜头不用），选中音符时停在那块砖，播放时跟着走；滚轮缩放。
/// 读不到游戏的砖块样子（游戏接口变了、换了关卡）时退回自己画的方块和圆形星球，照样按时间动。
/// 渲染在 Update 里做（<see cref="TickTrack"/>，用上一次重画时记下的镜头、大小、时刻），界面上只贴图。
/// </summary>
internal sealed partial class EditorLayer
{
    private const float TrackTilesTall = 7;     // 默认缩放下预览高几个砖距

    private TrackRenderer? _track;
    private Vector2 _trackCamera = new(float.NaN, float.NaN);
    private float _trackZoom = 1;
    private EditSession? _trackFor;
    private double _trackOffset;          // 音符时间减砖块进入时间（同一个时钟时为 0）

    // 上一次重画时记下的：下一帧在 Update 里照它渲染
    private TrackScene? _trackScene;
    private double _trackT;
    private Vector2Int _trackSize;
    private float _trackView;
    private int _trackAsked = -10;        // 记下时的帧号：界面不画预览时不渲染
    private double _trackDoneT = double.NaN;
    private Vector2 _trackDoneAt;
    private Vector2Int _trackDoneSize;
    private float _trackDoneView;

    private void TrackPreview(EditSession s, Rect r)
    {
        Card(r);
        Label(new Rect(r.x + 22, r.y + 14, r.width - 44, 20), Lang.T("轨道预览"), 13, Text3);
        var inner = new Rect(r.x + 10, r.y + 40, r.width - 20, r.height - 50);
        var scene = s.Track;
        if (scene == null || s.Snapshot.Hits.Count == 0)
        {
            Label(inner, Lang.T("未读取到砖块位置。"), 13, Text3, anchor: TextAnchor.MiddleCenter);
            return;
        }

        if (_trackFor != s)
        {
            _trackFor = s;
            _trackOffset = Offset(s, scene);
            _trackDoneT = double.NaN;
            _trackCamera = new Vector2(float.NaN, float.NaN);
        }

        // 选中音符后滚动或播放到别处，暂停不应把预览带回已经离开视野的旧选择。
        // 键盘跳转时用即将到达的视野，镜头可以和编辑区同时启动。
        var viewTime = double.IsNaN(_viewTarget) ? s.ViewTime : _viewTarget;
        var selected = s.Tab.Single;
        var followSelection = !_player.Playing && selected != null
            && selected.HintTime >= viewTime - _fieldSpan.Below && selected.HintTime <= viewTime + _fieldSpan.Above;
        var t = (followSelection ? selected!.HintTime : s.ViewTime) - _trackOffset;
        TrackRenderer.Planets(scene, t, out var red, out var blue);
        var pivot = TrackRenderer.Locate(scene.Time, t) % 2 == 0 ? red : blue;
        if (Motion.Reduced || float.IsNaN(_trackCamera.x) || (_trackCamera - pivot).sqrMagnitude > scene.Step * scene.Step * 400)
        {
            // 第一次、精简动效、跳得很远：直接到位
            _trackCamera = pivot;
            Motion.Set("ed:trackcamx", pivot.x);
            Motion.Set("ed:trackcamy", pivot.y);
        }
        else
        {
            // 镜头跟星球：全 Mod 统一的弹簧（换目标时保留速度，播放时跟得顺）
            _trackCamera = new Vector2(Motion.Animate("ed:trackcamx", pivot.x, Motion.Page), Motion.Animate("ed:trackcamy", pivot.y, Motion.Page));
        }

        // 滚轮缩放（0.4–3 倍）
        var e = Event.current;
        if (e.type == EventType.ScrollWheel && _ui.Interactive && inner.Contains(e.mousePosition))
        {
            _trackZoom = Mathf.Clamp(_trackZoom * Mathf.Exp(e.delta.y * 0.06f), 0.4f, 3f);
            e.Use();
        }

        var zoom = Motion.Reduced ? _trackZoom : Motion.Animate("ed:trackzoom", _trackZoom, Motion.Feedback);
        var view = scene.Step * TrackTilesTall * zoom;
        if (e.type == EventType.Repaint)
        {
            var screen = GUIUtility.GUIToScreenRect(inner);
            _trackScene = scene;
            _trackT = t;
            _trackSize = new Vector2Int(Mathf.RoundToInt(screen.width), Mathf.RoundToInt(screen.height));
            _trackView = view;
            _trackAsked = Time.frameCount;
        }

        var k = inner.height / view; // 每世界单位多少界面像素
        var c = inner.center;
        Vector2 P(Vector2 w) => new(c.x + ((w.x - _trackCamera.x) * k), c.y - ((w.y - _trackCamera.y) * k));
        if (_track is { Broken: false, Texture: { } tex } && scene.Alive && !double.IsNaN(_trackDoneT))
        {
            // 贴图按上一帧的视点和倍率绘制，补上这一帧的平移和缩放，选中圈始终贴合砖块。
            var shift = (_trackDoneAt - _trackCamera) * k;
            var size = inner.size * (_trackDoneView / view);
            var pos = ((inner.size - size) * 0.5f) + new Vector2(shift.x, -shift.y);
            GUI.BeginGroup(inner);
            GUI.DrawTexture(new Rect(pos, size), tex, ScaleMode.StretchToFill, false, 0, Fade(Color.white), 0, 0);
            GUI.EndGroup();
        }
        else
        {
            Fallback(scene, inner, t, P, red, blue, k);
        }

        // 选中的音符所在的砖：一圈白边
        if (followSelection && selected is { } note && note.Tile >= 0 && note.Tile < scene.Count)
        {
            var (x, y) = scene.Motion.TileAt(note.Tile, t);
            var at = P(new Vector2((float)x, (float)y));
            var size = scene.Step * k * 0.9f;
            if (inner.Contains(at))
            {
                Stroke(new Rect(at.x - (size / 2), at.y - (size / 2), size, size), With(Color.white, 0.85f), 2, size / 2);
            }
        }

        Stroke(inner, With(Color.white, 0.06f), 1, 12);
    }

    /// <summary>自己画的样子（读不到游戏的砖块样子时）：砖是圆角方块，颜色、移动、出现消失照样按时间算；星球是两个圆。</summary>
    private void Fallback(TrackScene scene, Rect inner, double t, Func<Vector2, Vector2> place, Vector2 red, Vector2 blue, float k)
    {
        Fill(inner, new Color(scene.Background.r, scene.Background.g, scene.Background.b, 1), 12);
        GUI.BeginGroup(inner);
        try
        {
            var size = scene.Step * k * 0.62f;
            var origin = inner.position;
            var from = Math.Max(0, TrackRenderer.Locate(scene.Time, t) - 80);
            var to = Math.Min(scene.Count - 1, from + 200);
            for (var i = to; i >= from; i--)
            {
                var st = scene.Motion.State(i, t);
                var rv = scene.Motion.Reveal(i, t);
                var tile = scene.Appearance(i, t, st, rv);
                var a = tile.Alpha * (scene.Time[i] <= t ? TrackRenderer.Played : 1);
                if (a <= 0.01f)
                {
                    continue;
                }

                var b = scene.Base[i];
                var p = place(new Vector2(b.x + (float)(st.Dx + rv.Dx), b.y + (float)(st.Dy + rv.Dy))) - origin;
                if (p.x < -size || p.y < -size || p.x > inner.width + size || p.y > inner.height + size)
                {
                    continue;
                }

                var col = tile.Color;
                var side = size * Math.Abs(tile.Sx);
                Fill(new Rect(p.x - (side / 2), p.y - (side / 2), side, side), new Color(col.R, col.G, col.B, a * col.A), side * 0.2f);
            }

            var pr = place(red) - origin;
            var pb = place(blue) - origin;
            Glow(new Rect(pr.x - 26, pr.y - 26, 52, 52), With(scene.Red.Color, 0.45f));
            Circle(pr, Mathf.Max(5, scene.Red.Size * k / 2), scene.Red.Color);
            Glow(new Rect(pb.x - 26, pb.y - 26, 52, 52), With(scene.Blue.Color, 0.45f));
            Circle(pb, Mathf.Max(5, scene.Blue.Size * k / 2), scene.Blue.Color);
        }
        finally
        {
            GUI.EndGroup();
        }
    }

    /// <summary>
    /// 渲染轨道预览（Update 里调）：界面上一帧画了预览才画；镜头、大小、缩放、时刻都没变且没在播放时不重画（颜色在循环变的砖播放时才动）。
    /// 不在编辑页、加载界面盖着时放掉贴图。
    /// </summary>
    private void TickTrack()
    {
        // 关闭时仍有几帧能看到轨道。保留最后一张图到幕布收完，避免突然切换成备用砖块。
        if (!_visible && _editorMotion.Drawing && _page == Page.Edit && !LoadingScreen.Active)
        {
            return;
        }

        var showing = _visible && _page == Page.Edit && (!LoadingScreen.Active || !LoadingScreen.Covered) && Time.frameCount - _trackAsked <= 2;
        if (!showing || _trackScene == null || !_trackScene.Alive)
        {
            if (!showing && _track != null)
            {
                _track.Dispose();
                _track = null;
                _trackDoneT = double.NaN;
            }

            return;
        }

        _track ??= new TrackRenderer();
        if (_track.Broken)
        {
            return;
        }

        var same = _trackT == _trackDoneT && _trackCamera == _trackDoneAt && _trackSize == _trackDoneSize && Mathf.Approximately(_trackView, _trackDoneView);
        if (same && !_player.Playing)
        {
            return;
        }

        _track.Render(_trackScene, _trackT, _trackCamera, _trackView, _trackSize.x, _trackSize.y, out _, out _);
        _trackDoneT = _trackT;
        _trackDoneAt = _trackCamera;
        _trackDoneSize = _trackSize;
        _trackDoneView = _trackView;
    }

    /// <summary>音符时间和砖块进入时间差多少（取所有要按的砖的中位数；两边是同一个时钟时为 0）。</summary>
    private static double Offset(EditSession s, TrackScene scene)
    {
        var d = new List<double>();
        foreach (var h in s.Snapshot.Hits)
        {
            if (h.TileIndex >= 0 && h.TileIndex < scene.Count)
            {
                d.Add(h.Time - scene.Time[h.TileIndex]);
            }
        }

        if (d.Count == 0)
        {
            return 0;
        }

        d.Sort();
        return d[d.Count / 2];
    }

    /// <summary>右栏各块的高度：选中的音符固定，轨道预览占剩下的大部分，对照按行数。</summary>
    private static (float Track, float Refs) InspectorHeights(float room, int refRows)
    {
        var refs = Mathf.Min(58 + (Mathf.Max(1, refRows) * 48), 250);
        var track = Mathf.Clamp(room - refs - 16, 0, 420);
        return (track >= 160 ? track : 0, refs);
    }
}
