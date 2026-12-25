using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services.Diagnostics;
using LumiereMediaPlayer.Services.Networking;
using Microsoft.Extensions.Logging;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LumiereMediaPlayer.Tests.Diagnostics;

[TestClass]
public class Phase1ObservabilityAndHttpTests
{
    private sealed class StubHttpHandler(Func<HttpRequestMessage, int, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        public int CallCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            return responder(request, CallCount);
        }
    }

    [TestMethod]
    public async Task ResilientHttpHandler_RetriesTransientGetAndHonorsRetryAfter()
    {
        var recordedDelays = new List<TimeSpan>();
        var stub = new StubHttpHandler((_, call) =>
        {
            if (call == 1)
            {
                var r = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                r.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(2));
                return Task.FromResult(r);
            }
            if (call == 2)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"ok\":true}")
            });
        });

        using var client = new HttpClient(new ResilientHttpHandler(
            maxRetries: 2,
            baseDelay: TimeSpan.FromMilliseconds(100),
            delayAsync: (d, _) => { recordedDelays.Add(d); return Task.CompletedTask; },
            jitterUnit: () => 0.5)
        {
            InnerHandler = stub
        });

        using var response = await client.GetAsync("https://example.test/api/items");
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual(3, stub.CallCount);
        Assert.AreEqual(2, recordedDelays.Count);
        Assert.AreEqual(TimeSpan.FromSeconds(2), recordedDelays[0], "Retry-After header must be honored.");
        Assert.AreEqual(TimeSpan.FromMilliseconds(200), recordedDelays[1], "Second retry must apply exponential backoff.");
    }

    [TestMethod]
    public async Task ResilientHttpHandler_DoesNotRetryClientErrorsOrPostRequests()
    {
        var stub401 = new StubHttpHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)));
        using (var client = new HttpClient(new ResilientHttpHandler(
            maxRetries: 3,
            delayAsync: (_, _) => Task.CompletedTask)
        {
            InnerHandler = stub401
        }))
        {
            using var resp = await client.GetAsync("https://example.test/protected");
            Assert.AreEqual(HttpStatusCode.Unauthorized, resp.StatusCode);
            Assert.AreEqual(1, stub401.CallCount, "401 must never be retried.");
        }

        var stubPost = new StubHttpHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        using (var client = new HttpClient(new ResilientHttpHandler(
            maxRetries: 3,
            delayAsync: (_, _) => Task.CompletedTask)
        {
            InnerHandler = stubPost
        }))
        {
            using var resp = await client.PostAsync("https://example.test/mutate", new StringContent("{}"));
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, resp.StatusCode);
            Assert.AreEqual(1, stubPost.CallCount, "Non-idempotent POST with body must not be retried.");
        }
    }

    [TestMethod]
    public async Task ResilientHttpHandler_OpensCircuitAfterThresholdAndRecoversAfterCooldown()
    {
        DateTimeOffset now = new(2026, 12, 25, 0, 0, 0, TimeSpan.Zero);
        bool shouldSucceed = false;
        var stub = new StubHttpHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(shouldSucceed ? HttpStatusCode.OK : HttpStatusCode.BadGateway)));

        using var client = new HttpClient(new ResilientHttpHandler(
            maxRetries: 0,
            circuitFailureThreshold: 2,
            circuitOpenDuration: TimeSpan.FromSeconds(30),
            delayAsync: (_, _) => Task.CompletedTask,
            utcNow: () => now)
        {
            InnerHandler = stub
        });

        using (var r1 = await client.GetAsync("https://proxy.test/a")) Assert.AreEqual(HttpStatusCode.BadGateway, r1.StatusCode);
        using (var r2 = await client.GetAsync("https://proxy.test/a")) Assert.AreEqual(HttpStatusCode.BadGateway, r2.StatusCode);
        Assert.AreEqual(2, stub.CallCount);

        var openEx = await Assert.ThrowsExactlyAsync<HttpRequestException>(() => client.GetAsync("https://proxy.test/a"));
        Assert.AreEqual(HttpStatusCode.ServiceUnavailable, openEx.StatusCode);
        Assert.AreEqual(2, stub.CallCount, "Open circuit must fail fast without calling upstream.");

        now = now.AddSeconds(31);
        shouldSucceed = true;
        using var probe = await client.GetAsync("https://proxy.test/a");
        Assert.AreEqual(HttpStatusCode.OK, probe.StatusCode);
        Assert.AreEqual(3, stub.CallCount, "Half-open probe must run after cooldown and close circuit on success.");
    }

    [TestMethod]
    public async Task RollingFileLoggerProvider_WritesScopedEntriesAndHonorsMinLevel()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lumiere_log_test_{Guid.NewGuid():N}");
        try
        {
            using var provider = new RollingFileLoggerProvider(
                directoryPath: tempDir,
                fileName: "unit.log",
                backupFileName: "unit.old.log",
                maxBytes: 1024 * 1024,
                minLevel: LogLevel.Information);
            provider.SetScopeProvider(new LoggerExternalScopeProvider());

            var logger = provider.CreateLogger("LumiereMediaPlayer.Services.TestService");
            logger.LogDebug("Should be filtered out");
            using (logger.BeginScope("corr=abc123"))
            {
                logger.LogWarning(new InvalidOperationException("Boom"), "Pipeline warning");
            }

            await RollingFileLogger.FlushAsync(TimeSpan.FromSeconds(2));
            string content = await File.ReadAllTextAsync(provider.LogFilePath);

            Assert.IsFalse(content.Contains("Should be filtered out", StringComparison.Ordinal));
            Assert.IsTrue(content.Contains("[WRN] [TestService] [corr=abc123] Pipeline warning | InvalidOperationException: Boom", StringComparison.Ordinal),
                $"Unexpected log content: {content}");
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public void ExceptionTelemetry_ThrottlesRepeatedCallSiteAndTracksSuppressedCounts()
    {
        long fakeNow = 1000;
        var emitted = new List<string>();
        var captureLogger = new ListLogger(emitted);
        ExceptionTelemetry.ConfigureForTests(() => fakeNow, TimeSpan.FromSeconds(30));
        try
        {
            void EmitError(string message) =>
                ExceptionTelemetry.LogSwallowed(new InvalidOperationException(message), captureLogger);

            for (int i = 0; i < 4; i++)
            {
                EmitError($"err-{i}");
                fakeNow += 1000;
            }
            Assert.AreEqual(1, emitted.Count, "Repeated errors inside throttle window must emit only once.");

            fakeNow += 30_000;
            EmitError("err-after");
            Assert.AreEqual(2, emitted.Count, "Error after throttle window must emit again.");
            Assert.IsTrue(emitted[1].Contains("(+3 suppressed)", StringComparison.Ordinal),
                $"Second log must include suppressed count rollup. Actual: {emitted[1]}");

            var top = ExceptionTelemetry.GetTopCounters(5);
            Assert.AreEqual(1, top.Count);
            Assert.AreEqual(5, top[0].TotalCount);
            Assert.AreEqual(3, top[0].SuppressedCount);
        }
        finally
        {
            ExceptionTelemetry.ResetForTests();
        }
    }

    [TestMethod]
    public async Task DiagnosticsBundleService_ExportsZipAndRedactsSecrets()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lumiere_diag_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string zipPath = Path.Combine(tempDir, "bundle.zip");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(tempDir, "debug.log"), "hello diagnostic log\n");
            var settings = new AppSettings
            {
                GeminiApiKey = "SUPER_SECRET_KEY_VALUE",
                Theme = AppThemeOption.Dark,
                BackdropType = AppThemeBackdrop.LiquidGlass
            };
            var stubSettings = new StubSettingsService(settings);
            var svc = new DiagnosticsBundleService(stubSettings, tempDir);

            string exported = await svc.ExportBundleAsync(zipPath, "1.0.1.999");
            Assert.AreEqual(zipPath, exported);
            Assert.IsTrue(File.Exists(zipPath));

            using var archive = ZipFile.OpenRead(zipPath);
            Assert.IsNotNull(archive.GetEntry("logs/debug.log"));
            Assert.IsNotNull(archive.GetEntry("environment.json"));
            Assert.IsNotNull(archive.GetEntry("exception_counters.json"));
            var settingsEntry = archive.GetEntry("settings_redacted.json");
            Assert.IsNotNull(settingsEntry);

            using var reader = new StreamReader(settingsEntry.Open());
            string settingsJson = await reader.ReadToEndAsync();
            Assert.IsFalse(settingsJson.Contains("SUPER_SECRET_KEY_VALUE", StringComparison.Ordinal),
                "Redacted diagnostics bundle must never leak API keys.");
            Assert.IsTrue(settingsJson.Contains("\"HasGeminiKeyConfigured\": true", StringComparison.Ordinal));
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private sealed class ListLogger(List<string> sink) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => sink.Add(formatter(state, exception));
    }

    private sealed class StubSettingsService(AppSettings current) : LumiereMediaPlayer.Services.ISettingsService
    {
        public AppSettings Current { get; } = current;
        public event EventHandler? SettingsChanged { add { } remove { } }
        public void Load() { }
        public void Save() { }
        public void SetTheme(AppThemeOption theme) { }
        public void AddLibraryFolder(string path) { }
        public void RemoveLibraryFolder(string path) { }
        public void ResetSettings() { }
        public Task ResetPlaybackHistoryAndCacheAsync() => Task.CompletedTask;
    }
}
