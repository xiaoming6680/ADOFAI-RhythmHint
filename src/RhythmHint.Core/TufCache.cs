using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace RhythmHint.Core;

/// <summary>单个 TufClient 在工作线程串行读写。只持久化已核验的评级，查询时不持有磁盘锁。</summary>
internal sealed class TufCache
{
    private const int Limit = 2048;
    private readonly string _path;
    private readonly Dictionary<string, Entry> _items = new(StringComparer.Ordinal);
    private bool _loaded;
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
            if (!file.Exists || file.Length > 512 * 1024) return;
            foreach (var line in File.ReadLines(_path).Take(Limit))
            {
                var fields = line.Split('\t');
                if (fields.Length != 4 || fields[0].Length != 44 ||
                    !long.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) ||
                    ticks < 0 || ticks > now.Ticks || !int.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out var id) ||
                    TufRating.Parse(id, fields[3]) is not { } rating) continue;
                var entry = new Entry(new DateTime(ticks, DateTimeKind.Utc), rating);
                if (entry.Valid(now)) lock (_items) _items[fields[0]] = entry;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
    }

    internal void Store(string key, TufRating? rating, DateTime now)
    {
        KeyValuePair<string, Entry>[] snapshot;
        lock (_items)
        {
            _items[key] = new Entry(now, rating);
            if (_items.Count > Limit) _items.Remove(_items.OrderBy(pair => pair.Value.Checked).First().Key);
            if (rating == null) return;
            snapshot = _items.ToArray();
        }
        try
        {
            var rows = snapshot.Where(pair => pair.Value.Valid(now) && pair.Value.Rating != null)
                .Select(pair => string.Join("\t", pair.Key, pair.Value.Checked.Ticks.ToString(CultureInfo.InvariantCulture),
                    pair.Value.Rating!.LevelId.ToString(CultureInfo.InvariantCulture), pair.Value.Rating.Code));
            var folder = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
            AtomicFile.WriteAllText(_path, string.Join("\n", rows));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
    }
}
