using Microsoft.Playwright;

namespace GymLocker.Core;

/// <summary>
/// The CamouBrowser side of the engine: one Playwright driver and a resolver per worker.
/// </summary>
internal sealed class ResolverPool : IAsyncDisposable
{
    private readonly IPlaywright _playwright;
    public IReadOnlyList<Resolver> Resolvers { get; }

    private ResolverPool(IPlaywright playwright, string browser, int count)
    {
        _playwright = playwright;
        Resolvers = Enumerable
            .Range(0, count)
            .Select(_ => new Resolver(playwright, browser))
            .ToList();
    }

    public static async Task<ResolverPool> StartAsync(string browser, int count) =>
        new(await Playwright.CreateAsync(), browser, count);

    public async ValueTask DisposeAsync()
    {
        await Task.WhenAll(Resolvers.Select(r => r.DisposeAsync().AsTask()));
        _playwright.Dispose();
    }
}
