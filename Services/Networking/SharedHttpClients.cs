using System;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using Microsoft.Extensions.DependencyInjection;

namespace LumiereMediaPlayer.Services.Networking;

/// <summary>
/// Resolves named resilient <see cref="HttpClient"/> instances from <c>IHttpClientFactory</c>
/// when DI is initialized, with a single pooled fallback cache for standalone/headless unit tests.
/// </summary>
internal static class SharedHttpClients
{
    private static readonly ConcurrentDictionary<string, HttpClient> FallbackClients = new(StringComparer.Ordinal);

    public static HttpClient Resolve(
        string name,
        TimeSpan timeout,
        Action<HttpClient>? configureClient = null)
    {
        try
        {
            if (App.Services?.GetService<IHttpClientFactory>() is { } factory)
            {
                return factory.CreateClient(name);
            }
        }
        catch (Exception ex)
        {
            Helpers.ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }

        return FallbackClients.GetOrAdd(name, _ =>
        {
            var inner = new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli
            };
            var resilient = new ResilientHttpHandler
            {
                InnerHandler = inner
            };
            var client = new HttpClient(resilient, disposeHandler: true)
            {
                Timeout = timeout
            };
            configureClient?.Invoke(client);
            return client;
        });
    }
}
