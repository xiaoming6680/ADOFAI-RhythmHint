using System.Collections.Generic;
using RhythmHint.Core;

namespace RhythmHint;

/// <summary>
/// 界面每次画都要用、要扫一遍全部音符才算得出的东西（待检查列表、修改统计、对照列表）：文档变了才重算，其余时候直接用上次的
/// （2026-12-14 主会话审查：原来每个界面事件都整表扫一遍、新建列表）。文档变了的标志：换了文档、撤销栈换了一步、或者 <see cref="EditSession.Touched"/>
/// 记了新的修改时间（确认待检查、改作者这类不进撤销栈的修改也走它）。
/// </summary>
internal sealed partial class EditorLayer
{
    private (EditDocument? Doc, int Step, float Changed) _memoKey;
    private IReadOnlyList<int> _memoReviews = new List<int>();
    private EditStats _memoStats;
    private readonly List<double> _changedTimes = new();
    private readonly List<string> _memoRefs = new();

    private void Memo(EditSession s)
    {
        var tab = s.Tab;
        var key = (tab.Doc, tab.History.Current, tab.ChangedAt);
        if (key == _memoKey)
        {
            return;
        }

        _memoKey = key;
        _memoReviews = tab.Doc.ReviewList();
        _memoStats = tab.Doc.Stats();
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
