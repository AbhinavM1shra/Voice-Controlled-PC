using System.Collections.ObjectModel;

namespace Assistant.App.ViewModels;

/// <summary>A row for one thing of a list that can change while its page is open.</summary>
internal abstract class ItemRow<T>(T item) : Observable where T : notnull
{
    private T _item = item;

    public T Item
    {
        get => _item;
        set
        {
            // An empty name means: everything may be different.
            if (Set(ref _item, value)) Changed("");
        }
    }
}

internal static class ItemRows
{
    /// <summary>
    /// Makes the rows those of <paramref name="now"/>. A row whose thing is still there stays the same row, with the keyboard if
    /// it had it, so nothing jumps that has not changed.
    /// </summary>
    /// <param name="key">By what a thing is known when something about it changes.</param>
    public static void Follow<T, TRow>(this ObservableCollection<TRow> rows, IReadOnlyList<T> now, Func<T, string> key, Func<T, TRow> make)
        where T : notnull where TRow : ItemRow<T>
    {
        var keys = now.Select(key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var i = rows.Count - 1; i >= 0; i--)
            if (!keys.Contains(key(rows[i].Item))) rows.RemoveAt(i);
        for (var i = 0; i < now.Count; i++)
        {
            var at = i;
            while (at < rows.Count && !key(rows[at].Item).Equals(key(now[i]), StringComparison.OrdinalIgnoreCase)) at++;
            if (at == rows.Count)
            {
                rows.Insert(i, make(now[i]));
                continue;
            }
            if (at != i) rows.Move(at, i);
            rows[i].Item = now[i];
        }
        while (rows.Count > now.Count) rows.RemoveAt(rows.Count - 1); // the same thing twice
    }
}
