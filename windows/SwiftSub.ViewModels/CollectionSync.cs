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
        keyComparer ??= EqualityComparer<TKey>.Default;

        var incomingKeys = new HashSet<TKey>(source.Count, keyComparer);
        for (int i = 0; i < source.Count; i++)
        {
            incomingKeys.Add(sourceKey(source[i]));
        }

        // Remove items no longer present (backwards to keep indices valid).
        for (int i = target.Count - 1; i >= 0; i--)
        {
            if (!incomingKeys.Contains(targetKey(target[i])))
            {
                target.RemoveAt(i);
            }
        }

        // Align order and update existing items in-place.
        for (int i = 0; i < source.Count; i++)
        {
            var src = source[i];
            var key = sourceKey(src);

            if (i < target.Count && keyComparer.Equals(targetKey(target[i]), key))
            {
                update(target[i], src);
                continue;
            }

            var existingIndex = -1;
            for (int j = i + 1; j < target.Count; j++)
            {
                if (keyComparer.Equals(targetKey(target[j]), key))
                {
                    existingIndex = j;
                    break;
                }
            }

            if (existingIndex >= 0)
            {
                target.Move(existingIndex, i);
                update(target[i], src);
            }
            else
            {
                target.Insert(i, create(src));
            }
        }

        while (target.Count > source.Count)
        {
            target.RemoveAt(target.Count - 1);
        }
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
        keyComparer ??= EqualityComparer<TKey>.Default;
        var itemComparer = EqualityComparer<T>.Default;

        if (target.Count == source.Count)
        {
            var allEqual = true;
            for (int i = 0; i < source.Count; i++)
            {
                if (!itemComparer.Equals(target[i], source[i]))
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

        var incomingKeys = new HashSet<TKey>(source.Count, keyComparer);
        for (int i = 0; i < source.Count; i++)
        {
            incomingKeys.Add(keySelector(source[i]));
        }

        for (int i = target.Count - 1; i >= 0; i--)
        {
            if (!incomingKeys.Contains(keySelector(target[i])))
            {
                target.RemoveAt(i);
            }
        }

        for (int i = 0; i < source.Count; i++)
        {
            var src = source[i];
            var key = keySelector(src);

            if (i < target.Count && keyComparer.Equals(keySelector(target[i]), key))
            {
                if (!itemComparer.Equals(target[i], src))
                {
                    target[i] = src;
                }

                continue;
            }

            var existingIndex = -1;
            for (int j = i + 1; j < target.Count; j++)
            {
                if (keyComparer.Equals(keySelector(target[j]), key))
                {
                    existingIndex = j;
                    break;
                }
            }

            if (existingIndex >= 0)
            {
                target.Move(existingIndex, i);
                if (!itemComparer.Equals(target[i], src))
                {
                    target[i] = src;
                }
            }
            else
            {
                target.Insert(i, src);
            }
        }

        while (target.Count > source.Count)
        {
            target.RemoveAt(target.Count - 1);
        }
    }

    /// <summary>
    /// Reconciles a positional sequence (e.g. strings or ordered rules) with minimal mutations.
    /// Returns immediately with zero notifications when sequence contents are identical.
    /// </summary>
    public static void ReconcileSequence<T>(
        ObservableCollection<T> target,
        IReadOnlyList<T> source)
    {
        var comparer = EqualityComparer<T>.Default;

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
}
