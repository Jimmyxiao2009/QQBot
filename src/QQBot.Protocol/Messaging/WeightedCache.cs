using System.Collections.Generic;

namespace QQBot.Protocol.Messaging
{
    // Callers serialize access. Entries are evicted in least-recently-used order.
    public sealed class WeightedCache<T> where T : class
    {
        sealed class Entry
        {
            public string Key = string.Empty;
            public T? Value;
            public long Weight;
        }

        readonly Dictionary<string, LinkedListNode<Entry>> _items = new Dictionary<string, LinkedListNode<Entry>>();
        readonly LinkedList<Entry> _recent = new LinkedList<Entry>();
        readonly long _budget;
        long _weight;

        readonly int _limit;

        public WeightedCache(long budget, int limit = 80)
        {
            _budget = budget;
            _limit = limit;
        }

        public T? Get(string key)
        {
            LinkedListNode<Entry>? node;
            if (!_items.TryGetValue(key, out node)) return null;
            _recent.Remove(node);
            _recent.AddFirst(node);
            return node.Value.Value!;
        }

        void Remove(LinkedListNode<Entry> node)
        {
            _weight -= node.Value.Weight;
            _items.Remove(node.Value.Key);
            _recent.Remove(node);
        }

        public void Put(string key, T value, long weight)
        {
            LinkedListNode<Entry>? old;
            if (_items.TryGetValue(key, out old)) Remove(old);
            if (_limit <= 0 || weight <= 0 || weight > _budget) return;
            while (_weight > _budget - weight || _items.Count >= _limit)
            {
                var last = _recent.Last;
                if (last == null) break;
                Remove(last);
            }
            _items[key] = _recent.AddFirst(new Entry { Key = key, Value = value, Weight = weight });
            _weight += weight;
        }
    }
}
