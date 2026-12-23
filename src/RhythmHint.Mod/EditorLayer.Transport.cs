using System;
using System.Collections.Generic;
using RhythmHint.Core;
using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

/// <summary>
/// 编辑页底部（示意页 v2）：一条全曲进度条（轨道、已播放的部分、可拖动的把手，上方是音符疏密和待检查、改过的标记），
/// 下面居中一条浮动的播放胶囊：回到起点、播放、时间、速度、循环、打拍声、音量、缩放。
/// </summary>
internal sealed partial class EditorLayer
{
    private const int DensityBuckets = 360;
    private Texture2D? _densityTexture;
    private float[]? _drawnDensity;
    private readonly MarkerRow _selectedMarks = new();
    private readonly MarkerRow _changedMarks = new();

    // 大选区会在同一像素列上叠好几道半透明白线。按屏幕像素统计覆盖次数，
    // 保留原来每次叠加的亮度，只在标记变化时生成一行贴图。少量标记仍直接绘制。
    private sealed class MarkerRow
    {
        private Texture2D? _texture;
        private int[] _counts = Array.Empty<int>();
        private Color32[] _pixels = Array.Empty<Color32>();
        private (object? Items, double Start, double Length, float X, float Width, float Scale, float Offset) _key;
        private float _alpha;

        public void Invalidate() => _key = default;

        public void Dispose()
        {
            if (_texture != null) Destroy(_texture);
            Invalidate();
        }

        public void Draw<T>(IReadOnlyList<T> items, Func<T, double> time, double start, double length,
            Rect area, float lineWidth, Color color)
        {
            if (items.Count == 0 || area.height <= 0) { Invalidate(); return; }
            float X(int i) => area.x + (float)((time(items[i]) - start) / length * area.width) - lineWidth / 2;
            var scale = ScreenScale;
            var w = Mathf.CeilToInt((area.width + 2 * lineWidth) * scale) + 2;
            if (items.Count < 128 || w > SystemInfo.maxTextureSize)
            {
                Invalidate();
                for (var i = 0; i < items.Count; i++) Fill(new Rect(X(i), area.y, lineWidth, area.height), color);
                return;
            }

            if (_texture == null || _texture.width != w)
            {
                Dispose();
                _counts = new int[w + 1];
                _pixels = new Color32[w];
                _texture = new Texture2D(w, 1, TextureFormat.RGBA32, false)
                {
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Point,
                    hideFlags = HideFlags.DontSave,
                };
            }

            var left = GUIUtility.GUIToScreenPoint(new Vector2(area.x, area.y)).x;
            var offset = left - Mathf.Floor(left - lineWidth * scale);
            var key = ((object)items, start, length, area.x, area.width, scale, offset);
            var alpha = Fade(color).a;
            var rebuild = _key != key;
            if (rebuild)
            {
                _key = key;
                Array.Clear(_counts, 0, _counts.Length);
                for (var i = 0; i < items.Count; i++)
                {
                    // 沿用 IMGUI 对起点和宽度各自的像素对齐。1440p 下一个界面单位的线仍只占一列。
                    var aligned = GUIUtility.AlignRectToDevice(new Rect(X(i), area.y, lineWidth, area.height), out var width, out _);
                    var x = Mathf.RoundToInt((aligned.x - area.x) * scale + offset);
                    var a = Mathf.Clamp(x, 0, w);
                    var b = Mathf.Clamp(x + width, 0, w);
                    _counts[a]++;
                    _counts[b]--;
                }
                for (var i = 1; i < w; i++) _counts[i] += _counts[i - 1];
            }

            if (rebuild || _alpha != alpha)
            {
                _alpha = alpha;
                for (var i = 0; i < w; i++)
                {
                    var n = _counts[i];
                    var opacity = n == 0 ? 0 : n == 1 || alpha == 1 ? alpha : 1 - Mathf.Pow(1 - alpha, n);
                    _pixels[i] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(255 * opacity));
                }
                _texture.SetPixels32(_pixels);
                _texture.Apply(false);
            }

