

namespace MainClient.Common
{
    using System;
    using System.Threading;

    public sealed class WeightedRandom<T>
    {
        private readonly (T Value, int MaxWeight)[] _items;
        private readonly int _totalWeight;

        private static int _seed = Environment.TickCount;

        private static readonly ThreadLocal<Random> _random =
            new ThreadLocal<Random>(() =>
                new Random(Interlocked.Increment(ref _seed)));

        public WeightedRandom(params (T Value, int Weight)[] items)
        {
            if (items == null || items.Length == 0)
                throw new ArgumentException("items不能为空");

            _items = new (T Value, int MaxWeight)[items.Length];

            int total = 0;

            for (int i = 0; i < items.Length; i++)
            {
                if (items[i].Weight <= 0)
                    throw new ArgumentOutOfRangeException(
                        nameof(items),
                        "Weight必须大于0");

                total += items[i].Weight;

                _items[i] = (items[i].Value, total);
            }

            _totalWeight = total;
        }

        public T Next()
        {
            int value = _random.Value.Next(_totalWeight);

            for (int i = 0; i < _items.Length; i++)
            {
                if (value < _items[i].MaxWeight)
                    return _items[i].Value;
            }

            return _items[_items.Length - 1].Value;
        }
    }
}
