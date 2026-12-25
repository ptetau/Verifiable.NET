using System;
using System.Collections.Concurrent;
using System.Runtime.Loader;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Collectible load contexts that live until the run ends. One that nothing references can be collected, and so start to
/// unload, while its <c>Resolving</c> handler is still needed (#440).
/// </summary>
internal static class TestLoadContexts
{
    private static readonly ConcurrentBag<AssemblyLoadContext> Alive = [];

    public static AssemblyLoadContext Create(string name)
    {
        var context = new AssemblyLoadContext(name + "-" + Guid.NewGuid().ToString("N"), isCollectible: true);
        Alive.Add(context);
        return context;
    }
}
