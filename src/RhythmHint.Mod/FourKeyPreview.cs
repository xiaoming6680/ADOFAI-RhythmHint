using System;
using RhythmHint.Core;
using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

/// <summary>独立的连续手序示例。以实际排键结果为准，不接入关卡时钟、键盘或音频。</summary>
internal sealed class FourKeyPreview
{
    // 以 130 ms 换手间隔时的原速演示。每遍只留短空拍，下一遍的音符提前进入视野。
    private const float Travel = .375f;
    private const float Press = .055f;
    private static readonly string[] Passes = { "1 / 4", "2 / 4", "3 / 4", "4 / 4" };

    private sealed class Hit
    {
        public float Start, End;
        public int Lanes;
        public string Label = string.Empty;
        public bool Changed;
        public bool Chord => (Lanes & (Lanes - 1)) != 0;
        public Color Color => Chord ? Blue : Accent;
    }

    private string? _bindings, _plan;
    private string[] _keys = Array.Empty<string>();
    private Hit[][] _parts = Array.Empty<Hit[]>();
    private int _part, _frame, _pass;
    private float _time = -.25f, _highlightUntil;
    private float Period => _parts[_part][_parts[_part].Length - 1].End + .2f;

    private void Restart(int part)
    {
        _part = part;
        _pass = 0;
        _time = -.25f;
    }
    private bool _paused, _reduced;

    public string[] Keys(Settings s)
    {
        var labels = s.KeyLabelsFor(4);
        if (_bindings == labels && _keys.Length == 4) return _keys;
        _bindings = labels;
        _keys = Array.ConvertAll(KeyBindings.Split(labels), KeyBindings.Display);
        for (var i = 0; i < _keys.Length; i++)
            if (_keys[i].Length == 0) _keys[i] = "—";
        _plan = null;
        return _keys;
    }

    private void Refresh(Settings s)
    {
        if (_plan == s.FingeringKey) return;
        var phrases = FourKeyExamples.Plan(s);
        var timeScale = 130f / s.ResetWindowMs;
        var previous = _parts;
        _parts = new Hit[phrases.Length][];
        var first = -1;
        for (var i = 0; i < phrases.Length; i++)
        {
            var part = _parts[i] = new Hit[phrases[i].Count];
            for (var j = 0; j < part.Length; j++)
            {
                var note = phrases[i][j];
                var hit = part[j] = new Hit { Start = (float)note.Time * timeScale };
                foreach (var lane in note.Lanes)
                {
                    hit.Lanes |= 1 << lane.Key;
                    hit.End = Mathf.Max(hit.End, hit.Start + (float)lane.Value * timeScale);
                    if (hit.Label.Length > 0) hit.Label += "+";
                    hit.Label += _keys[lane.Key];
                }
                if (i >= previous.Length || j >= previous[i].Length || previous[i][j].Label == hit.Label) continue;
                hit.Changed = true;
                if (first < 0) first = i;
            }
        }

        _plan = s.FingeringKey;
        // 改设置就定位到第一个有变化的乐句。暂停时保留暂停，仍可对照所有改动。
        if (first >= 0)
        {
            Restart(first);
            _highlightUntil = Motion.Now + Period * Passes.Length;
        }
    }

    public void Draw(Ui ui, Rect r, Settings s)
    {
        Refresh(s);
        if (_reduced != Motion.Reduced) _paused = _reduced = Motion.Reduced;
        if (Repaint && _frame != Time.frameCount && !_paused && ui.Clip.Overlaps(r))
        {
            _frame = Time.frameCount;
            _time += Motion.FrameSeconds;
            var period = Period;
            if (_time >= period)
            {
                _time -= period;
                if (++_pass == Passes.Length) Restart((_part + 1) % _parts.Length);
            }
        }

        Fill(r, With(Base, .62f), 12);
        Stroke(r, With(Color.white, .08f), 1, 12);
        var button = new Rect(r.xMax - 98, r.y + 10, 86, 32);
        var title = new Rect(r.x + 14, button.y, 152, button.height);
        Label(title, Lang.T("手序示例"), 15, Text, bold: true);
        var hint = new Rect(title.xMax + 6, title.y, button.x - title.xMax - 14, title.height);
        FitLabel(hint, Lang.T("点击片段重播"), 12, Text3);
        if (ui.Button("fingerPlay", button, _paused ? Lang.T("播放") : Lang.T("暂停"))) _paused = !_paused;

        var lanes = new Rect(r.x + 12, r.y + 50, 156, r.height - 62);
        var height = (lanes.height + 3) / _parts.Length;
        for (var i = 0; i < _parts.Length; i++)
        {
            var row = new Rect(lanes.xMax + 10, lanes.y + i * height, r.width - lanes.width - 34, height - 3);
            if (ui.Click(row))
            {
                Restart(i);
                _paused = false;
            }
            var hover = ui.Hover("fingerPhrase" + i, row);
            if (!Repaint) continue;
            var active = i == _part;
            Fill(row, active ? With(Purple, .17f) : With(Color.white, .025f + .06f * hover), 7);
            var name = i switch
            {
                0 => Lang.T("单点与短串"),
                1 => s.UseRoll ? Lang.T("交替接轮指") : Lang.T("左右交替"),
                2 => s.UseRoll ? Lang.T("轮指回拍") : Lang.T("连续快打"),
                3 => Lang.T("双押衔接"),
                _ => Lang.T("交错长按"),
            };
            if (active) Label(new Rect(row.xMax - 66, row.y, 56, 22), Passes[_pass], 12, Text2, Face.Mono, anchor: TextAnchor.MiddleRight);
            Label(new Rect(row.x + 9, row.y, row.width - 76, 22), name, 13,
                active ? Mix(Purple, Color.white, .5f) : Text2, bold: active);
            Sequence(new Rect(row.x + 9, row.y + 22, row.width - 18, row.height - 25), _parts[i], active);
        }

        if (Repaint) Field(lanes, s.NotesUpward);
    }

