using System.Collections.Generic;
using RhythmHint.Core;
using UnityEngine;

namespace RhythmHint;

/// <summary>
/// 游戏内手序编辑器的播放：用游戏已经载入的这首歌（scrConductor.song 的 AudioClip）和这一关的打击声，各放在编辑器自己的音源上，
/// 不碰游戏的音源（关卡暂停着、音乐停在暂停的地方）。时间按音频时钟（AudioSettings.dspTime）算，打拍声提前排好（PlayScheduled），不随帧率抖。
/// 游戏暂停时 AudioListener.pause 为真，编辑器的音源都设了 ignoreListenerPause 照常出声。
/// </summary>
internal sealed class EditorPlayer
{
    /// <summary>打拍声提前多久排进音频（秒）。</summary>
    private const double LookAhead = 0.2;

    private readonly AudioSource _music;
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

    public bool HasMusic => _music.clip != null;

    public bool HasHitSound => _ticks[0].clip != null;

    /// <summary>现在播到谱面的哪里（秒）。</summary>
    public double Position => Playing ? _startPosition + ((AudioSettings.dspTime - _startDsp) * Speed) : _position;

    public AudioClip? MusicClip => _music.clip;

    /// <summary>换一关：这首歌、打击声和音乐偏移（音乐里的位置 = 谱面时间 + offset）。</summary>
    public void Load(AudioClip? song, AudioClip? hit, double offset)
    {
        Stop();
        _music.clip = song;
        foreach (var t in _ticks)
        {
            t.clip = hit;
        }

        _offset = offset;
    }

    public void Play(double from)
    {
        Stop();
        _position = from;
        if (_music.clip == null)
        {
            // 没有音乐（官方关卡读不到、歌还没载入）：照样按时钟走，只放打拍声
            _startPosition = from;
            _startDsp = AudioSettings.dspTime + 0.05;
            _scheduledUntil = from;
            Playing = true;
            return;
        }

        var dsp = AudioSettings.dspTime + 0.05;
        var musicTime = from + _offset;
        _music.pitch = Speed;
        _music.volume = Volume * ReplayApi.LevelVolume();
        if (musicTime >= 0)
        {
            if (musicTime >= _music.clip.length)
            {
                return;
            }

            _music.time = (float)musicTime;
            _music.PlayScheduled(dsp);
        }
        else
        {
            // 谱面开头在音乐之前（倒计时）：晚一点开始放
            _music.time = 0;
            _music.PlayScheduled(dsp + (-musicTime / Speed));
        }

        _startPosition = from;
        _startDsp = dsp;
        _scheduledUntil = from;
        Playing = true;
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
        if (!Playing)
        {
            return;
        }

        _music.volume = Volume * ReplayApi.LevelVolume();
        var now = Position;
        if (now > end + 2)
        {
            Pause();
            return;
        }

        if (!HitSounds || !HasHitSound)
        {
            _scheduledUntil = now + (LookAhead * Speed);
            return;
        }

        var until = now + (LookAhead * Speed);
        var i = FirstAfter(notes, _scheduledUntil);
        for (; i < notes.Count && notes[i].HintTime <= until; i++)
        {
            if (notes[i].HintTime < now - 0.02)
            {
                continue; // 已经过了（刚跳过来、卡了一下）：不补响
            }

            var source = _ticks[_nextTick];
            _nextTick = (_nextTick + 1) % _ticks.Length;
            source.volume = Volume;
            source.PlayScheduled(_startDsp + ((notes[i].HintTime - _startPosition) / Speed));
        }

        _scheduledUntil = until;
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
