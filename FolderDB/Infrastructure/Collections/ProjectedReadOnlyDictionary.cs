using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;

namespace FolderDB.Infrastructure.Collections;

internal class ProjectedReadOnlyDictionary<TKey, TSourceValue, TTargetValue>(
    IReadOnlyDictionary<TKey, TSourceValue> source,
    Func<TSourceValue, TTargetValue> selector)
    : IReadOnlyDictionary<TKey, TTargetValue>
{
    public int Count => source.Count;
    public IEnumerable<TKey> Keys => source.Keys;
    public IEnumerable<TTargetValue> Values => source.Values.Select(selector);
    public TTargetValue this[TKey key] => selector(source[key]);

    public bool ContainsKey(TKey key)
    {
        return source.ContainsKey(key);
    }

    public bool TryGetValue(TKey key, [MaybeNullWhen(false)] out TTargetValue value)
    {
        if (source.TryGetValue(key, out var sourceValue))
        {
            value = selector(sourceValue);
            return true;
        }

        value = default;
        return false;
    }

    public IEnumerator<KeyValuePair<TKey, TTargetValue>> GetEnumerator()
    {
        foreach (var (key, value) in source)
        {
            yield return new KeyValuePair<TKey, TTargetValue>(key, selector(value));
        }
    }

    IEnumerator IEnumerable.GetEnumerator()
    {
        return GetEnumerator();
    }
}
