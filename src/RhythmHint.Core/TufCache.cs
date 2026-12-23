using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

namespace RhythmHint.Core;

/// <summary>在工作线程串行读写。主线程只看内存，磁盘写入期间也能读。</summary>
internal sealed class TufCache
{
    private const int Limit = 8192;
    private readonly string _path;
    private readonly Dictionary<string, Entry> _items = new(StringComparer.Ordinal);
    private bool _loaded;
    private int _revision;
    internal int Revision => Volatile.Read(ref _revision);
    private readonly record struct Entry(DateTime Checked, TufRating? Rating)
    {
        public bool Valid(DateTime now) => Checked <= now && (now - Checked).TotalHours < (Rating == null ? 6 : 24);
    }

    internal TufCache(string path) => _path = path;

    internal bool TryGet(string? key, DateTime now, out TufRating? rating)
    {
        lock (_items)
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

    internal void Load(DateTime now)
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            var file = new FileInfo(_path);
            if (!file.Exists || file.Length > 1024 * 1024) return;
            foreach (var line in File.ReadLines(_path).Take(Limit))
            {
                var fields = line.Split('\t');
                if (fields.Length != 4 || fields[0].Length != 44 ||
                    !long.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) ||
                    ticks < 0 || ticks > now.Ticks || !int.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out var id)) continue;
                var rating = TufRating.Parse(id, fields[3]);
                // 旧版会跳过编号 0。只缓存已查完的未命中，超时和接口异常另行重试。
                if (rating == null && !(id == 0 && fields[3] == "-")) continue;
                var entry = new Entry(new DateTime(ticks, DateTimeKind.Utc), rating);
                if (entry.Valid(now)) lock (_items) _items[fields[0]] = entry;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        finally { Interlocked.Increment(ref _revision); }
    }

    internal int[] VerifiedIds(DateTime now)
    {
        Entry[] snapshot;
        lock (_items) snapshot = _items.Values.ToArray();
        return snapshot.Where(e => e.Rating != null && e.Valid(now))
            .OrderByDescending(e => e.Checked).Select(e => e.Rating!.LevelId).Distinct().ToArray();
    }

    // 批量接口只有编号与档位，不能证明公开谱仍是原版本。变动或下架后先失效，等完整核对。
    internal void RejectChanged(IReadOnlyDictionary<int, string?> current, DateTime started, DateTime now)
    {
        lock (_items)
        {
            var changed = _items.Where(pair => pair.Value.Checked <= started && pair.Value.Rating is { } known &&
                current.TryGetValue(known.LevelId, out var code) && code != known.Code).Select(pair => pair.Key).ToArray();
            if (changed.Length == 0) return;
            foreach (var key in changed) _items.Remove(key);
        }
        Save(now);
    }

    internal void Store(string key, TufRating? rating, DateTime now)
    {
        lock (_items)
        {
            _items[key] = new Entry(now, rating);
            if (_items.Count > Limit)
            {
                // 满缓存时优先淘汰失效项。主线程也读这把锁，不在这里对上千项排序。
                var oldest = key;
                var time = DateTime.MaxValue;
                foreach (var pair in _items)
                {
                    if (!pair.Value.Valid(now)) { oldest = pair.Key; break; }
                    if (pair.Value.Checked >= time) continue;
                    time = pair.Value.Checked;
                    oldest = pair.Key;
                }
                _items.Remove(oldest);
            }
        }
        Save(now);
    }

    private void Save(DateTime now)
    {
        Interlocked.Increment(ref _revision);
        KeyValuePair<string, Entry>[] snapshot;
        lock (_items) snapshot = _items.ToArray();
        try
        {
            var rows = snapshot.Where(pair => pair.Value.Valid(now))
                .Select(pair => string.Join("\t", pair.Key, pair.Value.Checked.Ticks.ToString(CultureInfo.InvariantCulture),
                    (pair.Value.Rating?.LevelId ?? 0).ToString(CultureInfo.InvariantCulture), pair.Value.Rating?.Code ?? "-"));
            var folder = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
            AtomicFile.WriteAllText(_path, string.Join("\n", rows));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
    }
}