    private void Sequence(Rect row, Hit[] hits, bool active)
    {
        const float gap = 4;
        float Cell(Hit h) => Mathf.Max(23, Measure(h.Label, 13, Face.Mono, true).x + 10);
        var total = -gap;
        foreach (var hit in hits) total += Cell(hit) + gap;
        // 长按键名放不下时用四个小点标出实际轨道，不把左右 Shift 都截成省略号。
        var compact = total > row.width;
        var x = row.x;
        foreach (var hit in hits)
        {
            var r = new Rect(x, row.y, compact ? 26 : Cell(hit), row.height);
            var lit = active && _time >= hit.Start && _time < hit.End + Press;
            var changed = hit.Changed && Motion.Now < _highlightUntil;
            Fill(r, lit ? hit.Color : changed ? With(Purple, .42f) : With(Color.white, .075f), 4);
            if (changed) Stroke(r, Purple, 1, 4);
            if (hit.End > hit.Start) Fill(new Rect(r.x + 3, r.yMax - 2, r.width - 6, 2), Accent, 1);
            if (compact)
            {
                for (var lane = 0; lane < 4; lane++)
                    Circle(new Vector2(x + 5.5f + lane * 5, r.center.y), 2,
                        (hit.Lanes & (1 << lane)) == 0 ? With(Text3, .35f) : lit ? Ink : Text);
            }
            else Label(r, hit.Label, 13, lit ? Ink : hit.Chord ? Mix(Blue, Text, .35f) : Text, Face.Mono, true, TextAnchor.MiddleCenter);
            x = r.xMax + gap;
        }
    }

    private void Field(Rect r, bool upward)
    {
        Fill(r, Base, 7);
        var w = r.width / 4;
        var line = upward ? r.y + 19 : r.yMax - 19;
        var speed = (upward ? 1 : -1) * (r.height - 22) / Travel;
        for (var lane = 0; lane < 4; lane++)
        {
            var x = r.x + lane * w;
            if (lane > 0) Fill(new Rect(x, r.y, 1, r.height), Border);
            var cap = new Rect(x + 2, line - 15, w - 4, 30);
            var color = Surface2;
            var lit = false;
            DrawHits(_time);
            if (_pass + 1 < Passes.Length && Period - _time < Travel) DrawHits(_time - Period);

            void DrawHits(float time)
            {
                foreach (var hit in _parts[_part])
                {
                    if ((hit.Lanes & (1 << lane)) == 0 || time >= hit.End + Press) continue;
                    if (time >= hit.Start)
                    {
                        color = hit.Color;
                        lit = true;
                    }
                    var head = line + speed * Mathf.Max(0, hit.Start - time);
                    var tail = line + speed * (hit.End - time);
                    if (hit.End > hit.Start && hit.End > time)
                    {
                        var top = Mathf.Max(r.y, Mathf.Min(head, tail));
                        var bottom = Mathf.Min(r.yMax, Mathf.Max(head, tail));
                        if (bottom > top) Fill(new Rect(x + 7, top, w - 14, bottom - top), With(hit.Color, .55f), 3);
                    }
                    if (head < r.y + 4 || head > r.yMax - 4 || time >= hit.Start) continue;
                    var note = new Rect(x + 4, head - 4, w - 8, 8);
                    Fill(note, hit.Color, 2);
                    Stroke(note, With(Color.white, .8f), 1, 2);
                }
            }

            Fill(cap, color, 6);
            Stroke(cap, Border2, 1, 6);
            var size = Measure(_keys[lane], 14, Face.Mono, true).x > cap.width - 2 ? 10 : 14;
            Label(cap, Ellipsize(_keys[lane], size, cap.width - 2, Face.Mono, true), size,
                lit ? Ink : Text2, Face.Mono, true, TextAnchor.MiddleCenter);
        }
    }
}
