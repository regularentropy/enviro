using System.Diagnostics.CodeAnalysis;

namespace enviro.Services;

internal sealed class BoundedStack<T>
{
    public const int Limit = 100;

    private readonly Stack<T> _items = [];

    public int Count => _items.Count;

    public void Push(T item)
    {
        _items.Push(item);

        if (_items.Count > Limit)
            TrimOldest();
    }

    public T Pop() => _items.Pop();

    public bool TryPop([MaybeNullWhen(false)] out T item) => _items.TryPop(out item);

    public void Clear() => _items.Clear();

    private void TrimOldest()
    {
        var entries = _items.ToArray();
        _items.Clear();

        for (var i = entries.Length - 2; i >= 0; i--)
            _items.Push(entries[i]);
    }
}
