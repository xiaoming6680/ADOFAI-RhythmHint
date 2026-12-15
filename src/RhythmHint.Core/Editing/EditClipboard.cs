using System;
using System.Collections.Generic;
using System.Linq;

namespace RhythmHint.Core;

public enum PasteError { None, Chart, Selection, Group, Lane }

/// <summary>只复制指法。按首末砖对齐时保留不连续的选区，按目标段粘贴时保留目标的时间和长按。</summary>
public sealed class EditClipboard
{
    private readonly string _signature;
    private readonly int _keys;
    private readonly (int Tile, int Last, LanePress[] Lanes)[] _rows;

    public EditClipboard(EditDocument doc, IEnumerable<EditNote> notes)
    {
        _signature = doc.Signature;
        _keys = doc.Keys;
        _rows = notes.OrderBy(n => n.Id).Select(n => (n.Tile, n.LastTile, n.Lanes.ToArray())).ToArray();
    }

    public int Count => _rows.Length;

    public bool Matches(EditDocument doc) => _signature == doc.Signature;

    public PasteError Plan(EditDocument doc, IEnumerable<int> selection, out int[] ids, out EditChange? change)
    {
        change = null;
        ids = selection.OrderBy(i => i).ToArray();
        if (!Matches(doc)) return PasteError.Chart;
        if (Count == 0) return PasteError.Selection;
        if (ids.Length == 0)
        {
            ids = new int[Count];
            var k = 0;
            for (var i = 0; i < Count; i++)
            {
                var row = _rows[i];
                while (k < doc.Notes.Count && doc.Notes[k].Tile < row.Tile) k++;
                if (k == doc.Notes.Count || doc.Notes[k].Tile != row.Tile || doc.Notes[k].LastTile != row.Last)
                    return PasteError.Group;
                ids[i] = k++;
            }
        }
        else if (ids.Length == 1 && Count > 1)
        {
            if (ids[0] < 0 || ids[0] > doc.Notes.Count - Count) return PasteError.Selection;
            ids = Enumerable.Range(ids[0], Count).ToArray();
        }

        if (ids.Length != Count || ids[0] < 0 || ids[Count - 1] >= doc.Notes.Count) return PasteError.Selection;
        var result = new EditChange();
        var from = KeyLayout.Of(_keys);
        var to = KeyLayout.Of(doc.Keys);
        for (var i = 0; i < Count; i++)
        {
            var note = doc.Notes[ids[i]];
            var lanes = _rows[i].Lanes;
            if (note.Lanes.Count != lanes.Length) return PasteError.Group;
            var mapped = lanes.Select(p => new LanePress(to.FromLayout(from, p.Lane), p.Hold)).ToArray();
            var next = EditOps.WithHolds(doc, note, mapped);
            if (next == null) return PasteError.Lane;
            if (!LanePresses.Same(note.Lanes, next)) result.Add(note.Id, next);
        }

        change = result;
        return PasteError.None;
    }
}
