using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace RhythmHint.Core;

/// <summary>写入由 TufClient 的工作队列串行化，主线程只查内存。文件 I/O、批量淘汰和排序均不持读锁。</summary>
internal sealed class TufCache
{
    // 单客户端每秒至多查一首。即使全部命中，24 小时也只有 86400 首。
    private const int Limit = 98304;
    private const int MaxRows = Limit + 8192;
    private const int MaxBytes = 12 * 1024 * 1024;
    private readonly string _path;
    private readonly object _sync = new();
    private Dictionary<string, Entry> _items = new(StringComparer.Ordinal);
    private bool _loaded, _compact;
    private long _size, _expires = long.MaxValue, _sweepAfter;
    private DateTime _modified;
    private int _rows, _revision;
    internal int Revision => Volatile.Read(ref _revision);

    private readonly record struct Entry(DateTime Checked, TufRating? Rating)
    {
        public long Expires => Checked.Ticks + (Rating == null ? 6 : 24) * TimeSpan.TicksPerHour;
        public bool Valid(DateTime now) => Checked <= now && now.Ticks < Expires;
        // now 由取得文件锁前的调用者提供。等待期间另一个实例可能写入稍晚的结果，保留但不提前命中。
        public bool Retain(DateTime now) => Checked.Ticks <= now.Ticks + TimeSpan.TicksPerMinute && now.Ticks < Expires;
    }

    internal TufCache(string path) => _path = path;

    internal bool TryGet(string? key, DateTime now, out TufRating? rating)
    {
        lock (_sync)
        {
            if (key != null && _items.TryGetValue(key, out var hit) && hit.Valid(now))
            {
                rating = hit.Rating;
                return true;
            }
        }
        rating = null;
        return false;
    }

