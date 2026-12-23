using System;
using System.Collections.Generic;
using RhythmHint.Core;
using UnityEngine;
using UnityEngine.Networking;

namespace RhythmHint;

/// <summary>
/// 游戏内手序编辑器的播放。音乐、时间轴和打拍声使用同一个 PreviewAudioClock，打拍声提前排好。
/// 已经开播的自制关另开本地音频流。两只音源共用同一份流式音乐会把暂停中的原曲重置到起点。
/// </summary>
internal sealed class EditorPlayer
{
    /// <summary>打拍声提前多久排进音频（秒）。</summary>
    private const double LookAhead = 0.2;

    private AudioSource _music;
    private AudioSource _nextMusic;
    private UnityWebRequest? _loading;
    private AudioClip? _preview;
    // null 表示允许复用游戏里的 clip。独立试听失败时也不能碰已暂停的原曲。
    private string? _path;
    private readonly PreviewAudioClock _clock = new();
    private EditLoop _loop = new();
    private double _boundary = double.PositiveInfinity;
    private bool _queued;
    private readonly AudioSource[] _ticks;
    private int _nextTick;
    private double _startPosition;
    private double _startDsp;
    private double _position;
    private double _scheduledUntil;
    private double _offset;

    public EditorPlayer(GameObject host)
    {
        _music = NewSource(host);
        _nextMusic = NewSource(host);
        _ticks = new AudioSource[12];
        for (var i = 0; i < _ticks.Length; i++)
        {
            _ticks[i] = NewSource(host);
        }
    }

    public bool Playing { get; private set; }

    /// <summary>播放速度（0.5、0.75、1）：音乐跟着变调，和游戏练习模式一样。</summary>
    public float Speed { get; private set; } = 1;

    public float Volume { get; set; } = 0.8f;

    public bool HitSounds { get; set; } = true;

    public bool LoadingMusic => _loading != null;
    public bool HasMusic => LoadingMusic || _music.clip != null;

    public bool HasHitSound => _ticks[0].clip != null;

    /// <summary>现在播到谱面的哪里（秒）。</summary>
    public double Position => Playing
        ? _loop.Wrap(_startPosition + Math.Max(0, _clock.Now - _startDsp) * Speed) : _position;

    // 导出仍使用游戏载入的原音频，试听的流式音频不一定能读出 PCM。
    public AudioClip? MusicClip { get; private set; }

    /// <summary>换一关：这首歌、打击声和音乐偏移（音乐里的位置 = 谱面时间 + offset）。</summary>
    public void Load(AudioClip? song, AudioClip? hit, double offset, EditLoop loop, string? path)
    {
        ReleaseMusic();
        _loop = loop;
        MusicClip = song;
        _path = path;
        PrepareMusic();
        foreach (var t in _ticks)
        {
            t.clip = hit;
        }

        _offset = offset;
    }

    private void PrepareMusic()
    {
        if (_path == null) _music.clip = _nextMusic.clip = MusicClip;
        else if (_path.Length > 0) _loading = LibraryPreview.OpenLocalAudio(_path);
    }

    private void PollMusic()
    {
        if (_loading is not { isDone: true } request) return;
        _loading = null;
        using (request)
        {
            if (request.result == UnityWebRequest.Result.Success)
            {
                var clip = DownloadHandlerAudioClip.GetContent(request);
                if (clip != null && clip.length > 0) _preview = clip;
                else if (clip != null) UnityEngine.Object.Destroy(clip);
            }
        }
        _music.clip = _nextMusic.clip = _preview;
        // 慢盘上玩家可能已经起播、跳转或暂停。只接上当前仍在播放的位置。
        if (Playing && _music.clip != null) Play(Position);
    }

    public void ReleaseMusic()
    {
        Stop();
        _loading?.Abort();
        _loading?.Dispose();
        _loading = null;
        _music.clip = _nextMusic.clip = null;
        if (_preview != null) UnityEngine.Object.Destroy(_preview);
        _preview = null;
    }

    public void Play(double from)
    {
        // 快速重开会沿用原会话。文件被占用后也在下一次起播重试，拖动、变速和循环时不反复读盘。
        var prepare = !Playing && !HasMusic;
        Stop();
        if (prepare) PrepareMusic();
        if (_loop.Active && from >= _loop.B!.Value) from = _loop.A!.Value;
        _position = _startPosition = from;
        _startDsp = _clock.Reset() + 0.05;
        _scheduledUntil = _startDsp;
        _boundary = _loop.Active ? _startDsp + (_loop.B!.Value - from) / Speed : double.PositiveInfinity;
        ScheduleMusic(_music, from, _startDsp, _boundary);
        Playing = true;
    }

