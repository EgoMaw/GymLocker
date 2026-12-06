namespace GymLocker.Core.Browser;

/// <summary>
/// The CamouBrowser side of the engine: a resolver per worker, each with its own browser.
/// </summary>
internal sealed class ResolverPool(string browser, int count) : IAsyncDisposable
{
    public IReadOnlyList<Resolver> Resolvers { get; } =
        Enumerable.Range(0, count).Select(_ => new Resolver(browser)).ToList();

    public async ValueTask DisposeAsync() =>
        await Task.WhenAll(Resolvers.Select(r => r.DisposeAsync().AsTask()));
}
