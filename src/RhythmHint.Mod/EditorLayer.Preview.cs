using System;
using System.IO;
using RhythmHint.Core;
using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

internal sealed partial class EditorLayer
{
    private readonly LibraryPreview _preview = new();
    private AudioSource? _mutedMenu;

    // 只静音游戏自己的菜单歌曲。菜单仍按原时间走，不暂停全局监听器，不碰关卡和编辑器的音源。
    private void LateUpdate()
    {
        SkipCoveredLevel();
        var menu = (_visible || CoverPending) && !ADOBase.isScnGame && !ADOBase.isLevelEditor
            ? ADOBase.conductor?.song : null;
        if (_mutedMenu != menu) RestoreMenuMusic();
        if (menu != null && !menu.mute)
        {
            menu.mute = true;
            _mutedMenu = menu;
        }
    }

    private void RestoreMenuMusic()
    {
        if (_mutedMenu != null) _mutedMenu.mute = false;
        _mutedMenu = null;
    }

    private void OnDisable()
    {
        if (_restoreLoop != null) StopCoroutine(_restoreLoop);
        _restoreLoop = null;
        RestoreCameras();
        RestoreMenuMusic();
    }

    private float _selectAt;
    private LibraryLevel? _previewLevel;
    private string _previewSong = "";
    private int _seekPointer;
    private float _previewCursor;

    private void TickPreview()
    {
        var entry = _visible && _page == Page.Library && !LoadingScreen.Active &&
            _libSelected >= 0 && _libSelected < _entries.Count ? _entries[_libSelected] : null;
        var level = entry?.Level;
        if (level != _previewLevel)
        {
            if (_seekPointer != 0 && GUIUtility.hotControl == _seekPointer) _ui.ReleasePointer();
            _seekPointer = 0;
            _previewLevel = level;
            _selectAt = Time.unscaledTime;
            _previewSong = level != null && level.Header.SongFile.Length > 0 ? Path.Combine(level.Folder, level.Header.SongFile) : "";
        }

#if RHYTHMHINT_DEV
        var coverStart = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
        // 只为停留的曲目解码原图。读图、刷新难度和试听不挤在同一帧。
        // 直开当前关卡也要推进异步请求，但不能启动曲库的试听音源。
        if (_visible && _page is Page.Edit or Page.Export && _session != null)
            _library.TickCover(_session.Artwork, float.PositiveInfinity);
        else
            _library.TickCover(level, Time.unscaledTime - _selectAt);
#if RHYTHMHINT_DEV
        AutoShot.CoverTicks += System.Diagnostics.Stopwatch.GetTimestamp() - coverStart;
#endif
        TickEstimates(entry);
        var header = level?.Header;
        _preview.Tick(_previewSong, header?.HasPreviewStart == true ? header.PreviewStart : null,
            header?.PreviewDuration ?? 0, !Main.Settings.EditorPreviewOff);
    }

    private void TogglePreview()
    {
        if (!_preview.Available || _previewLevel == null) return;
        Main.Settings.EditorPreviewOff = !Main.Settings.EditorPreviewOff;
        Main.Settings.Save(Main.Mod);
    }

    private void SeekPreview(float fraction)
    {
        if (!_preview.Available) return;
        _preview.Seek(fraction);
        if (Main.Settings.EditorPreviewOff) TogglePreview();
    }

    // 与 v2 的 listen 一致，按钮 46、两处间距 16、波形高 40。进度只取当前试听片段。
    private void ListenRow(LibEntry entry, Rect r, bool live)
    {
        var active = live && entry.Level == _previewLevel && _preview.Available;
        var enabled = active && !Main.Settings.EditorPreviewOff;
        var button = new Rect(r.x, r.y, 46, 46);
        var label = active ? Lang.T("试听") : Lang.T("暂无试听");
        var labelW = Measure(label, 13, Face.Mono).x;
        var wave = new Rect(button.xMax + 16, r.center.y - 20, Mathf.Max(12, r.width - 78 - labelW), 40);
        var hover = active ? _ui.Hover("albumPlay", button) : 0;
        var pressed = false;
        var click = active && _ui.Click(button, out pressed);
        var cap = Grow(button, pressed ? -1 : 0);
        Fill(cap, With(Color.white, active ? 0.12f + 0.07f * hover : 0.045f), 23);
        Stroke(cap, With(Color.white, active ? 0.18f + 0.12f * hover : 0.08f), 1, 23);
        PlaybackIcon.Draw("ed:listenIcon", cap, 19, enabled, active ? Text : Text3, Ok, live);
        if (active) _ui.KeyTip("albumPlay", button, (enabled ? Lang.T("暂停试听") : Lang.T("试听")) + "  " + Lang.T("空格"));
        if (click) TogglePreview();

        var e = Event.current;
        var control = GUIUtility.GetControlID(FocusType.Passive);
        var over = active && _ui.Over(wave);
        var dragging = active && _seekPointer == control && GUIUtility.hotControl == control;
        var cursor = Mathf.Clamp01((e.mousePosition.x - wave.x) / wave.width);
        if (active && _ui.Interactive && e.type == EventType.MouseDown && e.button == 0 && over)
        {
            _ui.CapturePointer(_seekPointer = control);
            _previewCursor = cursor;
            e.Use();
        }
        else if (dragging && e.type == EventType.MouseDrag)
        {
            _previewCursor = cursor;
            e.Use();
        }
        else if (dragging && e.type == EventType.MouseUp)
        {
            _seekPointer = 0;
            _ui.ReleasePointer();
            if (_ui.Interactive) SeekPreview(cursor);
            e.Use();
        }

        if (!Repaint) return;
        var progress = dragging ? _previewCursor : active ? _preview.Progress : 0;
        var peaks = _preview.Peaks;
        var step = Mathf.Max(4, wave.width / PreviewEnvelope.Bars);
        var bars = Math.Max(1, Mathf.FloorToInt(wave.width / step));
        for (var i = 0; i < bars; i++)
        {
            var t = (i + 0.5f) / bars;
            // 整段就绪前只画进度刻度。进度、拖动、音量和循环都不改变同一段的高度。
            var h = 3f;
            if (active && peaks.Length > 0)
            {
                var from = i * peaks.Length / bars;
                var to = (i + 1) * peaks.Length / bars;
                float peak = 0;
                for (var j = from; j < to; j++) peak = Mathf.Max(peak, peaks[j]);
                h += 35 * peak;
            }
            var opacity = active ? (t <= progress ? 0.87f : 0.24f) : 0.10f;
            Fill(new Rect(wave.x + t * wave.width - 1.2f, wave.center.y - h / 2, 2.4f, h), With(Color.white, opacity), 1.2f);
        }

        Label(new Rect(wave.xMax + 16, r.y, labelW + 4, r.height), label, 13, Text3, Face.Mono);
        if ((over || dragging) && _preview.Ready)
        {
            var at = dragging ? _previewCursor : cursor;
            var px = wave.x + at * wave.width;
            Fill(new Rect(px, wave.y, 2, wave.height), Ok, 1);
            var time = EditTimeline.Clock(_preview.Span.TimeAt(at));
            var tw = Measure(time, 12, Face.Mono).x + 22;
            var tip = new Rect(Mathf.Clamp(px - tw / 2, wave.x, wave.xMax - tw), wave.yMax + 5, tw, 24);
            Fill(tip, CardFill, 10);
            Label(tip, time, 12, Text, Face.Mono, anchor: TextAnchor.MiddleCenter);
        }
    }
}
