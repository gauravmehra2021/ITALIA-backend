namespace SSeuropa.Application.Common;

/// <summary>
/// Runs independent database reads side by side (a few at a time) instead of one after another.
/// With a remote database each round trip costs ~0.3 s, so 17 courses × 3 reads one by one took ~15 s.
/// Results keep the order of the input.
/// </summary>
public static class Concurrent
{
    public static async Task<List<TOut>> MapAsync<TIn, TOut>(IEnumerable<TIn> items, Func<TIn, Task<TOut>> map, int maxAtOnce = 12)
    {
        var list = items.ToList();
        var results = new TOut[list.Count];
        using var gate = new SemaphoreSlim(maxAtOnce);
        await Task.WhenAll(list.Select(async (item, i) =>
        {
            await gate.WaitAsync();
            try { results[i] = await map(item); }
            finally { gate.Release(); }
        }));
        return results.ToList();
    }
}
