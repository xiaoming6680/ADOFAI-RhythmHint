using System;
using System.IO;
using RhythmHint.Core;
using UnityEngine;
using UnityEngine.Networking;

namespace RhythmHint;

/// <summary>
/// 曲库的试听（2026-12-14 用户：怎么没有做网页上的试听）：选中一关停 0.35 秒后读它的歌，从关卡设置的试听起点放试听长度
/// （previewSongStart、previewSongDuration；没写时从全曲三分之一处放 15 秒），开头结尾各淡 0.4 秒、循环；换关卡时旧的淡出、新的淡入；
/// 音量跟游戏的音乐音量（<see cref="ReplayApi.LevelVolume"/>）。没有目标（进编辑页、关编辑器、回游戏、加载界面盖着）时淡出停下。
/// 歌用 UnityWebRequest 流式解码，按采样位置定位。读不了的歌（格式不支持、文件不在）不放，不报错。
/// </summary>
internal sealed class LibraryPreview : IDisposable
{
    private const float Fade = 0.4f;
    private const float Settle = 0.35f;
    private GameObject? _host;
    private Voice? _now;
    private Voice? _old;
    private string _want = "";
    private double? _start;
    private double _length;
    private float _wantSince;
    private UnityWebRequest? _loading;
    private bool _started;
    private float _pendingPosition;
    private readonly PreviewWaveform _waveform = new();

    public string Playing => _now is { Paused: false } ? _want : "";
    public bool Available { get; private set; }
    public bool Ready => _now != null;
    public float Progress => _now?.Progress ?? _pendingPosition;
    public double Duration => _now?.Duration ?? 0;
#if RHYTHMHINT_DEV
    internal double SampleTime => _now?.SampleTime ?? 0;
    internal bool OutputActive => _now?.OutputActive ?? false;
#endif
    public PreviewTiming Span => _now?.Span ?? default;
    public float[] Peaks => _waveform.Peaks;

    /// <summary>曲库页与试听片段一起切换。暂停保留当前位置，离开曲库才释放播放器。</summary>
    public void Tick(string song, double? start, double length, bool enabled)
    {
        var now = Time.unscaledTime;
        if (_want != song || _start != start || _length != length)
        {
            _want = song;
            _start = start;
            _length = length;
            _wantSince = now;
            _started = false;
            _pendingPosition = 0;
            _waveform.Reset();
            Available = song.Length > 0 && TypeOf(song) != AudioType.UNKNOWN;
            if (_now != null)
            {
                _old?.Stop();
                _old = _now;
                _old.FadeOutFrom = now;
                _now = null;
            }
            if (_loading != null)
            {
                _loading.Abort();
                _loading.Dispose();
                _loading = null;
            }
        }

        if (enabled && Available && !_started && now - _wantSince >= Settle)
        {
            _started = true;
            // 只为确实要播放的曲目查询文件，不在每次滚轮移动时访问磁盘。
            _loading = OpenLocalAudio(song);
            if (_loading == null) Available = false;
        }

        Poll();
        if (_now == null && _old == null) return;
        var volume = ReplayApi.LevelVolume();
        if (_now != null)
        {
            _now.SetPlaying(enabled);
            _now.Tick(now, volume);
            _waveform.Tick(song, _now.Span, _now.Frequency);
        }
        if (_old != null && !_old.Tick(now, volume))
        {
            _old.Stop();
            _old = null;
        }
    }

    public void Seek(float fraction)
    {
        _pendingPosition = Mathf.Clamp(fraction, 0, 0.999f);
        _wantSince = float.NegativeInfinity;
        _now?.Seek(_pendingPosition);
    }

