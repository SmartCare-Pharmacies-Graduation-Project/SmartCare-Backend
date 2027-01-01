namespace SmartCare.Domain.Mining
{
    /// <param name="Items">Sorted ascending, so equal itemsets compare equal.</param>
    public sealed record FrequentItemset(Guid[] Items, int Support);

    /// <summary>
    /// FP-Growth (Han, Pei, Yin 2000): finds every itemset that appears in at least <c>minSupportCount</c> baskets
    /// without generating candidates.
    ///
    /// Items are ranked once, globally, by (support desc, id asc). Every path in every tree follows that order.
    /// A tie-break that differs between baskets would make the same itemset appear under two different
    /// paths and split its count, so the tie-break must be total.
    /// </summary>
    public static class FpGrowthMiner
    {
        public static IReadOnlyList<FrequentItemset> Mine(
            IEnumerable<IReadOnlyCollection<Guid>> baskets,
            int minSupportCount,
            int maxItemsetSize = int.MaxValue,
            CancellationToken ct = default)
        {
            if (minSupportCount < 1) throw new ArgumentOutOfRangeException(nameof(minSupportCount), "Must be at least 1.");
            if (maxItemsetSize < 1) throw new ArgumentOutOfRangeException(nameof(maxItemsetSize), "Must be at least 1.");

            // Pass 1: support of single items. A product listed twice in one basket still counts once.
            var cleaned = new List<Guid[]>();
            var counts = new Dictionary<Guid, int>();
            foreach (var basket in baskets)
            {
                var items = basket.Distinct().ToArray();
                if (items.Length == 0) continue;
                cleaned.Add(items);
                foreach (var item in items)
                    counts[item] = counts.GetValueOrDefault(item) + 1;
            }

            var ranked = counts
                .Where(kv => kv.Value >= minSupportCount)
                .OrderByDescending(kv => kv.Value)
                .ThenBy(kv => kv.Key)
                .Select(kv => kv.Key)
                .ToArray();
            if (ranked.Length == 0) return Array.Empty<FrequentItemset>();

            var rank = new Dictionary<Guid, int>(ranked.Length);
            for (var i = 0; i < ranked.Length; i++) rank[ranked[i]] = i;

            // Pass 2: build the tree.
            var tree = new FpTree();
            var buffer = new List<int>();
            foreach (var items in cleaned)
            {
                ct.ThrowIfCancellationRequested();
                buffer.Clear();
                foreach (var item in items)
                    if (rank.TryGetValue(item, out var r)) buffer.Add(r);
                if (buffer.Count == 0) continue;
                buffer.Sort();
                tree.Insert(buffer, 1);
            }

            var result = new List<FrequentItemset>();
            MineTree(tree, new List<int>(), minSupportCount, maxItemsetSize, ranked, result, ct);
            return result;
        }

        private static void MineTree(FpTree tree, List<int> suffix, int minSupport, int maxSize,
            Guid[] byRank, List<FrequentItemset> output, CancellationToken ct)
        {
            // Least frequent (highest rank) first: its prefix paths hold only more frequent items.
            foreach (var item in tree.Head.Keys.OrderByDescending(i => i).ToList())
            {
                ct.ThrowIfCancellationRequested();
                var support = tree.Support[item];
                if (support < minSupport) continue;

                suffix.Add(item);
                output.Add(new FrequentItemset(suffix.Select(i => byRank[i]).OrderBy(g => g).ToArray(), support));

                if (suffix.Count < maxSize)
                {
                    // Conditional pattern base: every prefix path ending at this item, weighted by its count.
                    var paths = new List<(int[] Path, int Count)>();
                    var pathCounts = new Dictionary<int, int>();
                    for (var node = tree.Head[item]; node != null; node = node.Next)
                    {
                        var path = new List<int>();
                        for (var p = node.Parent; p != null && p.Item >= 0; p = p.Parent) path.Add(p.Item);
                        if (path.Count == 0) continue;
                        path.Reverse();
                        paths.Add((path.ToArray(), node.Count));
                        foreach (var i in path) pathCounts[i] = pathCounts.GetValueOrDefault(i) + node.Count;
                    }

                    if (paths.Count > 0)
                    {
                        var conditional = new FpTree();
                        var buffer = new List<int>();
                        foreach (var (path, count) in paths)
                        {
                            buffer.Clear();
                            foreach (var i in path)
                                if (pathCounts[i] >= minSupport) buffer.Add(i);
                            if (buffer.Count > 0) conditional.Insert(buffer, count);
                        }
                        if (conditional.Head.Count > 0)
                            MineTree(conditional, suffix, minSupport, maxSize, byRank, output, ct);
                    }
                }

                suffix.RemoveAt(suffix.Count - 1);
            }
        }

        private sealed class Node
        {
            public readonly int Item;
            public readonly Node? Parent;
            public int Count;
            public Node? Next;                    // next node of the same item (header-table chain)
            public Dictionary<int, Node>? Children;

            public Node(int item, Node? parent) { Item = item; Parent = parent; }
        }

        private sealed class FpTree
        {
            private readonly Node _root = new(-1, null);
            private readonly Dictionary<int, Node> _tail = new();
            public readonly Dictionary<int, Node> Head = new();
            public readonly Dictionary<int, int> Support = new();

            /// <param name="items">Ascending rank order.</param>
            public void Insert(IReadOnlyList<int> items, int weight)
            {
                var current = _root;
                foreach (var item in items)
                {
                    current.Children ??= new Dictionary<int, Node>();
                    if (!current.Children.TryGetValue(item, out var child))
                    {
                        child = new Node(item, current);
                        current.Children[item] = child;
                        if (_tail.TryGetValue(item, out var tail)) tail.Next = child;
                        else Head[item] = child;
                        _tail[item] = child;
                    }
                    child.Count += weight;
                    Support[item] = Support.GetValueOrDefault(item) + weight;
                    current = child;
                }
            }
        }
    }
}
