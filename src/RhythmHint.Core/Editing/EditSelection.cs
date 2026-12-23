using System;
using System.Collections;
using System.Collections.Generic;

namespace RhythmHint.Core;

/// <summary>用同一份按时间排列的选区绘制检查器和时间轴。选中的音符、这些音符的键位分别更新。</summary>
public sealed class EditSelection : IReadOnlyCollection<int>
{
    private readonly EditDocument _doc;
    private readonly SortedSet<int> _ids = new();
    private IReadOnlyList<EditNote>? _notes;
    private int _revision = -1;
    private EditSelectionStats _stats;

    public EditSelection(EditDocument doc) => _doc = doc;

    public int Count => _ids.Count;
    public int Min => _ids.Min;
    public int Max => _ids.Max;
    public bool Contains(int id) => _ids.Contains(id);
    public SortedSet<int>.Enumerator GetEnumerator() => _ids.GetEnumerator();
    IEnumerator<int> IEnumerable<int>.GetEnumerator() => GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public void Add(int id)
    {
        if ((uint)id >= (uint)_doc.Notes.Count) throw new ArgumentOutOfRangeException(nameof(id));
        if (_ids.Add(id)) _notes = null;
    }

    public bool Remove(int id)
    {
        if (!_ids.Remove(id)) return false;
        _notes = null;
        return true;
    }

    public void Clear()
    {
        _ids.Clear();
        _notes = null;
    }

    public IReadOnlyList<EditNote> Notes
    {
        get
        {
            if (_notes != null) return _notes;
            _revision = -1;
            if (Count == 0) return _notes = Array.Empty<EditNote>();
            if (Count == _doc.Notes.Count) return _notes = _doc.Notes;
            var notes = new EditNote[Count];
            var i = 0;
            foreach (var id in _ids) notes[i++] = _doc.Notes[id];
            return _notes = notes;
        }
    }

    public EditSelectionStats Stats
    {
        get
        {
            var notes = Notes;
            if (_revision == _doc.NoteRevision) return _stats;
            int mask = 0, chords = 0;
            bool sameWidth = true, review = false;
            for (var i = 0; i < notes.Count; i++)
            {
                var note = notes[i];
                if (note.IsChord) chords++;
                if (note.Lanes.Count != notes[0].Lanes.Count) sameWidth = false;
                review |= note.NeedsReview;
                for (var j = 0; j < note.Lanes.Count; j++) mask |= 1 << note.Lanes[j].Lane;
            }
            _revision = _doc.NoteRevision;
            return _stats = new EditSelectionStats(mask, chords, sameWidth, review, EditMeter.Spacing(notes));
        }
    }
}

public readonly record struct EditSelectionStats(int Lanes, int Chords, bool SameWidth, bool NeedsReview,
    (bool Even, double Min, double Max, double Mean) Gaps);
