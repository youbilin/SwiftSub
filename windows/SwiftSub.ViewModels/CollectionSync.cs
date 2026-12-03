using System.Collections.ObjectModel;

namespace SwiftSub.ViewModels;

/// <summary>
/// In-place <see cref="ObservableCollection{T}"/> reconciliation helpers that preserve
/// UI container identity, scroll position, and focus by avoiding destructive <c>Clear()</c> calls.
/// </summary>
public static class CollectionSync
{
    /// <summary>
    /// Reconciles an observable collection of mutable ViewModel items against a new snapshot
    /// keyed by <typeparamref name="TKey"/>, updating existing items in-place without recreating containers.
    /// </summary>
    public static void ReconcileViewModels<TItem, TSource, TKey>(
        ObservableCollection<TItem> target,
        IReadOnlyList<TSource> source,
        Func<TItem, TKey> targetKey,
        Func<TSource, TKey> sourceKey,
        Func<TSource, TItem> create,
        Action<TItem, TSource> update,
        IEqualityComparer<TKey>? keyComparer = null)
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(targetKey);
        ArgumentNullException.ThrowIfNull(sourceKey);
        ArgumentNullException.ThrowIfNull(create);
        ArgumentNullException.ThrowIfNull(update);

        ReconcileCore(
            target,
            source,
            targetKey,
            sourceKey,
            create,
            (list, index, src) => update(list[index], src),
            keyComparer ?? EqualityComparer<TKey>.Default);
    }

    /// <summary>
    /// Reconciles an observable collection of immutable record/value items by key,
    /// replacing only items whose value actually changed.
    /// </summary>
    public static void ReconcileByKey<T, TKey>(
        ObservableCollection<T> target,
        IReadOnlyList<T> source,
        Func<T, TKey> keySelector,
        IEqualityComparer<TKey>? keyComparer = null)
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(keySelector);

        var itemComparer = EqualityComparer<T>.Default;
        ReconcileCore(
            target,
            source,
            keySelector,
            keySelector,
            static src => src,
            (list, index, src) =>
            {
                if (!itemComparer.Equals(list[index], src))
                {
                    list[index] = src;
                }
            },
            keyComparer ?? EqualityComparer<TKey>.Default);
    }

    /// <summary>
    /// Reconciles a positional sequence (e.g. strings or ordered rules) with minimal mutations.
    /// Returns immediately with zero notifications when sequence contents are identical.
    /// </summary>
    public static void ReconcileSequence<T>(
        ObservableCollection<T> target,
        IReadOnlyList<T> source)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(source);

        var comparer = EqualityComparer<T>.Default;

        if (source.Count == 0)
        {
            if (target.Count > 0)
            {
                target.Clear();
            }

            return;
        }

        if (target.Count == source.Count)
        {
            var allEqual = true;
            for (int i = 0; i < source.Count; i++)
            {
                if (!comparer.Equals(target[i], source[i]))
                {
                    allEqual = false;
                    break;
                }
            }

            if (allEqual)
            {
                return;
            }
        }

        var shared = Math.Min(target.Count, source.Count);
        for (int i = 0; i < shared; i++)
        {
            if (!comparer.Equals(target[i], source[i]))
            {
                target[i] = source[i];
            }
        }

        for (int i = target.Count - 1; i >= source.Count; i--)
        {
            target.RemoveAt(i);
        }

        for (int i = shared; i < source.Count; i++)
        {
            target.Add(source[i]);
        }
    }

    private static void ReconcileCore<TItem, TSource, TKey>(
        ObservableCollection<TItem> target,
        IReadOnlyList<TSource> source,
        Func<TItem, TKey> targetKey,
        Func<TSource, TKey> sourceKey,
        Func<TSource, TItem> create,
        Action<ObservableCollection<TItem>, int, TSource> updateAt,
        IEqualityComparer<TKey> keyComparer)
        where TKey : notnull
    {
        if (source.Count == 0)
        {
            if (target.Count > 0)
            {
                target.Clear();
            }

            return;
        }

        if (target.Count == 0)
        {
            for (int i = 0; i < source.Count; i++)
            {
                target.Add(create(source[i]));
            }

            return;
        }

        // Fast path 1: identical length and key order -> zero structural mutations, O(N) in-place update.
        if (target.Count == source.Count)
        {
            var sameOrder = true;
            for (int i = 0; i < source.Count; i++)
            {
                if (!keyComparer.Equals(targetKey(target[i]), sourceKey(source[i])))
                {
                    sameOrder = false;
                    break;
                }
            }

            if (sameOrder)
            {
                for (int i = 0; i < source.Count; i++)
                {
                    updateAt(target, i, source[i]);
                }

                return;
            }
        }

        var sourceIndexByKey = new Dictionary<TKey, int>(source.Count, keyComparer);
        for (int i = 0; i < source.Count; i++)
        {
            sourceIndexByKey.TryAdd(sourceKey(source[i]), i);
        }

        // Remove items no longer present (backwards to keep indices valid).
        for (int i = target.Count - 1; i >= 0; i--)
        {
            if (!sourceIndexByKey.ContainsKey(targetKey(target[i])))
            {
                target.RemoveAt(i);
            }
        }

        if (target.Count == 0)
        {
            for (int i = 0; i < source.Count; i++)
            {
                target.Add(create(source[i]));
            }

            return;
        }

        // Fast path 2: surviving target items are already in strictly increasing source order
        // (covers clearing/narrowing search filters and insertions without reorders).
        // Zero dictionary updates needed -> strictly O(N) alignment!
        var survivingInOrder = true;
        var prevSourceIdx = -1;
        for (int i = 0; i < target.Count; i++)
        {
            var srcIdx = sourceIndexByKey[targetKey(target[i])];
            if (srcIdx <= prevSourceIdx)
            {
                survivingInOrder = false;
                break;
            }

            prevSourceIdx = srcIdx;
        }

        if (survivingInOrder)
        {
            for (int i = 0; i < source.Count; i++)
            {
                var src = source[i];
                if (i < target.Count && keyComparer.Equals(targetKey(target[i]), sourceKey(src)))
                {
                    updateAt(target, i, src);
                }
                else
                {
                    target.Insert(i, create(src));
                }
            }

            return;
        }

        // General path: surviving items were reordered. Build O(1) lookup of surviving items by key.
        var indexByKey = new Dictionary<TKey, int>(target.Count, keyComparer);
        for (int i = 0; i < target.Count; i++)
        {
            indexByKey[targetKey(target[i])] = i;
        }

        for (int i = 0; i < source.Count; i++)
        {
            var src = source[i];
            var key = sourceKey(src);

            if (i < target.Count && keyComparer.Equals(targetKey(target[i]), key))
            {
                updateAt(target, i, src);
                continue;
            }

            if (indexByKey.TryGetValue(key, out var existingIndex) && existingIndex > i)
            {
                target.Move(existingIndex, i);
                for (int k = i; k <= existingIndex; k++)
                {
                    indexByKey[targetKey(target[k])] = k;
                }

                updateAt(target, i, src);
            }
            else
            {
                target.Insert(i, create(src));
                for (int k = i; k < target.Count; k++)
                {
                    indexByKey[targetKey(target[k])] = k;
                }
            }
        }

        while (target.Count > source.Count)
        {
            target.RemoveAt(target.Count - 1);
        }
    }
}