            GUI.DrawTexture(new Rect(area.x - offset / scale, area.y, w / scale, area.height),
                _texture, ScaleMode.StretchToFill, true, 0, With(color, 1), 0, 0);
        }
    }

    // 360 根细条只有亮暗分界在动。按当前实际像素宽度画一次透明蒙版，播放头两侧分别贴图。
    private void DrawDensity(float[] density, Rect r, float head, float bottom)
    {
        if (r.width <= 0) return;
        var scale = ScreenScale;
        var w = Mathf.Clamp(Mathf.RoundToInt(r.width * scale), 1, SystemInfo.maxTextureSize);
        var h = Mathf.Max(1, Mathf.RoundToInt(13 * scale));
        if (_densityTexture == null || _densityTexture.width != w || _densityTexture.height != h || _drawnDensity != density)
        {
            if (_densityTexture != null) Destroy(_densityTexture);
            var pixels = new Color32[w * h];
            var bw = r.width / DensityBuckets;
            for (var i = 0; i < density.Length; i++)
            {
                if (density[i] <= 0) continue;
                var x0 = Mathf.RoundToInt((float)i * w / DensityBuckets);
                var x1 = Mathf.Min(w, Mathf.RoundToInt((i * bw + Mathf.Max(1, bw - 1)) * w / r.width));
                var height = Mathf.Min(h, Mathf.RoundToInt(Mathf.Max(2, density[i] * 13) * scale));
                for (var y = 0; y < height; y++)
                    for (var x = x0; x < x1; x++) pixels[y * w + x] = new Color32(255, 255, 255, 255);
            }

            _densityTexture = new Texture2D(w, h, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Point,
                hideFlags = HideFlags.DontSave,
            };
            _densityTexture.SetPixels32(pixels);
            _densityTexture.Apply(false, true);
            _drawnDensity = density;
        }

        var split = Mathf.Clamp01(Mathf.Ceil((head - r.x) * DensityBuckets / r.width) / DensityBuckets);
        var saved = GUI.color;
        try
        {
            if (split > 0)
            {
                GUI.color = saved * Fade(With(Color.white, 0.26f));
                GUI.DrawTextureWithTexCoords(new Rect(r.x, r.y + 2, r.width * split, bottom - r.y - 2),
                    _densityTexture, new Rect(0, 0, split, 1));
            }

            if (split < 1)
            {
                GUI.color = saved * Fade(With(Color.white, 0.11f));
                GUI.DrawTextureWithTexCoords(new Rect(r.x + r.width * split, r.y + 2, r.width * (1 - split), bottom - r.y - 2),
                    _densityTexture, new Rect(split, 0, 1 - split, 1));
            }
        }
        finally
        {
            GUI.color = saved;
        }
    }

    /// <param name="build">打开编辑页时的进度：概览条从左往右画出来，胶囊从中间往两边展开。</param>
    private void Transport(EditSession s, Rect r, float build)
    {
        if (build <= 0.001f)
        {
            return;
        }

        // 进度条从左往右画出来；外层组留出把手的光和上方时间提示的位置
        var over = new Rect(r.x, r.y, r.width, 30);
        var reveal = new Rect(over.x - 30, over.y - 36, (over.width * build) + 60, over.height + 48);
        GUI.BeginGroup(reveal);
        GUI.BeginGroup(new Rect(-reveal.x, -reveal.y, _width, _height));
        Overview(s, over);
        GUI.EndGroup();
        GUI.EndGroup();

        var w = Mathf.Min(r.width, 1270);
        var capsule = new Rect(r.center.x - (w / 2), r.y + 42, w, 76);
        var saved = GUI.matrix;
        if (build < 1 && !Motion.Reduced)
        {
            GUIUtility.ScaleAroundPivot(new Vector2(Mathf.Lerp(0.72f, 1, build), 1), capsule.center);
        }

        Shifted(0, 0, build, () => Capsule(s, capsule));
        GUI.matrix = saved;
    }

    /// <summary>
    /// 全曲进度条（2026-12-14 用户：下面这个进度条根本看起来不像进度条，玩家不知道能拖）：
    /// 一条圆角轨道，开头到当前位置填成绿色，当前位置是一个白色的圆形把手（悬停、拖动时变大、发光）；
    /// 轨道上方是音符疏密（已播放的亮一些），黄点待检查、绿色刻度改过、白线选中，浅色一段是音符区正看着的范围。
    /// 悬停时在鼠标处显示那里的时间，拖动时显示当前时间。点或拖动轨道上任意处跳过去。
    /// </summary>
    private void Overview(EditSession s, Rect r)
    {
        var doc = s.Doc;
        var start = s.Start;
        var length = Math.Max(1, s.End + 1 - start);
        float X(double t) => r.x + (float)((t - start) / length * r.width);

        var e = Event.current;
        var id = GUIUtility.GetControlID(FocusType.Passive);
        var dragging = GUIUtility.hotControl == id;
        var over = _ui.Interactive && new Rect(r.x - 8, r.y - 4, r.width + 16, r.height + 8).Contains(e.mousePosition);
        var lift = Motion.Reduced ? (over || dragging ? 1 : 0) : Motion.Animate("ed:barlift", over || dragging ? 1 : 0, Motion.Feedback);
        var trackY = r.yMax - 8;
        var trackH = Mathf.Lerp(6, 8, lift);
        var track = new Rect(r.x, trackY - (trackH / 2), r.width, trackH);
        var head = Mathf.Clamp(X(s.ViewTime), r.x, r.xMax);

        if (Repaint)
        {
            // 音符疏密：轨道上方的细条，已播放的部分亮一些
            DrawDensity(s.Density(DensityBuckets), r, head, track.y - 4);

            // A/B 位置和时间轴共用谱面坐标。区间着色保留进度条和把手。
            var loop = s.Loop;
            if (loop.Active)
            {
                var left = X(loop.A!.Value);
                Fill(new Rect(left, r.y, X(loop.B!.Value) - left, r.height), With(Ok, 0.13f), 4);
            }

            if (loop.A.HasValue) Fill(new Rect(X(loop.A.Value) - 1, r.y, 2, r.height), With(Ok, 0.85f), 1);
            if (loop.B.HasValue) Fill(new Rect(X(loop.B.Value) - 1, r.y, 2, r.height), With(Ok, 0.85f), 1);

            // 轨道和已播放的部分
            Fill(track, With(Color.white, 0.1f + (0.05f * lift)), trackH / 2);
            Fill(new Rect(track.x, track.y, Mathf.Max(trackH, head - track.x), trackH), Ok, trackH / 2);

            // 音符区正看着的一段
            var (below, above) = _fieldSpan;
            var v0 = Mathf.Max(r.x, X(s.ViewTime - below));
            var v1 = Mathf.Min(r.xMax, X(s.ViewTime + above));
            Fill(new Rect(v0, track.y - 3, Mathf.Max(2, v1 - v0), trackH + 6), With(Color.white, 0.08f), 5);

            Memo(s);
            _changedMarks.Draw(_changedTimes, static t => t, start, length, new Rect(r.x, track.yMax + 2, r.width, 4), 2, Ok);

            for (var i = 0; i < _memoReviews.Count; i++)
            {
                Circle(new Vector2(X(doc.Notes[_memoReviews[i]].HintTime), r.y + 3), 3, Warn);
            }

            _selectedMarks.Draw(s.Tab.SelectedNotes(), static n => n.HintTime, start, length,
                new Rect(r.x, r.y + 6, r.width, track.y - r.y - 6), 1, With(Color.white, 0.55f));

            // 把手
            var radius = Mathf.Lerp(7, 10, lift);
            Glow(new Rect(head - 26, trackY - 26, 52, 52), With(Ok, 0.3f + (0.3f * lift)));
            Circle(new Vector2(head, trackY), radius, Color.white);
            Circle(new Vector2(head, trackY), radius - 3, Ok);

            // 时间提示：拖动时是当前时间，悬停时是鼠标那里的时间
            if (dragging || over)
            {
                var px = dragging ? head : Mathf.Clamp(e.mousePosition.x, r.x, r.xMax);
                var t = start + ((px - r.x) / r.width * length);
                if (!dragging)
                {
                    Fill(new Rect(px - 0.5f, r.y, 1, track.yMax - r.y), With(Color.white, 0.35f));
                }

                var text = EditTimeline.Clock(Math.Max(0, t)).Substring(0, 8);
                var tw = Measure(text, 12, Face.Mono, true).x + 16;
                var pill = new Rect(Mathf.Clamp(px - (tw / 2), r.x, r.xMax - tw), r.y - 30, tw, 22);
                Fill(pill, new Color(0.06f, 0.064f, 0.08f, 0.96f), 11);
                Stroke(pill, With(Color.white, 0.1f), 1, 11);
                Label(pill, text, 12, Text, Face.Mono, true, TextAnchor.MiddleCenter);
            }
        }

        switch (e.GetTypeForControl(id))
        {
            case EventType.MouseDown when e.button == 0 && over:
                _ui.CapturePointer(id);
                Scrub(s, r, start, length, e.mousePosition.x, smooth: true);
                e.Use();
                break;
            case EventType.MouseDrag when dragging:
                Scrub(s, r, start, length, e.mousePosition.x, smooth: false);
                e.Use();
                break;
            case EventType.MouseUp when dragging:
                _ui.ReleasePointer();
                e.Use();
                break;
        }
    }

    private void Scrub(EditSession s, Rect r, double start, double length, float x, bool smooth)
    {
        var t = start + (Mathf.Clamp01((x - r.x) / r.width) * length);
        if (smooth && !_player.Playing)
        {
            _viewTarget = t;
            return;
        }

        _viewTarget = double.NaN;
        s.ViewTime = t;
        if (_player.Playing)
        {
            _player.Seek(t);
        }
    }

    private void Capsule(EditSession s, Rect r)
    {
        Fill(r, new Color(0.075f, 0.082f, 0.095f, 0.92f), r.height / 2);
        Stroke(r, With(Color.white, 0.07f), 1, r.height / 2);
        var x = r.x + 14;
        var cy = r.center.y;
        var start = new Rect(x, cy - 19, 38, 38);
        if (_ui.Button("toStart", start, "", "prev", ButtonKind.Ghost)) ToStart(s);
        _ui.KeyTip("toStart", start, s.Loop.Active ? Lang.T("回到循环起点") : Lang.T("回到开头"));
        x = start.xMax + 20;

        // 播放
        var play = new Rect(x, cy - 27, 54, 54);
        var hover = _ui.Hover("play", play);
        Glow(new Rect(play.x - 14, play.y - 10, play.width + 28, play.height + 26), With(Ok, 0.25f + (0.15f * hover)));
        Gradient(play, Color.Lerp(new Color(0.49f, 0.94f, 0.71f), Color.white, 0.14f * hover), Ok, 27);
        PlaybackIcon.Draw("ed:transportIcon", play, 20, _player.Playing, Ink, Ok);
        _ui.KeyTip("play", play, Lang.T("空格"));
        if (_ui.Click(play))
        {
            TogglePlay(s);
        }

        x = play.xMax + 20;
        var now = EditTimeline.Clock(_player.Playing ? _player.Position : s.ViewTime);
        Label(new Rect(x, cy - 16, 132, 32), now, 22, Text, Face.Mono, true);
        Label(new Rect(x + 126, cy - 12, 104, 26), "/ " + EditTimeline.Clock(s.End), 14, Text3, Face.Mono);
        x += 238;
        Divider(x, cy);
        x += 18;

        // 速度
        Label(new Rect(x, cy - 11, 40, 22), Lang.T("速度"), 13, Text3);
        x += Measure(Lang.T("速度"), 13).x + 10;
        var speeds = new[] { "0.5×", "0.75×", "1×" };
        var values = new[] { 0.5f, 0.75f, 1f };
        var seg = new Rect(x, cy - 17, Ui.SegmentedWidth(speeds), 34);
        var current = Array.IndexOf(values, _player.Speed);
        var picked = _ui.Segmented("speed", seg, speeds, current < 0 ? 2 : current);
        if (picked != current && picked >= 0)
        {
            _player.SetSpeed(values[picked]);
        }

        x = seg.xMax + 16;
        Divider(x, cy);
        x += 18;

        // 循环：两个标记点跟随实际时间显示，短屏先收紧间隔。
        var loop = s.Loop;
        var reset = new Rect(x, cy - 17, 34, 34);
        if (_ui.Button("loopReset", reset, "", "repeat", loop.Active ? ButtonKind.Normal : ButtonKind.Ghost))
        {
            if (loop.A.HasValue || loop.B.HasValue) ClearLoop(s);
            else MarkLoop(s, true);
        }
        _ui.KeyTip("loopReset", reset, loop.A.HasValue || loop.B.HasValue ? Lang.T("清除循环") : Lang.T("设置循环起点"));
        x = reset.xMax + 6;
        var markerWidth = Mathf.Clamp((r.xMax - x - 392) / 2, 48, 104);
        LoopMarker(s, new Rect(x, cy - 16, markerWidth, 32), true);
        x += markerWidth + 6;
        LoopMarker(s, new Rect(x, cy - 16, markerWidth, 32), false);
        x += markerWidth + 16;
        Divider(x, cy);
        x += 16;

        // 打拍声
        var drum = new Rect(x, cy - 16, 72, 32);
        Icon(new Vector2(x + 10, cy), 18, "drum", _player.HasHitSound ? Text2 : With(Text3, 0.5f));
        var sw = new Rect(x + 30, cy - 12, 42, 24);
        _player.HitSounds = _ui.SwitchControl("hits", sw, drum, _player.HitSounds);
        _ui.KeyTip("hits", drum, Lang.T("打拍声"));
        x = sw.xMax + 16;
        Divider(x, cy);
        x += 16;

        // 音量、缩放
        var rest = r.xMax - 20 - x;
        var each = (rest - 60) / 2;
        Icon(new Vector2(x + 10, cy), 17, "volume", Text3);
        _player.Volume = _ui.Slider("vol", new Rect(x + 26, cy - 16, each - 10, 32), _player.Volume, 0, 1, 0.05f, v => Mathf.RoundToInt(v * 100) + "%", compact: true);
        x += each + 30;
        Icon(new Vector2(x + 10, cy), 17, "search", Text3);
        s.PixelsPerSecond = _ui.Slider("zoom", new Rect(x + 26, cy - 16, each - 10, 32), s.PixelsPerSecond, 90, 1400, 10, v => Mathf.RoundToInt(v / 3.6f) + "%",
            compact: true);
    }

    private void LoopMarker(EditSession s, Rect r, bool first)
    {
        var value = first ? s.Loop.A : s.Loop.B;
        var id = first ? "loopA" : "loopB";
        var hover = _ui.Hover(id, r);
        var color = s.Loop.TooShort ? Warn : Ok;
        Fill(r, value == null ? With(Color.white, 0.05f + 0.06f * hover) : With(color, 0.13f + 0.10f * hover), 9);
        var label = first ? "A" : "B";
        if (value != null && r.width > 75) label += " " + EditTimeline.Clock(value.Value).Substring(0, 8);
        Label(r, label, 13, value == null ? Text2 : color, Face.Mono, true, TextAnchor.MiddleCenter);
        _ui.KeyTip(id, r, first ? Lang.T("设置循环起点") : Lang.T("设置循环终点"));
        if (_ui.Click(r)) MarkLoop(s, first);
    }

    private double EditPosition(EditSession s) => _player.Playing ? _player.Position :
        double.IsNaN(_viewTarget) ? s.ViewTime : _viewTarget;

    private void MarkLoop(EditSession s, bool first)
    {
        var time = EditPosition(s);
        s.Loop.Set(first, time);
        if (s.Loop.TooShort) Toast(Lang.T("循环区间至少需要 50 毫秒。"), false);
        if (_player.Playing) _player.Seek(time);
    }

    private void ClearLoop(EditSession s)
    {
        var time = EditPosition(s);
        s.Loop.Clear();
        if (_player.Playing) _player.Seek(time);
    }

    private void ToStart(EditSession s) =>
        SeekView(s, s.Loop.Active ? s.Loop.A!.Value : s.Start);

    private static void Divider(float x, float cy) => Fill(new Rect(x, cy - 14, 1, 28), With(Color.white, 0.08f));
}
