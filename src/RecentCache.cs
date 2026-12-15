using System.Diagnostics.CodeAnalysis;

namespace NaPovtore;

// UI thread only. Evict one cold item at a time instead of reloading
// the whole viewport when the artwork cache reaches its limit.
internal sealed class RecentCache<T>(int capacity) where T : class
{
    readonly LinkedList<string> order = new();
    readonly Dictionary<string, (T Item, LinkedListNode<string> Node)> entries = new();
    internal IEnumerable<T> Values => entries.Values.Select(x => x.Item);

    internal bool TryGetValue(string key, [NotNullWhen(true)] out T? value)
    {
        if (!entries.TryGetValue(key, out var found)) { value = null; return false; }
        order.Remove(found.Node);
        order.AddFirst(found.Node);
        value = found.Item;
        return true;
    }

    internal T this[string key]
    {
        set
        {
            Remove(key);
            entries.Add(key, (value, order.AddFirst(key)));
            Trim(capacity);
        }
    }

    internal void Trim(int limit)
    {
        while (order.Count>limit && order.Last!=null) Remove(order.Last.Value);
    }

    internal void Remove(string key)
    {
        if (entries.Remove(key, out var previous)) order.Remove(previous.Node);
    }

    internal void Clear()
    {
        entries.Clear();
        order.Clear();
    }
}
