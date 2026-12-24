namespace ESP32CubeMX.Core;

/// <summary>Small thread-safe LRU for immutable static database records; eviction never changes
/// a reference already handed to an open workspace. Factories execute outside the lock so
/// slow XML parsing cannot block unrelated cache hits.</summary>
internal sealed class BoundedCache<TKey,TValue> where TKey:notnull
{
    private readonly int limit;
    private readonly Dictionary<TKey,(TValue Value,LinkedListNode<TKey> Node)> items;
    private readonly LinkedList<TKey> recent=new();
    private readonly object sync=new();
    internal BoundedCache(int limit,IEqualityComparer<TKey>? comparer=null)
    {
        if(limit<=0)throw new ArgumentOutOfRangeException(nameof(limit));
        this.limit=limit;items=new(comparer);
    }
    internal int Count {get{lock(sync)return items.Count;}}
    internal int Limit=>limit;
    internal TValue GetOrAdd(TKey key,Func<TKey,TValue> factory)
    {
        lock(sync)if(items.TryGetValue(key,out var known))
        {recent.Remove(known.Node);recent.AddFirst(known.Node);return known.Value;}
        TValue candidate=factory(key);
        lock(sync)
        {
            if(items.TryGetValue(key,out var raced)){recent.Remove(raced.Node);recent.AddFirst(raced.Node);return raced.Value;}
            var node=recent.AddFirst(key);items[key]=(candidate,node);
            if(items.Count>limit&&recent.Last is {} old){items.Remove(old.Value);recent.RemoveLast();}
            return candidate;
        }
    }
}
