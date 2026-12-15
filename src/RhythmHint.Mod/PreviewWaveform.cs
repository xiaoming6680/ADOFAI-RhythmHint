using System;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MP3Sharp;
using RhythmHint.Core;

namespace RhythmHint;

/// <summary>一次只分析一个试听片段。后台拿不到 Unity 对象，整段算完才公布，切歌时取消旧任务。</summary>
internal sealed class PreviewWaveform
{
    private Task<float[]>? _work;
    private CancellationTokenSource? _cancel;
    private bool _requested;
    public float[] Peaks { get; private set; } = Array.Empty<float>();

    public void Reset()
    {
        _cancel?.Cancel();
        _cancel?.Dispose();
        _cancel = null;
        _work = null;
        _requested = false;
        Peaks = Array.Empty<float>();
    }

    public void Tick(string song, PreviewTiming span, int frequency)
    {
        if (!_requested) Start(song, span, frequency);
        if (_work == null || !_work.IsCompleted) return;
        var work = _work;
        _work = null;
        if (work.Status == TaskStatus.RanToCompletion) Peaks = work.Result;
        else if (work.IsFaulted) Main.Mod.Logger.Warning($"曲库：无法读取试听波形，保留进度条（{work.Exception?.GetBaseException().Message}）");
    }

    // 把闭包留在启动这一次，避免在每帧调用的 Tick 中分配。
    private void Start(string song, PreviewTiming span, int frequency)
    {
        _requested = true;
        _cancel = new CancellationTokenSource();
        var token = _cancel.Token;
        _work = Task.Run(() => Read(song, span, frequency, token), token);
    }

    // 由 NuGet 恢复，连同 MIT 许可嵌入，避免给游戏或其他 Mod 注册程序集解析回调。
    private static readonly Lazy<Type> Vorbis = new(() =>
    {
        using var source = typeof(PreviewWaveform).Assembly.GetManifestResourceStream("RhythmHint.NVorbis.dll")
            ?? throw new InvalidDataException();
        using var bytes = new MemoryStream();
        source.CopyTo(bytes);
        return Assembly.Load(bytes.ToArray()).GetType("NVorbis.VorbisReader", true)!;
    });

    internal static float[] Read(string song, PreviewTiming span, int frequency, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var file = new FileStream(song, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var format = Path.GetExtension(song).ToLowerInvariant();
        if (format == ".ogg")
        {
            var type = Vorbis.Value;
            using var reader = (IDisposable)Activator.CreateInstance(type, file, false)!;
            var channels = (int)type.GetProperty("Channels")!.GetValue(reader)!;
            var rate = (int)type.GetProperty("SampleRate")!.GetValue(reader)!;
            if (span.Start > 0) type.GetProperty("SamplePosition")!.SetValue(reader, (long)(span.Start * rate));
            var method = type.GetMethod("ReadSamples", new[] { typeof(float[]), typeof(int), typeof(int) })!;
            var read = (Func<float[], int, int, int>)method.CreateDelegate(typeof(Func<float[], int, int, int>), reader);
            return PreviewEnvelope.Build(rate, channels, span.Length, read, token);
        }

        if (format == ".mp3")
        {
            using var pcm = new MP3Stream(file);
            var rate = pcm.Frequency;
            if (rate <= 0) throw new InvalidDataException();
            // 游戏内置的 MP3Sharp 输出双声道 16 位 PCM。按解码帧跳过前缀，不按文件字节猜 VBR 时间。
            var bytes = new byte[16384];
            var skip = (long)(span.Start * rate) * 4;
            while (skip > 0)
            {
                token.ThrowIfCancellationRequested();
                int n = pcm.Read(bytes, 0, (int)Math.Min(skip, bytes.Length));
                if (n <= 0) return Array.Empty<float>();
                skip -= n;
            }

            return PreviewEnvelope.Build(rate, 2, span.Length, (data, offset, count) =>
            {
                var n = pcm.Read(bytes, 0, Math.Min(count * 2, bytes.Length)) / 2;
                for (var i = 0; i < n; i++)
                    data[offset + i] = (short)(bytes[i * 2] | (bytes[i * 2 + 1] << 8)) / 32768f;
                return n;
            }, token);
        }

        return ReadPcm(file, span, frequency, token);
    }

    // 普通 WAV、AIFF 的 PCM 可直接定位。识别不了的编码仅显示进度，不用示意波形冒充采样。
    private static float[] ReadPcm(Stream file, PreviewTiming span, int rate, CancellationToken token)
    {
        using var reader = new BinaryReader(file, Encoding.ASCII, true);
        string Tag() => Encoding.ASCII.GetString(reader.ReadBytes(4));
        var container = Tag();
        var big = container == "FORM";
        if (!big && container != "RIFF") return Array.Empty<float>();
        file.Position = 8;
        if (Tag() != (big ? "AIFF" : "WAVE")) return Array.Empty<float>();
        int Word() => big ? (reader.ReadByte() << 8) | reader.ReadByte() : reader.ReadUInt16();
        long Size() => big ? ((long)Word() << 16) | (uint)Word() : reader.ReadUInt32();
        int channels = 0, bits = 0;
        var floating = false;
        while (file.Position + 8 <= file.Length)
        {
            token.ThrowIfCancellationRequested();
            var tag = Tag();
            var length = Size();
            var end = file.Position + length;
            if (tag == (big ? "COMM" : "fmt "))
            {
                if (length < (big ? 18 : 16)) break;
                var code = big ? 1 : Word();
                if (code != 1 && code != 3) break;
                floating = code == 3;
                channels = Word();
                file.Position += big ? 4 : 10;
                bits = Word();
            }
            else if (tag == (big ? "SSND" : "data"))
            {
                if (channels < 1 || channels > 8 || bits is not (8 or 16 or 24 or 32) || (floating && bits != 32)) break;
                if (big)
                {
                    var pad = Size();
                    file.Position += pad + 4;
                }
                var width = bits / 8;
                var stride = width * channels;
                file.Position += (long)(span.Start * rate) * stride;
                var bytes = new byte[4096 * stride];
                return PreviewEnvelope.Build(rate, channels, span.Length, (data, offset, count) =>
                {
                    var n = (int)Math.Min(count * width, Math.Min(end, file.Length) - file.Position);
                    if (n <= 0) return 0;
                    n = file.Read(bytes, 0, n) / stride * channels;
                    for (var i = 0; i < n; i++)
                    {
                        int p = width * i;
                        if (floating) data[offset + i] = BitConverter.ToSingle(bytes, p);
                        else if (bits == 8 && !big) data[offset + i] = (bytes[p] - 128) / 128f;
                        else
                        {
                            int value = 0;
                            for (int j = 0; j < width; j++)
                                value = (value << 8) | bytes[p + (big ? j : width - j - 1)];
                            data[offset + i] = (value << (32 - bits)) / 2147483648f;
                        }
                    }
                    return n;
                }, token);
            }

            file.Position = end + (length & 1);
        }
        return Array.Empty<float>();
    }
}