    private static AudioType TypeOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".ogg" => AudioType.OGGVORBIS,
        ".mp3" => AudioType.MPEG,
        ".wav" => AudioType.WAV,
        ".aif" or ".aiff" => AudioType.AIFF,
        _ => AudioType.UNKNOWN,
    };

    internal static UnityWebRequest? OpenLocalAudio(string path)
    {
        if (!Uri.TryCreate(path, UriKind.Absolute, out var uri) || !uri.IsFile || uri.IsUnc ||
            TypeOf(path) == AudioType.UNKNOWN || !File.Exists(path)) return null;
        var request = UnityWebRequestMultimedia.GetAudioClip(uri.AbsoluteUri, TypeOf(path));
        if (request.downloadHandler is DownloadHandlerAudioClip handler)
        {
            // 本地文件也使用流式解码，避免生成整首音乐的压缩 AudioClip 阻塞主线程。
            handler.streamAudio = true;
        }

        request.SendWebRequest();
        return request;
    }

    private void Poll()
    {
        if (_loading == null || !_loading.isDone)
        {
            return;
        }

        var request = _loading;
        _loading = null;
        try
        {
            if (request.result != UnityWebRequest.Result.Success)
            {
                Main.Mod.Logger.Log($"曲库试听：读不了 {Path.GetFileName(_want)}（{request.error}）");
                Available = false;
                return;
            }

            var clip = DownloadHandlerAudioClip.GetContent(request);
            if (clip == null || clip.length <= 0)
            {
                if (clip != null) UnityEngine.Object.Destroy(clip);
                Available = false;
                return;
            }

            var span = PreviewTiming.Resolve(clip.length, _start, _length);
            _host ??= new GameObject("RhythmHint library preview") { hideFlags = HideFlags.HideAndDontSave };
            UnityEngine.Object.DontDestroyOnLoad(_host);
            var source = _host.AddComponent<AudioSource>();
            source.clip = clip;
            source.playOnAwake = false;
            source.loop = false;
            source.volume = 0;
            source.ignoreListenerPause = true;
            _now = new Voice(source, span);
            _now.Seek(_pendingPosition);
        }
        finally
        {
            request.Dispose();
        }
    }

    public void Dispose()
    {
        _waveform.Reset();
        _now?.Stop();
        _old?.Stop();
        _now = null;
        _old = null;
        _loading?.Abort();
        _loading?.Dispose();
        _loading = null;
        if (_host != null)
        {
            UnityEngine.Object.Destroy(_host);
            _host = null;
        }
    }

    /// <summary>正在放的一首：片段循环，每圈开头结尾各淡 <see cref="Fade"/> 秒；FadeOutFrom 之后整体淡出。</summary>
    private sealed class Voice
    {
        private readonly AudioSource _source;
        private readonly PreviewAudioClock _clock = new();
        private double _loopAt;
        private float _resumeGain;

        public Voice(AudioSource source, PreviewTiming span)
        {
            _source = source;
            Span = span;
            Frequency = source.clip.frequency;
        }

        public PreviewTiming Span { get; }
        public float Duration => _source.clip.length;
        public int Frequency { get; }
#if RHYTHMHINT_DEV
        public double SampleTime => (double)_source.timeSamples / _source.clip.frequency;
        public bool OutputActive => _source.isPlaying && !_source.mute && _source.volume > 0.001f;
#endif
        public bool Paused { get; private set; }
        public float Progress { get; private set; }
        public float FadeOutFrom { get; set; } = float.MaxValue;

        public void SetPlaying(bool play)
        {
            if (Paused == !play) return;
            Paused = !play;
            if (Paused) _source.Pause();
            else
            {
                _loopAt = _clock.Reset() - Progress * Span.Length;
                _resumeGain = 0;
                _source.UnPause();
            }
        }

        public void Seek(float fraction)
        {
            Progress = fraction;
            _loopAt = _clock.Reset() - Progress * Span.Length;
            _source.timeSamples = Mathf.Clamp((int)(Span.TimeAt(Progress) * _source.clip.frequency), 0, _source.clip.samples - 1);
            _resumeGain = 0;
            _source.volume = 0;
            if (!Paused && !_source.isPlaying)
            {
                // 给流式音源留出两三块缓冲的时间。游标与实际起播共用同一个 DSP 时间。
                var at = _clock.Now + 0.05;
                _loopAt = at - Progress * Span.Length;
                _clock.Schedule(_source, at);
            }
        }

        public bool Tick(float now, float volume)
        {
            if (_source == null) return false;
            if (Paused) return FadeOutFrom == float.MaxValue;
            if (_clock.Relative != AudioListener.pause) _loopAt = _clock.Reset() - Progress * Span.Length;
            var elapsed = Math.Max(0, _clock.Read(_source, _loopAt, Span.Start, 1) - _loopAt);
            if (elapsed >= Span.Length)
            {
                Seek(0);
                elapsed = 0;
            }

            Progress = Mathf.Clamp01((float)(elapsed / Span.Length));
            var edge = (float)Math.Min(elapsed, Span.Length - elapsed);
            _resumeGain = Mathf.Clamp01(_resumeGain + Time.unscaledDeltaTime / 0.055f);
            var fade = Mathf.Min(Fade, (float)Span.Length * 0.25f);
            var outK = 1 - Mathf.Clamp01((now - FadeOutFrom) / Fade);
            _source.volume = volume * Mathf.Clamp01(edge / fade) * outK * _resumeGain;
            return outK > 0;
        }

        public void Stop()
        {
            if (_source == null)
            {
                return;
            }

            var clip = _source.clip;
            _source.Stop();
            UnityEngine.Object.Destroy(_source);
            if (clip != null)
            {
                UnityEngine.Object.Destroy(clip);
            }
        }
    }
}
