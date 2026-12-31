using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lumiere.Proxy;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LumiereProxy.Tests;

[TestClass]
public class LumiereProxyContractTests
{
    private const string TestToken = "contract-test-token-12345";

    private sealed class StubHttpClientFactory(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler) : IHttpClientFactory
    {
        public HttpRequestMessage? LastRequest { get; private set; }

        public HttpClient CreateClient(string name) =>
            new(new StubHandler(req =>
            {
                LastRequest = req;
                return handler(req);
            }));
    }

    private sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => handler(request);
    }

    private sealed class EnvScope : IDisposable
    {
        private readonly (string Key, string? Original)[] _saved;

        public EnvScope(params (string Key, string? Value)[] vars)
        {
            _saved = new (string, string?)[vars.Length];
            for (int i = 0; i < vars.Length; i++)
            {
                _saved[i] = (vars[i].Key, Environment.GetEnvironmentVariable(vars[i].Key));
                Environment.SetEnvironmentVariable(vars[i].Key, vars[i].Value);
            }
        }

        public void Dispose()
        {
            foreach (var (key, orig) in _saved)
            {
                Environment.SetEnvironmentVariable(key, orig);
            }
        }
    }

    private static HttpRequest BuildRequest(
        string method = "GET",
        string? token = TestToken,
        string queryString = "",
        string? body = null,
        string? clientIp = null)
    {
        var ctx = new DefaultHttpContext();
        ctx.Request.Method = method;
        ctx.Request.QueryString = string.IsNullOrEmpty(queryString) ? QueryString.Empty : new QueryString(queryString);
        ctx.Connection.RemoteIpAddress = IPAddress.Parse(clientIp ?? "203.0.113.10");
        if (token != null)
        {
            ctx.Request.Headers["X-Lumiere-App-Token"] = token;
        }
        if (clientIp != null)
        {
            ctx.Request.Headers["X-Forwarded-For"] = clientIp;
        }
        if (body != null)
        {
            var bytes = Encoding.UTF8.GetBytes(body);
            ctx.Request.Body = new MemoryStream(bytes);
            ctx.Request.ContentLength = bytes.Length;
            ctx.Request.ContentType = "application/json";
        }
        return ctx.Request;
    }

    private static ApiProxyFunction CreateFunction(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler, out StubHttpClientFactory factory)
    {
        factory = new StubHttpClientFactory(handler);
        return new ApiProxyFunction(NullLogger<ApiProxyFunction>.Instance, factory);
    }

    [TestMethod]
    public async Task VersionEndpoint_ReturnsOkWithoutToken()
    {
        using var env = new EnvScope(("APP_TOKEN", TestToken));
        var fn = CreateFunction(_ => throw new InvalidOperationException("Should not call upstream."), out _);
        var result = await fn.Run(BuildRequest(token: null), "version", "info");
        Assert.IsInstanceOfType<OkObjectResult>(result);
    }

    [TestMethod]
    public async Task MissingOrInvalidAppToken_AndUnsetServerToken_Return401()
    {
        var fn = CreateFunction(_ => throw new InvalidOperationException("Should not call upstream."), out _);

        using (new EnvScope(("APP_TOKEN", TestToken)))
        {
            Assert.IsInstanceOfType<UnauthorizedResult>(await fn.Run(BuildRequest(token: null), "tmdb", "movie/1"));
            Assert.IsInstanceOfType<UnauthorizedResult>(await fn.Run(BuildRequest(token: "wrong-token"), "tmdb", "movie/1"));
        }

        using (new EnvScope(("APP_TOKEN", null)))
        {
            Assert.IsInstanceOfType<UnauthorizedResult>(await fn.Run(BuildRequest(token: TestToken), "tmdb", "movie/1"));
        }
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("../secret")]
    [DataRow("%2e%2e/secret")]
    [DataRow("foo\\bar")]
    [DataRow("https://evil.example/api")]
    [DataRow("//evil.example/api")]
    [DataRow("foo\nbar")]
    public async Task TraversalAndSsrfPayloads_Return400(string badRemainder)
    {
        using var env = new EnvScope(("APP_TOKEN", TestToken));
        var fn = CreateFunction(_ => throw new InvalidOperationException("Should not call upstream."), out _);
        var result = await fn.Run(BuildRequest(clientIp: $"198.51.100.{Math.Abs(badRemainder.GetHashCode() % 200) + 1}"), "tmdb", badRemainder);
        Assert.IsInstanceOfType<BadRequestObjectResult>(result);
    }

    [TestMethod]
    public async Task RestrictedRoutes_RejectDisallowedMethodsAndPathsWith400()
    {
        using var env = new EnvScope(("APP_TOKEN", TestToken), ("YOUTUBE_API_KEY", "yt-key"), ("GEMINI_API_KEY", "gem-key"));
        var fn = CreateFunction(_ => throw new InvalidOperationException("Should not call upstream."), out _);

        Assert.IsInstanceOfType<BadRequestObjectResult>(await fn.Run(BuildRequest(method: "GET", clientIp: "198.51.100.201"), "musicapi", "private/user"));
        Assert.IsInstanceOfType<BadRequestObjectResult>(await fn.Run(BuildRequest(method: "GET", clientIp: "198.51.100.202"), "gemini", "v1beta/models/gemini:generateContent"));
        Assert.IsInstanceOfType<BadRequestObjectResult>(await fn.Run(BuildRequest(method: "GET", clientIp: "198.51.100.203"), "youtube", "channels"));
    }

    [TestMethod]
    [DataRow("youtube", "search", "YOUTUBE_API_KEY")]
    [DataRow("discogs", "database/search", "DISCOGS_TOKEN")]
    [DataRow("genius", "search", "GENIUS_ACCESS_TOKEN")]
    [DataRow("spotify", "search", "SPOTIFY_CLIENT_ID")]
    [DataRow("tidal", "tracks", "TIDAL_CLIENT_ID")]
    public async Task MissingOptionalProviderKeys_FastSkipWith412(string service, string remainder, string envKey)
    {
        using var env = new EnvScope(
            ("APP_TOKEN", TestToken),
            (envKey, null),
            ("SPOTIFY_CLIENT_SECRET", null),
            ("TIDAL_CLIENT_SECRET", null));

        var fn = CreateFunction(_ => throw new InvalidOperationException("Should not call upstream."), out _);
        var result = await fn.Run(BuildRequest(clientIp: "198.51.100.210"), service, remainder);
        var status = result as StatusCodeResult;
        Assert.IsNotNull(status, $"Expected StatusCodeResult(412) for missing {envKey}.");
        Assert.AreEqual(StatusCodes.Status412PreconditionFailed, status.StatusCode);
    }

    [TestMethod]
    public async Task UnknownService_Returns404()
    {
        using var env = new EnvScope(("APP_TOKEN", TestToken));
        var fn = CreateFunction(_ => throw new InvalidOperationException("Should not call upstream."), out _);
        var result = await fn.Run(BuildRequest(clientIp: "198.51.100.215"), "unknownsvc", "ping");
        Assert.IsInstanceOfType<NotFoundObjectResult>(result);
    }

    [TestMethod]
    public async Task TmdbProxy_StripsClientApiKey_InjectsServerKey_AndForwardsSafeHeaders()
    {
        using var env = new EnvScope(("APP_TOKEN", TestToken), ("TMDB_API_KEY", "server-tmdb-secret"));
        var fn = CreateFunction(_ =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"results\":[]}", Encoding.UTF8, "application/json")
            };
            resp.Headers.TryAddWithoutValidation("Retry-After", "5");
            resp.Headers.TryAddWithoutValidation("ETag", "\"abc123\"");
            return Task.FromResult(resp);
        }, out var factory);

        var req = BuildRequest(queryString: "?query=dune&api_key=spoofed&key=spoofed2", clientIp: "198.51.100.220");
        var result = await fn.Run(req, "tmdb", "search/movie");

        var content = result as ContentResult;
        Assert.IsNotNull(content);
        Assert.AreEqual(200, content.StatusCode);
        Assert.IsNotNull(factory.LastRequest?.RequestUri);
        string sentQuery = factory.LastRequest.RequestUri.Query;
        StringAssert.Contains(sentQuery, "api_key=server-tmdb-secret");
        Assert.IsFalse(sentQuery.Contains("spoofed", StringComparison.OrdinalIgnoreCase));
        Assert.AreEqual("5", req.HttpContext.Response.Headers["Retry-After"].ToString());
        Assert.AreEqual("\"abc123\"", req.HttpContext.Response.Headers["ETag"].ToString());
    }

    [TestMethod]
    public async Task UpstreamTransportAndTimeoutErrors_Return502And504()
    {
        using var env = new EnvScope(("APP_TOKEN", TestToken), ("TMDB_API_KEY", "k"));

        var fn502 = CreateFunction(_ => Task.FromException<HttpResponseMessage>(new HttpRequestException("dns fail")), out _);
        var res502 = await fn502.Run(BuildRequest(clientIp: "198.51.100.230"), "tmdb", "movie/1") as StatusCodeResult;
        Assert.IsNotNull(res502);
        Assert.AreEqual(StatusCodes.Status502BadGateway, res502.StatusCode);

        var fn504 = CreateFunction(_ => Task.FromException<HttpResponseMessage>(new OperationCanceledException("timeout")), out _);
        var res504 = await fn504.Run(BuildRequest(clientIp: "198.51.100.231"), "tmdb", "movie/1") as StatusCodeResult;
        Assert.IsNotNull(res504);
        Assert.AreEqual(StatusCodes.Status504GatewayTimeout, res504.StatusCode);
    }

    [TestMethod]
    public async Task GeminiRateLimit_Enforces20RequestsPerMinutePerClientIp()
    {
        using var env = new EnvScope(("APP_TOKEN", TestToken), ("GEMINI_API_KEY", "gem-k"));
        var fn = CreateFunction(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json")
        }), out _);

        string uniqueIp = "198.51.100.244";
        for (int i = 0; i < 20; i++)
        {
            var ok = await fn.Run(
                BuildRequest(method: "POST", body: "{}", clientIp: uniqueIp),
                "gemini",
                "v1beta/models/gemini-2.0-flash:generateContent") as ContentResult;
            Assert.IsNotNull(ok, $"Request {i + 1} should be allowed.");
            Assert.AreEqual(200, ok.StatusCode);
        }

        var limited = await fn.Run(
            BuildRequest(method: "POST", body: "{}", clientIp: uniqueIp),
            "gemini",
            "v1beta/models/gemini-2.0-flash:generateContent") as StatusCodeResult;
        Assert.IsNotNull(limited, "21st Gemini request within 1 minute must be rate-limited.");
        Assert.AreEqual(StatusCodes.Status429TooManyRequests, limited.StatusCode);
    }

    [TestMethod]
    public async Task HealthEndpoint_ReturnsOkWithProviderNamesAndNoSecrets()
    {
        var fn = CreateFunction(_ => throw new InvalidOperationException("Should not call upstream."), out _);
        var result = await fn.Run(BuildRequest(token: null), "health", "check") as OkObjectResult;
        Assert.IsNotNull(result);
        string payload = System.Text.Json.JsonSerializer.Serialize(result.Value);
        StringAssert.Contains(payload, "Healthy");
        StringAssert.Contains(payload, "in-memory");
        Assert.IsFalse(payload.Contains(TestToken, StringComparison.Ordinal));
    }

    [TestMethod]
    public void InMemoryRateLimiter_ResetsWindowAfterOneMinute_WithDeterministicClock()
    {
        DateTimeOffset now = new(2026, 12, 25, 10, 0, 0, TimeSpan.Zero);
        var limiter = new InMemoryRateLimiter(() => now);

        Assert.IsTrue(limiter.TryConsume("gemini", "10.0.0.1", maxPerMinute: 2));
        Assert.IsTrue(limiter.TryConsume("gemini", "10.0.0.1", maxPerMinute: 2));
        Assert.IsFalse(limiter.TryConsume("gemini", "10.0.0.1", maxPerMinute: 2));

        now = now.AddMinutes(1);
        Assert.IsTrue(limiter.TryConsume("gemini", "10.0.0.1", maxPerMinute: 2), "Window must reset after 1 minute.");
    }

    [TestMethod]
    public async Task InMemoryOAuthTokenStore_CachesValidToken_AndForceRefreshes()
    {
        DateTimeOffset now = new(2026, 12, 25, 10, 0, 0, TimeSpan.Zero);
        var store = new InMemoryOAuthTokenStore(() => now);
        int acquireCalls = 0;

        string t1 = await store.GetOrAcquireAsync("spotify", false, _ =>
        {
            acquireCalls++;
            return Task.FromResult(($"tok-{acquireCalls}", now.AddMinutes(30)));
        }, CancellationToken.None);

        string t2 = await store.GetOrAcquireAsync("spotify", false, _ =>
        {
            acquireCalls++;
            return Task.FromResult(($"tok-{acquireCalls}", now.AddMinutes(30)));
        }, CancellationToken.None);

        string t3 = await store.GetOrAcquireAsync("spotify", true, _ =>
        {
            acquireCalls++;
            return Task.FromResult(($"tok-{acquireCalls}", now.AddMinutes(30)));
        }, CancellationToken.None);

        Assert.AreEqual("tok-1", t1);
        Assert.AreEqual("tok-1", t2, "Cached non-expired token must be reused.");
        Assert.AreEqual("tok-2", t3, "Force refresh must bypass cache.");
        Assert.AreEqual(2, acquireCalls);

        now = now.AddMinutes(31);
        string t4 = await store.GetOrAcquireAsync("spotify", false, _ =>
        {
            acquireCalls++;
            return Task.FromResult(($"tok-{acquireCalls}", now.AddMinutes(30)));
        }, CancellationToken.None);
        Assert.AreEqual("tok-3", t4, "Expired token must be re-acquired.");
    }

    private sealed class RejectAllRateLimiter : IRateLimiter
    {
        public string ProviderName => "reject-all";
        public bool TryConsume(string bucketGroup, string clientIp, int maxPerMinute) => false;
    }

    [TestMethod]
    public async Task ApiProxyFunction_UsesInjectedRateLimiter()
    {
        using var env = new EnvScope(("APP_TOKEN", TestToken));
        var factory = new StubHttpClientFactory(_ => throw new InvalidOperationException("Should not call upstream."));
        var fn = new ApiProxyFunction(NullLogger<ApiProxyFunction>.Instance, factory, rateLimiter: new RejectAllRateLimiter());

        var result = await fn.Run(BuildRequest(clientIp: "198.51.100.250"), "tmdb", "movie/1") as StatusCodeResult;
        Assert.IsNotNull(result);
        Assert.AreEqual(StatusCodes.Status429TooManyRequests, result.StatusCode);
    }
}
