using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using RhythmHint.Core;
using UnityEngine;

namespace RhythmHint;

/// <summary>
/// 帧记录（临时，只在测试版里开）。2026-12-09 用户：画面特效多、出现新特效时左边面板会卡一下，游戏画面不卡。
/// 关卡里打的时候每帧记一行：出帧间隔、游戏的歌曲进度、面板用的时间、对齐屏幕刷新等了多久、画面板花了多久、
/// 垃圾回收次数、Mod 这一帧分配了多少内存、整个托管堆多大、星球在屏幕上的位置；离开打歌状态（暂停、死亡、通关、打开设置窗口、退出）时写成
/// 文档\RhythmHint\FrameLogs\ 下的 CSV，对比星球和音符每帧各走了多少。查清原因后整个删掉。
/// </summary>
internal static class FrameLog
{
    internal static string Folder =>
#if RHYTHMHINT_DEV
        AutoShot.FrameOutput ??
#endif
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "RhythmHint", "FrameLogs");

    private const int Capacity = 1 << 16; // 约 3 分钟（360 FPS）
    private const int MinRows = 120;

    private struct Row
    {
        public int Frame;
        public double Real, Dt, Song, Smooth, Now, Wait, Cost, Draw, ModAlloc, Heap;
        public int Gc;
        public float PlanetX, PlanetY;
        public bool Pacing;
    }

    private static Row[]? _rows;  // 正在记的这一份：第一次记时才建（正式版不占这几 MB）
    private static Row[]? _spare; // 后台写完还回来的那一份，下次接着用
    private static int _count;
    private static bool? _enabled;
    private static bool _noPlanet;
    private static long _drawStart, _drawHeap, _updateHeap;

    // 逐帧读堆、记录星球位置和写 CSV 都会影响测量。仅显式诊断时启用。
    public static bool Enabled => _enabled ??= ModUpdate.IsTestBuild(Main.Mod.Info.Version)
        && !Main.Mod.Info.Version.EndsWith("-local", StringComparison.Ordinal)
        && Array.IndexOf(Environment.GetCommandLineArgs(), "-rhythmhint-framelog") >= 0;

    private static int _slowLogs;

    /// <summary>计时起点（配合 <see cref="Slow"/>）；不记时返回 0。</summary>
    public static long Start() => Enabled ? Stopwatch.GetTimestamp() : 0;

    /// <summary>
    /// 某一段用了 50 毫秒以上就记一行日志（最多 200 行）。2026-12-09 第一次进关卡卡了 3.6 秒，画面板只占 1.5 秒，
    /// 剩下的不知道落在哪：Mod 的每个 Update、OnGUI 都包一层，下次卡住时看日志就知道是不是 Mod、是哪一段。
    /// </summary>
    public static void Slow(string what, long started)
    {
        if (started == 0 || _slowLogs >= 200)
        {
            return;
        }

        var ms = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
        if (ms >= 50)
        {
            _slowLogs++;
            Main.Mod.Logger.Log($"帧记录：{what} 用了 {ms:F0} 毫秒（第 {Time.frameCount} 帧）");
        }
    }

    /// <summary>Overlay.Update 一开始调用：记下托管堆大小，Step 时算出 Mod 这一帧在 Update 里分配了多少。</summary>
    public static void BeginUpdate()
    {
        if (Enabled)
        {
            _updateHeap = GC.GetTotalMemory(false);
        }
    }

    /// <summary>两次读堆之间分配了多少字节；中间发生过垃圾回收（堆变小）时算不出，记成 NaN。</summary>
    private static double Allocated(long before)
    {
        var after = GC.GetTotalMemory(false);
        return after >= before ? after - before : double.NaN;
    }

    /// <summary>每帧在 Overlay.Update 里调用：打歌时记一行，不打了就把记下的写出去。</summary>
    public static void Step(bool playing, scrController? controller, double song, double smooth, double now)
    {
        if (!Enabled)
        {
            return;
        }

        if (!playing || controller == null)
        {
            Flush(sync: false);
            return;
        }

        if (_count >= Capacity)
        {
            Flush(sync: false);
        }

        _rows ??= Interlocked.Exchange(ref _spare, null) ?? new Row[Capacity];
        var modAlloc = Allocated(_updateHeap);
        var planet = _noPlanet ? new Vector2(float.NaN, float.NaN) : Planet(controller);
        _rows[_count++] = new Row
        {
            Frame = Time.frameCount,
            Real = Time.unscaledTimeAsDouble,
            Dt = Time.unscaledDeltaTime,
            Song = song,
            Smooth = smooth,
            Now = now,
            Wait = NativePacing.LastWait,
            Cost = NativePacing.DrawCostEstimate,
            Pacing = NativePacing.Period > 0,
            Gc = GC.CollectionCount(0),
            ModAlloc = modAlloc,
            Heap = GC.GetTotalMemory(false),
            PlanetX = planet.x,
            PlanetY = planet.y,
        };
    }

    public static void BeginDraw()
    {
        if (Enabled)
        {
            _drawHeap = GC.GetTotalMemory(false);
            _drawStart = Stopwatch.GetTimestamp();
        }
    }

    /// <summary>OnGUI 画完面板时调用：同一帧 Update 里记的那一行补上画面板花的时间。</summary>
    public static void EndDraw()
    {
        if (!Enabled || _count == 0 || _rows![_count - 1].Frame != Time.frameCount)
        {
            return;
        }

        ref var row = ref _rows[_count - 1];
        row.Draw = (Stopwatch.GetTimestamp() - _drawStart) * 1000.0 / Stopwatch.Frequency;
        row.ModAlloc += Allocated(_drawHeap); // 有一边算不出就整格 NaN
    }

    /// <summary>
    /// 写出记下的帧。平时把这一份交给后台队列，拼 CSV、写文件都在后台做，记录换另一份接着记
    /// （2026-12-13：原来在主线程上拼几万行，打完歌那一帧卡 90–300 毫秒）；退出游戏时同步写。
    /// </summary>
    public static void Flush(bool sync)
    {
        if (_count < MinRows)
        {
            _count = 0;
            return;
        }

        var rows = _rows!;
        var count = _count;
        _count = 0;
        var folder = Folder;
        var path = Path.Combine(folder, DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".csv");
        if (sync)
        {
            Write(rows, count, folder, path);
            return;
        }

        _rows = null; // 下一帧换一份（后台写完的那份，或者新建）
        BackgroundWork.Run(() =>
        {
            Write(rows, count, folder, path);
            Interlocked.Exchange(ref _spare, rows);
        });
    }

    private static void Write(Row[] rows, int count, string folder, string path)
    {
        try
        {
            Directory.CreateDirectory(folder);
            using (var writer = new StreamWriter(path, false, new UTF8Encoding(false), 1 << 16))
            {
                writer.WriteLine("frame,real,dt_ms,song,smooth,now,wait_ms,cost_ms,pacing,draw_ms,gc0,mod_alloc_kb,heap_kb,planet_x,planet_y");
                for (var i = 0; i < count; i++)
                {
                    var r = rows[i];
                    writer.Write(r.Frame.ToString(CultureInfo.InvariantCulture));
                    Cell(writer, F(r.Real, 6));
                    Cell(writer, F(r.Dt * 1000, 3));
                    Cell(writer, F(r.Song, 6));
                    Cell(writer, F(r.Smooth, 6));
                    Cell(writer, F(r.Now, 6));
                    Cell(writer, F(r.Wait * 1000, 3));
                    Cell(writer, F(r.Cost * 1000, 3));
                    Cell(writer, r.Pacing ? "1" : "0");
                    Cell(writer, F(r.Draw, 3));
                    Cell(writer, r.Gc.ToString(CultureInfo.InvariantCulture));
                    Cell(writer, F(r.ModAlloc / 1024, 2));
                    Cell(writer, F(r.Heap / 1024, 0));
                    Cell(writer, F(r.PlanetX, 2));
                    Cell(writer, F(r.PlanetY, 2));
                    writer.WriteLine();
                }
            }

            BackgroundWork.Log($"帧记录：{count} 帧写到 {path}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            BackgroundWork.Warn($"帧记录：写不了 {path}（{ex.Message}）");
        }
    }

    private static void Cell(StreamWriter writer, string text)
    {
        writer.Write(',');
        writer.Write(text);
    }

    private static string F(double v, int digits) =>
        double.IsNaN(v) ? string.Empty : v.ToString("F" + digits.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

    /// <summary>星球在屏幕上的位置（像素，原点左下角）。读不到（旧版游戏、没有主摄像机）时这次运行不再读。</summary>
    private static Vector2 Planet(scrController controller)
    {
        try
        {
            return PlanetOnScreen(controller);
        }
        catch (Exception ex) when (ex is MissingMemberException or TypeLoadException or NullReferenceException)
        {
            _noPlanet = true;
            Main.Mod.Logger.Warning($"帧记录：读不到星球位置（{ex.Message}），之后只记时间");
            return new Vector2(float.NaN, float.NaN);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Vector2 PlanetOnScreen(scrController controller)
    {
        var camera = Camera.main;
        var planet = controller.chosenPlanet;
        if (camera == null || planet == null)
        {
            return new Vector2(float.NaN, float.NaN);
        }

        var p = camera.WorldToScreenPoint(planet.transform.position);
        return new Vector2(p.x, p.y);
    }
}