    // 按谱面秒数换算音频位置，音乐开始前只走计时器。下一段由第二个音源按 DSP 时间接续。
    private void ScheduleMusic(AudioSource source, double from, double dsp, double endDsp)
    {
        if (source.clip == null) return;
        var musicTime = from + _offset;
        var begins = dsp + Math.Max(0, -musicTime / Speed);
        if (musicTime >= source.clip.length || begins >= endDsp) return;
        source.pitch = Speed;
        source.volume = Volume * ReplayApi.LevelVolume();
        source.time = (float)Math.Max(0, musicTime);
        _clock.Schedule(source, begins);
        if (!_clock.Relative && !double.IsInfinity(endDsp)) source.SetScheduledEndTime(endDsp);
    }

    public void Pause()
    {
        if (!Playing)
        {
            return;
        }

        _position = Position;
        Stop();
    }

    public void Stop()
    {
        if (Playing)
        {
            _position = Position;
        }

        Playing = false;
        _music.Stop();
        _nextMusic.Stop();
        _queued = false;
        foreach (var t in _ticks)
        {
            t.Stop();
        }
    }

    public void Seek(double time)
    {
        if (Playing)
        {
            Play(time);
        }
        else
        {
            _position = time;
        }
    }

    public void SetSpeed(float speed)
    {
        if (Mathf.Approximately(speed, Speed))
        {
            return;
        }

        var at = Position;
        Speed = speed;
        if (Playing)
        {
            Play(at);
        }
    }

    /// <summary>每帧调用：把接下来一小段要响的打拍声排进去；放到头了就停。</summary>
    public void Update(IReadOnlyList<EditNote> notes, double end)
    {
        PollMusic();
        if (!Playing)
        {
            return;
        }

        if (_clock.Relative != AudioListener.pause)
        {
            // 倒计时期间按 F9，游戏可能在编辑器起播后才允许暂停。两套时间不能直接相减。
            Play(Position);
            return;
        }

        _music.volume = _nextMusic.volume = Volume * ReplayApi.LevelVolume();
        var dsp = _clock.Read(_music, _startDsp, _startPosition + _offset, Speed);
        if (_loop.Active)
        {
            var a = _loop.A!.Value;
            var span = (_loop.B!.Value - a) / Speed;
            if (dsp >= _boundary)
            {
                if (!_queued || dsp >= _boundary + span)
                {
                    // 长帧跨过了未排程的一圈，按照当前相位恢复，不把每圈的帧误差累加起来。
                    Play(Position);
                    return;
                }

                // 全局时钟冻结时不能给旧音源指定绝对结束时刻。下一段已按相对延迟起播。
                if (_clock.Relative) _music.Stop();
                (_music, _nextMusic) = (_nextMusic, _music);
                _startDsp = _boundary;
                _startPosition = a;
                _boundary += span;
                _queued = false;
            }

            if (!_queued && dsp + LookAhead >= _boundary)
            {
                ScheduleMusic(_nextMusic, a, _boundary, _boundary + span);
                _queued = true;
            }
        }
        else if (Position > end + 2)
        {
            Pause();
            return;
        }

        var until = dsp + LookAhead;
        if (HitSounds && HasHitSound)
        {
            // 每次只排到当前段和已排程的下一段。区间左闭右开，A 可以响，B 留给下一圈。
            var since = Math.Max(_scheduledUntil, dsp - 0.02);
            ScheduleTicks(notes, since, Math.Min(until, _boundary), _startDsp, _startPosition);
            if (_queued && until > _boundary)
            {
                var a = _loop.A!.Value;
                until = Math.Min(until, _boundary + (_loop.B!.Value - a) / Speed);
                ScheduleTicks(notes, Math.Max(_boundary, since), until, _boundary, a);
            }
        }
        _scheduledUntil = until;
    }

    private void ScheduleTicks(IReadOnlyList<EditNote> notes, double since, double until, double origin, double start)
    {
        if (until <= since) return;
        var first = start + (since - origin) * Speed;
        for (var i = FirstAfter(notes, first - 1e-7); i < notes.Count; i++)
        {
            var at = origin + (notes[i].HintTime - start) / Speed;
            if (at >= until - 1e-7) break;
            var source = _ticks[_nextTick];
            _nextTick = (_nextTick + 1) % _ticks.Length;
            source.volume = Volume;
            _clock.Schedule(source, at);
        }
    }

    private static int FirstAfter(IReadOnlyList<EditNote> notes, double time)
    {
        int lo = 0, hi = notes.Count;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (notes[mid].HintTime <= time)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }

    private static AudioSource NewSource(GameObject host)
    {
        var source = host.AddComponent<AudioSource>();
        source.playOnAwake = false;
        source.ignoreListenerPause = true; // 游戏暂停（AudioListener.pause）时编辑器照常出声
        source.spatialBlend = 0;
        return source;
    }
}
