using System.Collections.ObjectModel;

namespace LlmInspector.Core.Collections;

/// <summary>Reconcile small UI collections on their owning thread without Reset events.</summary>
public static class CollectionSync
{
    public static void ByIndex<T>(ObservableCollection<T> target, IReadOnlyList<T> incoming)
    {
        for (int i = 0; i < incoming.Count; i++)
        {
            if (i >= target.Count)
                target.Add(incoming[i]);
            else if (!EqualityComparer<T>.Default.Equals(target[i], incoming[i]))
                target[i] = incoming[i];
        }
        while (target.Count > incoming.Count)
            target.RemoveAt(target.Count - 1);
    }

    // Keep matching objects, move when necessary, and update properties in place.
    // A search is limited to the unmatched suffix, so even duplicate keys are
    // paired once each, in order. Intended for small lists (not huge tables).
    public static void ByKey<T, TKey>(ObservableCollection<T> target,
        IReadOnlyList<T> incoming, Func<T, TKey> key, Action<T, T> update)
    {
        var comparer = EqualityComparer<TKey>.Default;
        for (int i = 0; i < incoming.Count; i++)
        {
            T next = incoming[i];
            TKey nextKey = key(next);
            int match = i;
            while (match < target.Count && !comparer.Equals(key(target[match]), nextKey))
                match++;
            if (match == target.Count)
            {
                target.Insert(i, next);
            }
            else
            {
                if (match != i)
                    target.Move(match, i);
                update(target[i], next);
            }
        }
        while (target.Count > incoming.Count)
            target.RemoveAt(target.Count - 1);
    }
}
