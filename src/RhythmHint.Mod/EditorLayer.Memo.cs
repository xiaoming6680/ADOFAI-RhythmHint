using System.Collections.Generic;
using RhythmHint.Core;

namespace RhythmHint;

/// <summary>
/// 待检查列表、修改统计、对照列表按文档缓存。编辑、撤销、重做、确认都会改变
/// <see cref="EditDocument.NoteRevision"/>，即使撤销栈已满或同一帧内连续操作也能更新。
/// <see cref="EditSession.Touched"/> 另记录作者等信息的修改时间。
/// </summary>
internal sealed partial class EditorLayer
{
    private (EditDocument? Doc, int Revision, float Changed) _memoKey;
    private IReadOnlyList<int> _memoReviews = new List<int>();
    private EditStats _memoStats;
    private readonly List<double> _changedTimes = new();
    private readonly List<string> _memoRefs = new();

    private void Memo(EditSession s)
    {
        var tab = s.Tab;
        var key = (tab.Doc, tab.Doc.NoteRevision, tab.ChangedAt);
        if (key == _memoKey)
        {
            return;
        }

        _memoKey = key;
        _memoReviews = tab.Doc.ReviewList();
        _memoStats = tab.Doc.Stats();
        _changedMarks.Invalidate();
        _changedTimes.Clear();
        if (_memoStats.Changed > 0)
        {
            foreach (var note in tab.Doc.Notes)
            {
                if (note.Changed) _changedTimes.Add(note.HintTime);
            }
        }
        _memoRefs.Clear();
        _memoRefs.AddRange(tab.Doc.References.Keys);
    }

    /// <summary>待检查的音符（见 <see cref="EditDocument.ReviewList"/>），文档变了才重算。</summary>
    private IReadOnlyList<int> Reviews(EditSession s)
    {
        Memo(s);
        return _memoReviews;
    }

    /// <summary>修改统计（见 <see cref="EditDocument.Stats"/>），文档变了才重算。</summary>
    private EditStats StatsOf(EditSession s)
    {
        Memo(s);
        return _memoStats;
    }

    /// <summary>这一份文档的对照列（名字），文档变了才重取。</summary>
    private IReadOnlyList<string> RefKeys(EditSession s)
    {
        Memo(s);
        return _memoRefs;
    }
}
