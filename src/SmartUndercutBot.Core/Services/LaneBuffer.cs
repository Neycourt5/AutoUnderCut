namespace SmartUndercutBot.Core.Services;

/// <summary>
/// The latest entries, kept in lanes of their own size, so that the busiest kind cannot push
/// out the ones that matter.
///
/// The session list held 500 lines of every kind together, which is about fifteen minutes of a
/// working bot: a warning from half an hour ago was gone before anyone looked.
/// </summary>
/// <param name="capacities">How many entries each lane keeps, the least important lane first.</param>
public sealed class LaneBuffer<T>(params int[] capacities)
{
    private readonly object sync = new();
    private readonly Queue<(long Order, T Item)>[] lanes =
        capacities.Select(x => new Queue<(long, T)>(Math.Max(1, x))).ToArray();
    private long added;

    public void Add(int lane, T item)
    {
        lock (sync)
        {
            var kept = lanes[lane];
            while (kept.Count >= Math.Max(1, capacities[lane]))
                kept.Dequeue();
            kept.Enqueue((added++, item));
        }
    }

    /// <summary>Everything still kept from this lane upwards, in the order it was added.</summary>
    public IReadOnlyList<T> Snapshot(int fromLane = 0)
    {
        lock (sync)
            return lanes.Skip(fromLane).SelectMany(x => x).OrderBy(x => x.Order).Select(x => x.Item).ToArray();
    }
}