    // 同一曲库可能被两个实例写入。仅在工作线程上短暂独占，发现别的实例已写入时先读回再合并。
    private FileStream Enter()
    {
        var folder = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return new FileStream(_path + ".lock", FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    1, FileOptions.DeleteOnClose);
            }
            catch (IOException) when (attempt < 20) { Thread.Sleep(10); }
        }
    }

    internal void Load(DateTime now)
    {
        if (_loaded) return;
        try
        {
            using var guard = Enter();
            Synchronize(now);
        }
        catch (Exception ex) when (StorageError(ex))
        {
            // 只读目录仍能离线使用有效评级。
            try { Synchronize(now); }
            catch (Exception read) when (StorageError(read)) { }
        }
    }

    private static bool StorageError(Exception ex) => ex is IOException or UnauthorizedAccessException or ArgumentException;

    private void Synchronize(DateTime now)
    {
        var file = new FileInfo(_path);
        var size = file.Exists ? file.Length : 0;
        if (_loaded && size == _size && file.LastWriteTimeUtc == _modified) return;

        var loaded = new Dictionary<string, Entry>(StringComparer.Ordinal);
        var expires = long.MaxValue;
        var rows = 0;
        var compact = size > MaxBytes;
        if (!compact && size != 0)
        {
            foreach (var line in File.ReadLines(_path))
            {
                if (++rows > MaxRows) { compact = true; break; }
                if (line.Length > 100) { compact = true; continue; }
                var fields = line.Split('\t');
                if (fields.Length != 4 || fields[0].Length != 44 ||
                    !long.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) ||
                    ticks > DateTime.MaxValue.Ticks || !int.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out var id))
                {
                    compact = true;
                    continue;
                }
                var rating = TufRating.Parse(id, fields[3]);
                if (rating == null && !(id == 0 && fields[3] == "-")) { compact = true; continue; }
                var entry = new Entry(new DateTime(ticks, DateTimeKind.Utc), rating);
                // 同键靠后的一行有效。撤销记录的时间为 0，不能让它之前的评级重新生效。
                if (ticks == 0 || !entry.Retain(now))
                {
                    loaded.Remove(fields[0]);
                    compact = true;
                    continue;
                }
                loaded[fields[0]] = entry;
                expires = Math.Min(expires, entry.Expires);
            }
        }
        if (loaded.Count > Limit)
        {
            Trim(loaded);
            compact = true;
        }
        lock (_sync) _items = loaded;
        _size = size;
        _modified = file.LastWriteTimeUtc;
        _expires = expires;
        _rows = rows;
        _compact = compact;
        _loaded = true;
        Interlocked.Increment(ref _revision);
    }

    internal IGrouping<int, string>[] Verified(DateTime now)
    {
        // 调用者持有工作队列的门闩，其他线程只读，准备清单时不阻塞主线程查徽章。
        return _items.Where(e => e.Value.Rating != null && e.Value.Valid(now))
            .OrderByDescending(e => e.Value.Checked).GroupBy(e => e.Value.Rating!.LevelId, e => e.Key).ToArray();
    }

    // 批量接口只给编号与档位，不能证明公开谱仍是原版本。每批只访问这些编号对应的键。
    internal void RejectChanged(IGrouping<int, string>[] batch, IReadOnlyDictionary<int, string?> current,
        DateTime started, DateTime now)
    {
        List<string>? changed = null;
        foreach (var group in batch)
        {
            foreach (var key in group)
            {
                if (!_items.TryGetValue(key, out var e) || e.Checked > started || e.Rating is not { } known ||
                    known.LevelId != group.Key || current[group.Key] == known.Code) continue;
                (changed ??= new List<string>()).Add(key);
            }
        }
        if (changed == null) return;
        Update(now, () =>
        {
            // 重新读盘后可能已有另一实例完成了这首的逐砖核对。
            changed.RemoveAll(key => !_items.TryGetValue(key, out var e) || e.Checked > started ||
                e.Rating is not { } known || !current.TryGetValue(known.LevelId, out var code) || code == known.Code);
            foreach (var key in changed) lock (_sync) _items.Remove(key);
            return changed.Select(key => Row(key, default));
        });
    }

    internal void Store(string key, TufRating? rating, DateTime now) => Update(now, () =>
    {
        var entry = new Entry(now, rating);
        lock (_sync) _items[key] = entry;
        _expires = Math.Min(_expires, entry.Expires);
        return new[] { Row(key, entry) };
    });

    private static string Row(string key, Entry entry) =>
        string.Join("\t", key, entry.Checked.Ticks.ToString(CultureInfo.InvariantCulture),
            (entry.Rating?.LevelId ?? 0).ToString(CultureInfo.InvariantCulture), entry.Rating?.Code ?? "-");

    private void Update(DateTime now, Func<IEnumerable<string>> apply)
    {
        FileStream? guard = null;
        try
        {
            try
            {
                guard = Enter();
                Synchronize(now);
            }
            catch (Exception ex) when (StorageError(ex))
            {
                guard?.Dispose();
                guard = null;
            }
            var delta = apply().ToArray();
            Interlocked.Increment(ref _revision);
            if ((_compact && guard != null) || _items.Count > Limit || _rows + delta.Length > MaxRows ||
                (_expires <= now.Ticks && _sweepAfter <= now.Ticks))
            {
                Compact(now, guard != null);
            }
            else if (guard != null)
            {
                // 保持旧版四列 TSV。预留整行后一次写入，意外中断时残缺行的尾部含 NUL，无法被解析成较低的评级。
                var bytes = Encoding.UTF8.GetBytes((_size == 0 ? "" : "\n") + string.Join("\n", delta));
                using var stream = new FileStream(_path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
                var offset = 0;
                if (stream.Length > 0)
                {
                    stream.Position = stream.Length - 1;
                    if (stream.ReadByte() == '\n') offset = 1;
                }
                stream.SetLength(stream.Position + bytes.Length - offset);
                stream.Write(bytes, offset, bytes.Length - offset);
                _rows += delta.Length;
            }
            if (guard == null) { _compact = true; return; }
            var file = new FileInfo(_path);
            _size = file.Length;
            _modified = file.LastWriteTimeUtc;
        }
        catch (Exception ex) when (StorageError(ex)) { _compact = true; }
        finally { guard?.Dispose(); }
    }

    private static void Trim(Dictionary<string, Entry> items)
    {
        // 极端导入或多实例并发达到上限时留出一批空位，避免此后每次写入都全表排序。
        foreach (var key in items.OrderBy(e => e.Value.Checked).Take(items.Count - Limit + 1024).Select(e => e.Key).ToArray())
            items.Remove(key);
    }

    private void Compact(DateTime now, bool persist)
    {
        var live = new Dictionary<string, Entry>(_items.Count, StringComparer.Ordinal);
        _expires = long.MaxValue;
        foreach (var pair in _items)
        {
            if (!pair.Value.Retain(now)) continue;
            live.Add(pair.Key, pair.Value);
            _expires = Math.Min(_expires, pair.Value.Expires);
        }
        if (live.Count > Limit) Trim(live);
        lock (_sync) _items = live;
        _sweepAfter = now.Ticks + 15 * TimeSpan.TicksPerMinute;
        if (!persist) return;
        AtomicFile.WriteAllLines(_path, live.Select(pair => Row(pair.Key, pair.Value)));
        _rows = live.Count;
        _compact = false;
    }
}
