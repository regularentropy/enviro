using System.Diagnostics.CodeAnalysis;

namespace enviro.Services;

/// <summary>
/// A LIFO stack bounded at <see cref="Limit"/> entries: pushing past the limit drops the oldest
/// entry, so a long session cannot grow the stack without bound. A stack has no random access, so
/// trimming the bottom rebuilds it (<see cref="Stack{T}.ToArray"/> copies newest first).
/// </summary>
/// <typeparam name="T">The entry type.</typeparam>
internal sealed class BoundedStack<T>
{
    /// <summary>
    /// How many entries the stack keeps; the oldest is dropped beyond it.
    /// </summary>
    public const int Limit = 100;

    private readonly Stack<T> _items = [];

    /// <summary>
    /// How many entries the stack holds.
    /// </summary>
    public int Count => _items.Count;

    /// <summary>
    /// Pushes one entry, dropping the oldest when the stack grew past <see cref="Limit"/>.
    /// </summary>
    /// <param name="item">The entry to push.</param>
    public void Push(T item)
    {
        _items.Push(item);

        if (_items.Count > Limit)
            TrimOldest();
    }

    /// <summary>
    /// Removes and returns the newest entry.
    /// </summary>
    /// <returns>The newest entry.</returns>
    public T Pop() => _items.Pop();

    /// <summary>
    /// Tries to remove and return the newest entry.
    /// </summary>
    /// <param name="item">The newest entry, when one was popped.</param>
    /// <returns>True when an entry was popped.</returns>
    public bool TryPop([MaybeNullWhen(false)] out T item) => _items.TryPop(out item);

    /// <summary>
    /// Drops every entry.
    /// </summary>
    public void Clear() => _items.Clear();

    /// <summary>
    /// Drops the oldest entry of an over-limit stack. A stack has no random access, so trimming
    /// the bottom rebuilds it; <see cref="Stack{T}.ToArray"/> copies newest first.
    /// </summary>
    private void TrimOldest()
    {
        var entries = _items.ToArray();
        _items.Clear();

        for (var i = entries.Length - 2; i >= 0; i--)
            _items.Push(entries[i]);
    }
}
