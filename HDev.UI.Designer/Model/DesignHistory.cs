namespace HDev.UI.Designer.Model;

/// <summary>
/// Annuler / rétablir par instantanés du texte XAML (même principe que GanttHistory) :
/// simple, et juste par construction quelle que soit la modification.
/// </summary>
public sealed class DesignHistory
{
    public const int Capacity = 100;

    private readonly LinkedList<string> _undo = new();
    private readonly Stack<string> _redo = new();

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    /// <summary>Enregistre l'état AVANT une modification. Efface la pile « rétablir ».</summary>
    public void Push(string snapshot)
    {
        if (_undo.Last?.Value == snapshot) return;
        _undo.AddLast(snapshot);
        if (_undo.Count > Capacity) _undo.RemoveFirst();
        _redo.Clear();
    }

    /// <summary>État à restaurer, ou null. <paramref name="current"/> part dans « rétablir ».</summary>
    public string? Undo(string current)
    {
        if (_undo.Last == null) return null;
        var previous = _undo.Last.Value;
        _undo.RemoveLast();
        _redo.Push(current);
        return previous;
    }

    public string? Redo(string current)
    {
        if (_redo.Count == 0) return null;
        _undo.AddLast(current);
        return _redo.Pop();
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
    }
}
