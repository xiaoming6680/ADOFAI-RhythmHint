using System;
using RhythmHint.Core;
using UnityEngine;

namespace RhythmHint;

/// <summary>
/// 手序编辑器和曲库试听的音频时钟。游戏暂停会冻结全局 dspTime，忽略暂停的音源却仍在混音。
/// 这时用正在播放的音源计时，前奏空白、没有音乐和音乐结束后才靠实时时间衔接。绝不解除游戏的暂停。
/// </summary>
internal sealed class PreviewAudioClock
{
    private readonly SmoothSongClock _smooth = new();
    private double _real;
    private double _position;
    private double _sampleClock;

    internal bool Relative { get; private set; }
    internal double Now => Relative ? _position : AudioSettings.dspTime;

    internal double Reset()
    {
        Relative = AudioListener.pause;
        _real = Time.realtimeSinceStartupAsDouble;
        _position = _sampleClock = 0;
        _smooth.Advance(0, _real, 1, false);
        return Now;
    }

    /// <param name="source">当前这一段的音源，不用排好队的下一段。</param>
    /// <param name="origin">这一段在时钟上的起点。</param>
    /// <param name="musicAtOrigin">起点在音乐中的位置，负值表示先走一段空白。</param>
    /// <param name="speed">音乐每秒播放的秒数。</param>
    internal double Read(AudioSource source, double origin, double musicAtOrigin, float speed)
    {
        if (!Relative) return AudioSettings.dspTime;

        var real = Time.realtimeSinceStartupAsDouble;
        var next = _position + (real - _real);
        var sampled = false;
        _real = real;
        if (next >= origin && source.isPlaying && source.clip is { } clip)
        {
            var sample = (double)source.timeSamples / clip.frequency;
            // PlayDelayed 在真正出声前就会报 isPlaying，且游标可能还在指定的起点。
            if (sample > Math.Max(0, musicAtOrigin))
            {
                next = origin + ((sample - musicAtOrigin) / speed);
                sampled = true;
            }
        }

        // timeSamples 一次跳一块音频缓冲。打拍声照原始采样位置排，画面在两次采样之间按帧前进。
        _sampleClock = next;
        return _position = Math.Max(_position, _smooth.Advance(next, real, 1, sampled));
    }

    internal void Schedule(AudioSource source, double at)
    {
        // 暂停时给 PlayScheduled 传冻结的全局时间会立即响。PlayDelayed 仍按混音采样数延迟。
        if (Relative) source.PlayDelayed((float)Math.Max(0, at - _sampleClock));
        else source.PlayScheduled(at);
    }
}
