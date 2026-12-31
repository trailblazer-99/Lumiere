using LumiereMediaPlayer.Helpers;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Windows.ApplicationModel;

namespace LumiereMediaPlayer.Services;

public class AppUpdateInfo
{
    public bool IsUpdateAvailable { get; set; }
    public string LatestVersion { get; set; } = string.Empty;
    public string CurrentVersion { get; set; } = string.Empty;
    public string DownloadUri { get; set; } = string.Empty;
    public bool CheckSucceeded { get; set; }
    public string StatusMessage { get; set; } = string.Empty;
    public string ReleaseTitle { get; set; } = string.Empty;
    public string ReleaseNotes { get; set; } = string.Empty;
    public DateTimeOffset? PublishedAt { get; set; }
    public string DeviceArchitecture { get; set; } = string.Empty;
    public bool IsPackaged { get; set; }
    public string Channel { get; set; } = "Stable";
    public string InstalledChannel { get; set; } = "Stable";
    public bool IsChannelSwitch { get; set; }
    public bool IsDowngradeRequired { get; set; }
    public bool IsDevelopmentDevice { get; set; }
}

public class UpdatePipelineHealthReport
{
    public bool IsHealthy { get; set; }
    public bool IsNetworkAvailable { get; set; }
    public bool IsPrimaryEndpointReachable { get; set; }
    public int PrimaryEndpointStatusCode { get; set; }
    public double PrimaryEndpointResponseMs { get; set; }
    public bool IsFallbackEndpointReachable { get; set; }
    public int FallbackEndpointStatusCode { get; set; }
    public double FallbackEndpointResponseMs { get; set; }
    public bool IsAppInstallerXmlValid { get; set; }
    public bool IsBundleDownloadUriAccessible { get; set; }
    public long BundleSizeBytes { get; set; }
    public string DeviceArchitecture { get; set; } = string.Empty;
    public string OsVersion { get; set; } = string.Empty;
    public bool IsPackaged { get; set; }
    public string CurrentVersion { get; set; } = string.Empty;
    public string LatestVersion { get; set; } = string.Empty;
    public bool IsUpdateAvailable { get; set; }
    public string TargetBundleUri { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public List<string> DiagnosticLogs { get; set; } = [];
}

public enum UpdateInstallOutcome
{
    Failed,
    Cancelled,
    InstalledInApp,
    InstallerLaunched,
    BrowserFallbackLaunched
}

public sealed class UpdateInstallResult
{
    public bool Succeeded { get; init; }
    public UpdateInstallOutcome Outcome { get; init; }
    public string StatusMessage { get; init; } = string.Empty;
}

public static class UpdateService
{
    private static readonly HttpClient _httpClient;
    private static readonly HttpClient _downloadHttpClient;
    private const string AppInstallerUrl = "https://trailblazer-99.github.io/Lumiere/LumiereMediaPlayer.appinstaller";
    private const string GitHubReleasesApiUrl = "https://api.github.com/repos/trailblazer-99/Lumiere/releases/latest";
    private const string GitHubAllReleasesApiUrl = "https://api.github.com/repos/trailblazer-99/Lumiere/releases?per_page=15";
    private const string GitHubReleasesUrl = "https://github.com/trailblazer-99/Lumiere/releases/latest";
    private static readonly TimeSpan DownloadHeaderTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DownloadReadTimeout = TimeSpan.FromSeconds(45);

    public static AppUpdateInfo? LastCheckResult { get; set; }

    /// <summary>
    /// Raised whenever <see cref="CheckForUpdatesAsync(CancellationToken)"/> produces a new check result.
    /// </summary>
    public static event Action<AppUpdateInfo>? UpdateChecked;

    private static readonly TimeSpan AutoCheckMinimumInterval = TimeSpan.FromHours(12);
    private const string LastAutoUpdateCheckTicksKey = "LastAutoUpdateCheckUtcTicks";

    /// <summary>
    /// Detects if this machine is the authoring / development workstation where Lumiere is built.
    /// Packaged MSIX builds always bypass this check so Store/sideloaded updates still work on dev machines.
    /// </summary>
    public static bool IsDevelopmentDevice
    {
        get
        {
            try
            {
                if (IsCurrentProcessPackaged())
                {
                    return false;
                }

                if (Directory.Exists(@"V:\Projects\Lumiere\Services") &&
                    File.Exists(@"V:\Projects\Lumiere\LumiereMediaPlayer.csproj"))
                {
                    return true;
                }

                var baseDir = AppContext.BaseDirectory;
                if (!string.IsNullOrEmpty(baseDir))
                {
                    var dir = new DirectoryInfo(baseDir);
                    while (dir != null)
                    {
                        if (File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
                        {
                            return true;
                        }
                        dir = dir.Parent;
                    }
                }

                if (Debugger.IsAttached) return true;

                return false;
            }
            catch
            {
                return false;
            }
        }
    }

    static UpdateService()
    {
        var apiHandler = new HttpClientHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.GZip |
                                     System.Net.DecompressionMethods.Deflate |
                                     System.Net.DecompressionMethods.Brotli
        };
        _httpClient = new HttpClient(apiHandler) { Timeout = TimeSpan.FromSeconds(12) };
        ConfigureDefaultHeaders(_httpClient);

        var downloadHandler = new HttpClientHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.None
        };
        _downloadHttpClient = new HttpClient(downloadHandler) { Timeout = Timeout.InfiniteTimeSpan };
        ConfigureDefaultHeaders(_downloadHttpClient);
    }

    private static void ConfigureDefaultHeaders(HttpClient client)
    {
        string arch = RuntimeInformation.ProcessArchitecture.ToString();
        string osVer = Environment.OSVersion.Version.ToString();
        string product = IsBetaBuild ? "LumiereMediaPlayer-Beta" : "LumiereMediaPlayer";
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"{product}/1.0.1 ({arch}; Windows NT {osVer})");
        client.DefaultRequestHeaders.Accept.ParseAdd("*/*");
    }

    public const string StableChannelName = "Stable";
    public const string BetaChannelName = "Beta";

    public static string GetCurrentReleaseChannel()
    {
        try
        {
            var asm = typeof(UpdateService).Assembly;
            string? meta = asm.GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(a => string.Equals(a.Key, "ReleaseChannel", StringComparison.OrdinalIgnoreCase))
                ?.Value;
            if (string.Equals(meta, BetaChannelName, StringComparison.OrdinalIgnoreCase))
            {
                return BetaChannelName;
            }

            string? infoVer = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(infoVer) &&
                infoVer.Contains("-beta", StringComparison.OrdinalIgnoreCase))
            {
                return BetaChannelName;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        try
        {
            string displayName = Package.Current.DisplayName;
            if (!string.IsNullOrWhiteSpace(displayName) &&
                displayName.Contains("Beta", StringComparison.OrdinalIgnoreCase))
            {
                return BetaChannelName;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

#if LUMIERE_BETA_BUILD
        return BetaChannelName;
#else
        return StableChannelName;
#endif
    }

    public static bool IsBetaBuild =>
        string.Equals(GetCurrentReleaseChannel(), BetaChannelName, StringComparison.OrdinalIgnoreCase);

    public static string NormalizeReleaseChannel(string? channel)
    {
        if (string.Equals(channel?.Trim(), BetaChannelName, StringComparison.OrdinalIgnoreCase))
        {
            return BetaChannelName;
        }

        if (string.Equals(channel?.Trim(), StableChannelName, StringComparison.OrdinalIgnoreCase))
        {
            return StableChannelName;
        }

        return GetCurrentReleaseChannel();
    }

    public static string GetConfiguredReleaseChannel()
    {
        try
        {
            if (LumiereMediaPlayer.App.Services != null)
            {
                return NormalizeReleaseChannel(AppServices.Settings?.Current?.UpdateChannel);
            }
        }
        catch
        {
            // Ignore when running outside DI / app lifecycle (e.g. isolated unit tests).
        }

        return GetCurrentReleaseChannel();
    }

    public static string GetAppDisplayTitle() =>
        IsBetaBuild ? "Lumi\u00E8re Media Player (Beta)" : "Lumi\u00E8re Media Player";

    internal static string FormatDisplayVersion(Version version) =>
        version.Revision > 0
            ? $"{version.Major}.{version.Minor}.{version.Build}.{version.Revision}"
            : $"{version.Major}.{version.Minor}.{version.Build}";

    internal static string GetCurrentPackageDisplayVersion()
    {
        try
        {
            var pv = Package.Current.Id.Version;
            return FormatDisplayVersion(new Version(pv.Major, pv.Minor, pv.Build, pv.Revision));
        }
        catch
        {
            var asmVer = Assembly.GetExecutingAssembly().GetName().Version;
            return asmVer != null ? FormatDisplayVersion(asmVer) : "1.0.0 (Development build)";
        }
    }

    public static bool TryParseVersion(string? raw, out Version? version)
    {
        version = null;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        string clean = raw.Trim().TrimStart('v', 'V').Trim();
        int dashIdx = clean.IndexOf('-');
        if (dashIdx > 0) clean = clean[..dashIdx];
        int plusIdx = clean.IndexOf('+');
        if (plusIdx > 0) clean = clean[..plusIdx];

        if (Version.TryParse(clean, out version))
        {
            return true;
        }

        var parts = clean.Split('.');
        if (parts.Length == 1 && int.TryParse(parts[0], out int major))
        {
            version = new Version(major, 0, 0, 0);
            return true;
        }
        if (parts.Length == 2 && int.TryParse(parts[0], out int maj) && int.TryParse(parts[1], out int min))
        {
            version = new Version(maj, min, 0, 0);
            return true;
        }

        return false;
    }

    public static Task<AppUpdateInfo> CheckForUpdatesAsync() =>
        CheckForUpdatesAsync(GetConfiguredReleaseChannel(), CancellationToken.None);

    public static Task<AppUpdateInfo> CheckForUpdatesAsync(CancellationToken cancellationToken) =>
        CheckForUpdatesAsync(GetConfiguredReleaseChannel(), cancellationToken);

    public static Task<AppUpdateInfo> CheckForUpdatesAsync(string? targetChannel, CancellationToken cancellationToken = default) =>
        CheckForUpdatesInternalAsync(targetChannel, cancellationToken);

    internal static async Task<AppUpdateInfo> CheckForUpdatesInternalAsync(
        string? targetChannel,
        CancellationToken cancellationToken = default,
        HttpClient? httpClientOverride = null,
        bool? isDevelopmentDeviceOverride = null,
        Version? currentVersionOverride = null,
        bool? isNetworkAvailableOverride = null)
    {
        cancellationToken.ThrowIfCancellationRequested();

        string installedChannel = GetCurrentReleaseChannel();
        string resolvedChannel = NormalizeReleaseChannel(targetChannel);
        bool isBetaTarget = string.Equals(resolvedChannel, BetaChannelName, StringComparison.OrdinalIgnoreCase);
        bool isChannelSwitchRequest = !string.Equals(resolvedChannel, installedChannel, StringComparison.OrdinalIgnoreCase);

        var result = new AppUpdateInfo
        {
            DeviceArchitecture = RuntimeInformation.ProcessArchitecture.ToString(),
            IsDevelopmentDevice = isDevelopmentDeviceOverride ?? IsDevelopmentDevice,
            Channel = resolvedChannel,
            InstalledChannel = installedChannel
        };

        // 1. Determine Current Version & Package Model
        Version currentVersion;
        if (currentVersionOverride != null)
        {
            currentVersion = currentVersionOverride;
            result.CurrentVersion = FormatDisplayVersion(currentVersion);
            result.IsPackaged = IsCurrentProcessPackaged();
        }
        else
        {
            try
            {
                var packageVersion = Package.Current.Id.Version;
                currentVersion = new Version(packageVersion.Major, packageVersion.Minor, packageVersion.Build, packageVersion.Revision);
                result.CurrentVersion = FormatDisplayVersion(currentVersion);
                result.IsPackaged = true;
            }
            catch
            {
                result.IsPackaged = false;
                var asmVer = Assembly.GetExecutingAssembly().GetName().Version;
                currentVersion = asmVer ?? new Version(1, 0, 1, 0);
                result.CurrentVersion = FormatDisplayVersion(currentVersion);
            }
        }

        // 2. Check network connectivity on device
        bool hasNetwork = isNetworkAvailableOverride ?? System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable();
        if (!hasNetwork)
        {
            result.CheckSucceeded = false;
            result.StatusMessage = "No active network connection detected on device.";
            PublishCheckResult(result);
            return result;
        }

        HttpClient client = httpClientOverride ?? _httpClient;
        bool primarySucceeded = false;

        // 3. Stable channel primary check: .appinstaller XML (gh-pages publishes main/Stable only)
        if (!isBetaTarget)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(TimeSpan.FromSeconds(5));
                using var response = await client.GetAsync(AppInstallerUrl, cts.Token).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    string xmlContent = await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                    var doc = XDocument.Parse(xmlContent);
                    var rootElement = doc.Root;

                    if (rootElement != null && rootElement.Name.LocalName == "AppInstaller")
                    {
                        foreach (var element in rootElement.Elements())
                        {
                            if (element.Name.LocalName is "MainBundle" or "MainPackage")
                            {
                                var uriAttr = element.Attribute("Uri");
                                if (uriAttr != null && !string.IsNullOrWhiteSpace(uriAttr.Value))
                                {
                                    result.DownloadUri = uriAttr.Value;
                                }
                            }
                        }

                        var versionAttr = rootElement.Attribute("Version");
                        if (versionAttr != null && TryParseVersion(versionAttr.Value, out var latestVersion) && latestVersion != null)
                        {
                            ApplyVersionAndSwitchState(result, latestVersion, currentVersion, isChannelSwitchRequest);
                            result.CheckSucceeded = true;
                            primarySucceeded = true;
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                System.Diagnostics.Debug.WriteLine("[UpdateService] Primary appinstaller check timed out, falling back to GitHub API.");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[UpdateService] Primary appinstaller check failed: {ex.Message}");
            }
        }

        // 4. GitHub Releases API check (primary for Beta pre-releases, fallback for Stable)
        if (!primarySucceeded && !cancellationToken.IsCancellationRequested)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(TimeSpan.FromSeconds(6));
                string apiUrl = isBetaTarget ? GitHubAllReleasesApiUrl : GitHubReleasesApiUrl;
                using var request = new HttpRequestMessage(HttpMethod.Get, apiUrl);
                request.Headers.Accept.Add(new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("application/vnd.github.v3+json"));

                using var response = await client.SendAsync(request, cts.Token).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    using var stream = await response.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
                    using var jsonDoc = await System.Text.Json.JsonDocument.ParseAsync(stream, cancellationToken: cts.Token).ConfigureAwait(false);
                    var root = jsonDoc.RootElement;

                    if (isBetaTarget)
                    {
                        result.CheckSucceeded = true;
                        if (root.ValueKind == System.Text.Json.JsonValueKind.Array &&
                            TryFindLatestBetaRelease(root, out var betaRelease))
                        {
                            PopulateReleaseFromJsonElement(betaRelease, result, currentVersion, isChannelSwitchRequest);
                        }
                    }
                    else if (root.ValueKind == System.Text.Json.JsonValueKind.Object)
                    {
                        PopulateReleaseFromJsonElement(root, result, currentVersion, isChannelSwitchRequest);
                    }
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                System.Diagnostics.Debug.WriteLine("[UpdateService] Fallback GitHub API check timed out.");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[UpdateService] Fallback GitHub API check failed: {ex.Message}");
            }
        }

        // 5. Final Status Message (Conforms to special handling for authoring device)
        if (result.CheckSucceeded)
        {
            if (result.IsDevelopmentDevice)
            {
                result.StatusMessage = !string.IsNullOrEmpty(result.LatestVersion)
                    ? $"Authoring Device: Local build (v{result.CurrentVersion}). Published {resolvedChannel} release is v{result.LatestVersion}."
                    : $"Authoring Device: Local build (v{result.CurrentVersion}). No {resolvedChannel} releases published.";
            }
            else if (result.IsChannelSwitch)
            {
                result.StatusMessage = result.IsDowngradeRequired
                    ? $"Switch to {resolvedChannel}: v{result.LatestVersion} (older than v{result.CurrentVersion}; App Installer may require reinstalling)"
                    : $"Switch to {resolvedChannel}: v{result.LatestVersion} available";
            }
            else if (string.IsNullOrEmpty(result.LatestVersion))
            {
                result.StatusMessage = $"No {resolvedChannel} builds are currently published.";
            }
            else
            {
                result.StatusMessage = result.IsUpdateAvailable
                    ? $"Update available ({resolvedChannel}): v{result.LatestVersion}"
                    : $"No Updates: Current version v{result.CurrentVersion} ({resolvedChannel}) is up to date.";
            }
        }
        else
        {
            result.StatusMessage = result.IsDevelopmentDevice
                ? $"Authoring Device: Local build (v{result.CurrentVersion}). Unable to reach update servers."
                : "Unable to reach update servers. Please try again later.";
        }

        PublishCheckResult(result);
        return result;
    }

    private static bool TryFindLatestBetaRelease(System.Text.Json.JsonElement releasesArray, out System.Text.Json.JsonElement betaRelease)
    {
        foreach (var entry in releasesArray.EnumerateArray())
        {
            if (entry.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
            if (entry.TryGetProperty("draft", out var draftProp) && draftProp.ValueKind == System.Text.Json.JsonValueKind.True) continue;

            bool isPre = entry.TryGetProperty("prerelease", out var preProp) && preProp.ValueKind == System.Text.Json.JsonValueKind.True;
            string tag = entry.TryGetProperty("tag_name", out var tagProp) ? (tagProp.GetString() ?? string.Empty) : string.Empty;
            if (isPre || tag.Contains("-beta", StringComparison.OrdinalIgnoreCase))
            {
                betaRelease = entry;
                return true;
            }
        }

        betaRelease = default;
        return false;
    }

    private static void PopulateReleaseFromJsonElement(
        System.Text.Json.JsonElement root,
        AppUpdateInfo result,
        Version currentVersion,
        bool isChannelSwitchRequest)
    {
        if (root.TryGetProperty("name", out var nameProp))
        {
            result.ReleaseTitle = nameProp.GetString() ?? string.Empty;
        }

        if (root.TryGetProperty("body", out var bodyProp))
        {
            result.ReleaseNotes = bodyProp.GetString() ?? string.Empty;
        }

        if (root.TryGetProperty("published_at", out var pubProp) && pubProp.TryGetDateTimeOffset(out var pubDate))
        {
            result.PublishedAt = pubDate;
        }

        if (root.TryGetProperty("assets", out var assetsProp) && assetsProp.ValueKind == System.Text.Json.JsonValueKind.Array)
        {
            string? archMsixUri = null;
            foreach (var asset in assetsProp.EnumerateArray())
            {
                if (asset.TryGetProperty("name", out var assetNameProp) &&
                    asset.TryGetProperty("browser_download_url", out var downloadUrlProp))
                {
                    string name = assetNameProp.GetString() ?? string.Empty;
                    string uri = downloadUrlProp.GetString() ?? string.Empty;
                    if (name.EndsWith(".msixbundle", StringComparison.OrdinalIgnoreCase) ||
                        name.EndsWith(".appinstaller", StringComparison.OrdinalIgnoreCase))
                    {
                        result.DownloadUri = uri;
                        break;
                    }

                    if (archMsixUri == null &&
                        name.EndsWith(".msix", StringComparison.OrdinalIgnoreCase) &&
                        name.Contains(result.DeviceArchitecture, StringComparison.OrdinalIgnoreCase))
                    {
                        archMsixUri = uri;
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(result.DownloadUri) && !string.IsNullOrWhiteSpace(archMsixUri))
            {
                result.DownloadUri = archMsixUri;
            }
        }

        if (root.TryGetProperty("tag_name", out var tagProp))
        {
            string tagName = tagProp.GetString() ?? string.Empty;
            if (TryParseVersion(tagName, out var latestVersion) && latestVersion != null)
            {
                ApplyVersionAndSwitchState(result, latestVersion, currentVersion, isChannelSwitchRequest);
                result.CheckSucceeded = true;
            }
        }
    }

    private static void ApplyVersionAndSwitchState(
        AppUpdateInfo result,
        Version latestVersion,
        Version currentVersion,
        bool isChannelSwitchRequest)
    {
        result.LatestVersion = FormatDisplayVersion(latestVersion);
        bool hasNewerVersion = latestVersion > currentVersion;
        bool canSwitchChannel = isChannelSwitchRequest && !string.IsNullOrWhiteSpace(result.DownloadUri);
        result.IsChannelSwitch = canSwitchChannel;
        result.IsDowngradeRequired = canSwitchChannel && latestVersion < currentVersion;
        result.IsUpdateAvailable = hasNewerVersion || canSwitchChannel;
    }

    private static void PublishCheckResult(AppUpdateInfo result)
    {
        LastCheckResult = result;
        try
        {
            UpdateChecked?.Invoke(result);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[UpdateService] UpdateChecked listener failed: {ex.Message}");
        }
    }

    internal static bool IsMeteredConnection()
    {
        try
        {
            var profile = Windows.Networking.Connectivity.NetworkInformation.GetInternetConnectionProfile();
            var cost = profile?.GetConnectionCost()?.NetworkCostType;
            return cost == Windows.Networking.Connectivity.NetworkCostType.Fixed ||
                   cost == Windows.Networking.Connectivity.NetworkCostType.Variable;
        }
        catch
        {
            return false;
        }
    }

    internal static bool ShouldRunScheduledAutoCheck(DateTimeOffset? nowUtc = null, DateTimeOffset? lastCheckedUtcOverride = null)
    {
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        var last = lastCheckedUtcOverride ?? GetLastAutoCheckUtc();
        if (!last.HasValue) return true;
        return now - last.Value >= AutoCheckMinimumInterval;
    }

    internal static DateTimeOffset? GetLastAutoCheckUtc()
    {
        try
        {
            if (IsCurrentProcessPackaged())
            {
                var values = Windows.Storage.ApplicationData.Current.LocalSettings.Values;
                if (values.TryGetValue(LastAutoUpdateCheckTicksKey, out var raw) && raw is long ticks && ticks > 0)
                {
                    return new DateTimeOffset(ticks, TimeSpan.Zero);
                }
                return null;
            }

            string file = Path.Combine(GetUpdateDownloadDirectory(), "last_auto_check_utc.txt");
            if (File.Exists(file) && long.TryParse(File.ReadAllText(file).Trim(), out long fileTicks) && fileTicks > 0)
            {
                return new DateTimeOffset(fileTicks, TimeSpan.Zero);
            }
        }
        catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }

        return null;
    }

    internal static void RecordAutoCheckUtc(DateTimeOffset? checkedAtUtc = null)
    {
        long ticks = (checkedAtUtc ?? DateTimeOffset.UtcNow).UtcTicks;
        try
        {
            if (IsCurrentProcessPackaged())
            {
                Windows.Storage.ApplicationData.Current.LocalSettings.Values[LastAutoUpdateCheckTicksKey] = ticks;
                return;
            }

            string dir = GetUpdateDownloadDirectory();
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "last_auto_check_utc.txt"), ticks.ToString());
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    public static async Task<UpdatePipelineHealthReport> RunPipelineHealthCheckAsync()
    {
        var report = new UpdatePipelineHealthReport
        {
            DeviceArchitecture = RuntimeInformation.ProcessArchitecture.ToString(),
            OsVersion = Environment.OSVersion.VersionString,
            DiagnosticLogs = []
        };

        report.DiagnosticLogs.Add($"[Device] Architecture: {report.DeviceArchitecture}, OS: {report.OsVersion}");

        // 1. Packaged vs Unpackaged detection
        try
        {
            var pkgVer = Package.Current.Id.Version;
            report.CurrentVersion = $"{pkgVer.Major}.{pkgVer.Minor}.{pkgVer.Build}.{pkgVer.Revision}";
            report.IsPackaged = true;
            report.DiagnosticLogs.Add($"[Package] Execution model: Packaged (MSIX). Version: {report.CurrentVersion}");
        }
        catch (Exception ex)
        {
            report.IsPackaged = false;
            var asmVer = Assembly.GetExecutingAssembly().GetName().Version;
            report.CurrentVersion = asmVer?.ToString() ?? "1.0.1.0";
            report.DiagnosticLogs.Add($"[Package] Execution model: Unpackaged. Version: {report.CurrentVersion}. ({ex.Message})");
        }

        // 2. Network Interface Check
        report.IsNetworkAvailable = System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable();
        report.DiagnosticLogs.Add($"[Network] Network available: {report.IsNetworkAvailable}");

        if (!report.IsNetworkAvailable)
        {
            report.Summary = "Device has no active network connection.";
            report.IsHealthy = false;
            return report;
        }

        // 3. Primary Endpoint Probe (.appinstaller)
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var resp = await _httpClient.GetAsync(AppInstallerUrl, cts.Token);
            sw.Stop();
            report.PrimaryEndpointStatusCode = (int)resp.StatusCode;
            report.PrimaryEndpointResponseMs = sw.Elapsed.TotalMilliseconds;
            report.IsPrimaryEndpointReachable = resp.IsSuccessStatusCode;
            report.DiagnosticLogs.Add($"[Primary Endpoint] GET {AppInstallerUrl} => HTTP {report.PrimaryEndpointStatusCode} ({report.PrimaryEndpointResponseMs:F0}ms)");

            if (resp.IsSuccessStatusCode)
            {
                string xml = await resp.Content.ReadAsStringAsync(cts.Token);
                var doc = XDocument.Parse(xml);
                var root = doc.Root;
                if (root != null && root.Name.LocalName == "AppInstaller")
                {
                    report.IsAppInstallerXmlValid = true;
                    var verAttr = root.Attribute("Version");
                    if (verAttr != null)
                    {
                        report.LatestVersion = verAttr.Value;
                    }

                    foreach (var elem in root.Elements())
                    {
                        if (elem.Name.LocalName is "MainBundle" or "MainPackage")
                        {
                            report.TargetBundleUri = elem.Attribute("Uri")?.Value ?? string.Empty;
                        }
                    }
                    report.DiagnosticLogs.Add($"[AppInstaller XML] Valid XML. Version: {report.LatestVersion}, TargetBundle: {report.TargetBundleUri}");
                }
            }
        }
        catch (Exception ex)
        {
            sw.Stop();
            report.DiagnosticLogs.Add($"[Primary Endpoint] Failed: {ex.Message}");
        }

        // 4. Bundle Download URI Accessibility Check (HEAD / redirect test)
        if (!string.IsNullOrWhiteSpace(report.TargetBundleUri))
        {
            try
            {
                sw.Restart();
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                using var req = new HttpRequestMessage(HttpMethod.Head, report.TargetBundleUri);
                using var resp = await _httpClient.SendAsync(req, cts.Token);
                sw.Stop();
                report.IsBundleDownloadUriAccessible = resp.IsSuccessStatusCode ||
                                                       resp.StatusCode == System.Net.HttpStatusCode.Found ||
                                                       resp.StatusCode == System.Net.HttpStatusCode.MovedPermanently;
                if (resp.Content.Headers.ContentLength.HasValue)
                {
                    report.BundleSizeBytes = resp.Content.Headers.ContentLength.Value;
                }
                report.DiagnosticLogs.Add($"[Bundle Download URI] HEAD {report.TargetBundleUri} => HTTP {(int)resp.StatusCode} ({sw.Elapsed.TotalMilliseconds:F0}ms, Size: {report.BundleSizeBytes} bytes)");
            }
            catch (Exception ex)
            {
                report.DiagnosticLogs.Add($"[Bundle Download URI] HEAD probe failed: {ex.Message}");
            }
        }

        // 5. Fallback Endpoint Probe (GitHub Releases API)
        try
        {
            sw.Restart();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var req = new HttpRequestMessage(HttpMethod.Get, GitHubReleasesApiUrl);
            req.Headers.Accept.Add(new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("application/vnd.github.v3+json"));
            using var resp = await _httpClient.SendAsync(req, cts.Token);
            sw.Stop();
            report.FallbackEndpointStatusCode = (int)resp.StatusCode;
            report.FallbackEndpointResponseMs = sw.Elapsed.TotalMilliseconds;
            report.IsFallbackEndpointReachable = resp.IsSuccessStatusCode;
            report.DiagnosticLogs.Add($"[Fallback API] GET {GitHubReleasesApiUrl} => HTTP {report.FallbackEndpointStatusCode} ({report.FallbackEndpointResponseMs:F0}ms)");
        }
        catch (Exception ex)
        {
            sw.Stop();
            report.DiagnosticLogs.Add($"[Fallback API] Probe failed: {ex.Message}");
        }

        // 6. Overall Health Evaluation
        report.IsHealthy = (report.IsPrimaryEndpointReachable && report.IsAppInstallerXmlValid) || report.IsFallbackEndpointReachable;
        if (TryParseVersion(report.CurrentVersion, out var curVer) && TryParseVersion(report.LatestVersion, out var latVer) && curVer != null && latVer != null)
        {
            report.IsUpdateAvailable = latVer > curVer;
        }

        report.Summary = report.IsHealthy
            ? (report.IsUpdateAvailable
                ? $"Update Pipeline Healthy: Update available (v{report.LatestVersion} > v{report.CurrentVersion}) for device architecture {report.DeviceArchitecture}."
                : $"Update Pipeline Healthy: No Updates available for device architecture {report.DeviceArchitecture} (v{report.CurrentVersion} is current).")
            : "Update Pipeline Degraded: Unable to verify update manifests from primary or fallback endpoints.";

        report.DiagnosticLogs.Add($"[Summary] {report.Summary}");
        return report;
    }

    private const string ExpectedSignerThumbprint = "9BA44958B5874C2D566CC281F1F1634A6BBD5207";
    private static readonly HashSet<string> TrustedUpdateHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "github.com",
        "api.github.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com",
        "trailblazer-99.github.io"
    };

    private static string GetUpdateDownloadDirectory()
    {
        try
        {
            return Windows.Storage.ApplicationData.Current.TemporaryFolder.Path;
        }
        catch
        {
            // Use a per-user directory instead of shared %TEMP% when running unpackaged.
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LumiereMediaPlayer",
                "Updates");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static void CleanStaleUpdatePackages()
    {
        try
        {
            string downloadDir = GetUpdateDownloadDirectory();
            if (Directory.Exists(downloadDir))
            {
                var files = Directory.GetFiles(downloadDir, "*.msixbundle")
                    .Concat(Directory.GetFiles(downloadDir, "*.msix"))
                    .Concat(Directory.GetFiles(downloadDir, "*.appinstaller"))
                    .Concat(Directory.GetFiles(downloadDir, "*.msixbundle.tmp"))
                    .Concat(Directory.GetFiles(downloadDir, "*.msix.tmp"))
                    .Concat(Directory.GetFiles(downloadDir, "*.appinstaller.tmp"))
                    .Concat(Directory.GetFiles(downloadDir, "LumiereUpdate*.*"))
                    .Distinct(StringComparer.OrdinalIgnoreCase);

                foreach (var file in files)
                {
                    try
                    {
                        var info = new FileInfo(file);
                        if (DateTime.UtcNow - info.LastWriteTimeUtc > TimeSpan.FromMinutes(30))
                        {
                            File.Delete(file);
                        }
                    }
                    catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private static void DeleteFileQuietly(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    public static bool IsSafeUpdateUri(string? rawUri, out Uri? parsedUri)
    {
        parsedUri = null;
        if (string.IsNullOrWhiteSpace(rawUri)) return false;
        if (!Uri.TryCreate(rawUri.Trim(), UriKind.Absolute, out var uri)) return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
        parsedUri = uri;
        return true;
    }

    internal static bool IsTrustedUpdateHost(Uri uri) =>
        uri != null &&
        string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
        TrustedUpdateHosts.Contains(uri.Host);

    internal static bool ValidateDownloadedPackageIntegrity(string filePath, string? expectedPackagePath = null)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return false;
            if (new FileInfo(filePath).Length <= 0) return false;

            string effectivePath = !string.IsNullOrWhiteSpace(expectedPackagePath) ? expectedPackagePath : filePath;
            string extension = Path.GetExtension(effectivePath);

            if (extension.Equals(".appinstaller", StringComparison.OrdinalIgnoreCase))
            {
                var doc = XDocument.Load(filePath);
                var root = doc.Root;
                if (root == null || root.Name.LocalName != "AppInstaller") return false;
                bool foundMain = false;
                foreach (var elem in root.Elements())
                {
                    if (elem.Name.LocalName is "MainBundle" or "MainPackage")
                    {
                        var uriAttr = elem.Attribute("Uri")?.Value;
                        if (!IsSafeUpdateUri(uriAttr, out _)) return false;
                        foundMain = true;
                    }
                    else if (elem.Name.LocalName == "Dependencies")
                    {
                        foreach (var dep in elem.Elements())
                        {
                            var depUri = dep.Attribute("Uri")?.Value;
                            if (!string.IsNullOrWhiteSpace(depUri) && !IsSafeUpdateUri(depUri, out _))
                            {
                                return false;
                            }
                        }
                    }
                }
                return foundMain;
            }

            if (extension.Equals(".msixbundle", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".msix", StringComparison.OrdinalIgnoreCase))
            {
                using var archive = System.IO.Compression.ZipFile.OpenRead(filePath);
                bool hasSignature = archive.Entries.Any(e => e.FullName.Equals("AppxSignature.p7x", StringComparison.OrdinalIgnoreCase));
                bool hasBlockMap = archive.Entries.Any(e => e.FullName.Equals("AppxBlockMap.xml", StringComparison.OrdinalIgnoreCase));
                return hasSignature && hasBlockMap;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[UpdateService] Package integrity validation failed: {ex.Message}");
        }

        return false;
    }

    public static async Task<bool> InstallUpdateAsync(
        string? directDownloadUri = null,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var result = await InstallUpdateDetailedAsync(directDownloadUri, progress, cancellationToken).ConfigureAwait(false);
        return result.Succeeded;
    }

    public static Task<UpdateInstallResult> InstallUpdateDetailedAsync(
        string? directDownloadUri = null,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default) =>
        InstallUpdateInternalAsync(directDownloadUri, progress, cancellationToken);

    internal static async Task<UpdateInstallResult> InstallUpdateInternalAsync(
        string? directDownloadUri = null,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default,
        HttpClient? httpClientOverride = null,
        Func<string, bool, CancellationToken, Task<UpdateInstallOutcome>>? packageLauncherOverride = null,
        string? downloadDirectoryOverride = null)
    {
        if (string.IsNullOrWhiteSpace(downloadDirectoryOverride))
        {
            CleanStaleUpdatePackages();
        }

        string targetUri = !string.IsNullOrWhiteSpace(directDownloadUri)
            ? directDownloadUri
            : (!string.IsNullOrWhiteSpace(LastCheckResult?.DownloadUri) ? LastCheckResult.DownloadUri : GitHubReleasesUrl);

        if (!IsSafeUpdateUri(targetUri, out var safeTargetUri) || safeTargetUri == null)
        {
            Debug.WriteLine($"[UpdateService] Rejected non-HTTPS update URI: {targetUri}");
            return new UpdateInstallResult
            {
                Succeeded = false,
                Outcome = UpdateInstallOutcome.Failed,
                StatusMessage = "Update URL is invalid or insecure."
            };
        }

        if (httpClientOverride == null && !IsTrustedUpdateHost(safeTargetUri))
        {
            Debug.WriteLine($"[UpdateService] Rejected untrusted update host: {safeTargetUri.Host}");
            return new UpdateInstallResult
            {
                Succeeded = false,
                Outcome = UpdateInstallOutcome.Failed,
                StatusMessage = "Update host is not trusted."
            };
        }

        string pathWithoutQuery = safeTargetUri.AbsolutePath;
        bool isPackageFile = pathWithoutQuery.EndsWith(".msixbundle", StringComparison.OrdinalIgnoreCase) ||
                             pathWithoutQuery.EndsWith(".msix", StringComparison.OrdinalIgnoreCase) ||
                             pathWithoutQuery.EndsWith(".appinstaller", StringComparison.OrdinalIgnoreCase);

        if (isPackageFile)
        {
            string? localPackagePath = BuildSafeLocalPackagePath(safeTargetUri, downloadDirectoryOverride);
            if (localPackagePath == null)
            {
                return new UpdateInstallResult
                {
                    Succeeded = false,
                    Outcome = UpdateInstallOutcome.Failed,
                    StatusMessage = "Invalid update package filename."
                };
            }

            HttpClient downloadClient = httpClientOverride ?? _downloadHttpClient;

            bool ready = await TryReuseValidCachedPackageAsync(downloadClient, safeTargetUri, localPackagePath, cancellationToken).ConfigureAwait(false);
            if (ready)
            {
                progress?.Report(100.0);
            }
            else
            {
                var downloadResult = await DownloadAndStagePackageAsync(
                    downloadClient, safeTargetUri, localPackagePath, progress, cancellationToken).ConfigureAwait(false);

                if (!downloadResult.Succeeded)
                {
                    return downloadResult;
                }
            }

            bool isPackaged = IsCurrentProcessPackaged();
            UpdateInstallOutcome launchOutcome = packageLauncherOverride != null
                ? await packageLauncherOverride(localPackagePath, isPackaged, cancellationToken).ConfigureAwait(false)
                : await TryInstallOrLaunchPackageAsync(localPackagePath, isPackaged, cancellationToken).ConfigureAwait(false);

            if (launchOutcome == UpdateInstallOutcome.InstalledInApp)
            {
                return new UpdateInstallResult
                {
                    Succeeded = true,
                    Outcome = UpdateInstallOutcome.InstalledInApp,
                    StatusMessage = "Installing update..."
                };
            }

            if (launchOutcome == UpdateInstallOutcome.InstallerLaunched)
            {
                return new UpdateInstallResult
                {
                    Succeeded = true,
                    Outcome = UpdateInstallOutcome.InstallerLaunched,
                    StatusMessage = "Windows App Installer opened — click Update to finish installing."
                };
            }

            if (launchOutcome == UpdateInstallOutcome.Cancelled || cancellationToken.IsCancellationRequested)
            {
                return new UpdateInstallResult
                {
                    Succeeded = false,
                    Outcome = UpdateInstallOutcome.Cancelled,
                    StatusMessage = "Update cancelled."
                };
            }
        }

        // Fallback: If target is a web release page or local installer handoff failed, open HTTPS URI in browser on the UI thread
        try
        {
            bool browserLaunched = await InvokeOnUiThreadAsync(
                () => Windows.System.Launcher.LaunchUriAsync(safeTargetUri).AsTask()).ConfigureAwait(false);

            return browserLaunched
                ? new UpdateInstallResult
                {
                    Succeeded = true,
                    Outcome = UpdateInstallOutcome.BrowserFallbackLaunched,
                    StatusMessage = "Opened update download in browser. Run the downloaded installer to update."
                }
                : new UpdateInstallResult
                {
                    Succeeded = false,
                    Outcome = UpdateInstallOutcome.Failed,
                    StatusMessage = "Unable to launch installer or browser. Try downloading from GitHub Releases."
                };
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[UpdateService] Browser fallback failed: {ex.Message}");
            return new UpdateInstallResult
            {
                Succeeded = false,
                Outcome = UpdateInstallOutcome.Failed,
                StatusMessage = $"Unable to launch installer: {ex.Message}"
            };
        }
    }

    private static string? BuildSafeLocalPackagePath(Uri packageUri, string? downloadDirectoryOverride)
    {
        string downloadDir = Path.GetFullPath(
            !string.IsNullOrWhiteSpace(downloadDirectoryOverride) ? downloadDirectoryOverride : GetUpdateDownloadDirectory());
        Directory.CreateDirectory(downloadDir);

        string fileName = Path.GetFileName(packageUri.LocalPath);
        foreach (char c in Path.GetInvalidFileNameChars())
        {
            fileName = fileName.Replace(c, '_');
        }
        if (string.IsNullOrWhiteSpace(fileName) || fileName.Contains(".."))
        {
            fileName = "LumiereUpdate.msixbundle";
        }

        string localPackagePath = Path.GetFullPath(Path.Combine(downloadDir, fileName));
        if (!localPackagePath.StartsWith(downloadDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(Path.GetDirectoryName(localPackagePath), downloadDir.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return localPackagePath;
    }

    private static async Task<bool> TryReuseValidCachedPackageAsync(
        HttpClient client,
        Uri safeTargetUri,
        string localPackagePath,
        CancellationToken cancellationToken)
    {
        if (!ValidateDownloadedPackageIntegrity(localPackagePath, localPackagePath))
        {
            return false;
        }

        try
        {
            long localLength = new FileInfo(localPackagePath).Length;
            using var headCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            headCts.CancelAfter(TimeSpan.FromSeconds(10));
            using var req = new HttpRequestMessage(HttpMethod.Head, safeTargetUri);
            using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, headCts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return false;
            }

            long? remoteLength = resp.Content.Headers.ContentLength;
            return remoteLength.HasValue && remoteLength.Value > 0 && localLength == remoteLength.Value;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            Debug.WriteLine($"[UpdateService] Cached package verification skipped: {ex.Message}");
            return false;
        }
    }

    private static async Task<UpdateInstallResult> DownloadAndStagePackageAsync(
        HttpClient client,
        Uri safeTargetUri,
        string localPackagePath,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        string tempPackagePath = localPackagePath + ".tmp";
        DeleteFileQuietly(tempPackagePath);

        try
        {
            using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            headerCts.CancelAfter(DownloadHeaderTimeout);

            using var response = await client.GetAsync(
                safeTargetUri, HttpCompletionOption.ResponseHeadersRead, headerCts.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            long? totalBytes = response.Content.Headers.ContentLength;
            using var contentStream = await response.Content.ReadAsStreamAsync(headerCts.Token).ConfigureAwait(false);
            using (var fileStream = new FileStream(tempPackagePath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                byte[] buffer = new byte[81920];
                long totalRead = 0;
                int lastReportedPercent = -1;

                progress?.Report(0.0);

                while (true)
                {
                    using var readCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    readCts.CancelAfter(DownloadReadTimeout);

                    int bytesRead = await contentStream.ReadAsync(buffer, 0, buffer.Length, readCts.Token).ConfigureAwait(false);
                    if (bytesRead <= 0)
                    {
                        break;
                    }

                    await fileStream.WriteAsync(buffer, 0, bytesRead, cancellationToken).ConfigureAwait(false);
                    totalRead += bytesRead;

                    if (totalBytes.HasValue && totalBytes.Value > 0)
                    {
                        double rawPct = Math.Min(99.0, (double)totalRead / totalBytes.Value * 100.0);
                        int wholePct = (int)rawPct;
                        if (wholePct > lastReportedPercent)
                        {
                            lastReportedPercent = wholePct;
                            progress?.Report(wholePct);
                        }
                    }
                }
            }

            if (!ValidateDownloadedPackageIntegrity(tempPackagePath, localPackagePath))
            {
                Debug.WriteLine("[UpdateService] Downloaded update package failed structural/signature validation.");
                DeleteFileQuietly(tempPackagePath);
                return new UpdateInstallResult
                {
                    Succeeded = false,
                    Outcome = UpdateInstallOutcome.Failed,
                    StatusMessage = "Downloaded update package failed integrity check. Please try again."
                };
            }

            File.Move(tempPackagePath, localPackagePath, overwrite: true);
            progress?.Report(100.0);

            return new UpdateInstallResult
            {
                Succeeded = true,
                Outcome = UpdateInstallOutcome.InstallerLaunched
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            DeleteFileQuietly(tempPackagePath);
            return new UpdateInstallResult
            {
                Succeeded = false,
                Outcome = UpdateInstallOutcome.Cancelled,
                StatusMessage = "Update cancelled."
            };
        }
        catch (OperationCanceledException)
        {
            DeleteFileQuietly(tempPackagePath);
            Debug.WriteLine("[UpdateService] In-app package download timed out waiting for server data.");
            return new UpdateInstallResult
            {
                Succeeded = false,
                Outcome = UpdateInstallOutcome.Failed,
                StatusMessage = "Download timed out. Check your connection and try again."
            };
        }
        catch (Exception ex)
        {
            DeleteFileQuietly(tempPackagePath);
            Debug.WriteLine($"[UpdateService] In-app package download failed: {ex.Message}");
            return new UpdateInstallResult
            {
                Succeeded = false,
                Outcome = UpdateInstallOutcome.Failed,
                StatusMessage = "Unable to download update package. Check your connection and try again."
            };
        }
    }

    private static bool VerifyPackageSignatureAndThumbprint(string packagePath)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        const uint CERT_E_UNTRUSTEDROOT = 0x800B0109;
        uint trustStatus = CheckAuthenticodeTrust(packagePath);
        if (trustStatus != 0 && trustStatus != CERT_E_UNTRUSTEDROOT)
        {
            return false;
        }

        try
        {
            using var archive = System.IO.Compression.ZipFile.OpenRead(packagePath);
            var sigEntry = archive.Entries.FirstOrDefault(e => e.FullName.Equals("AppxSignature.p7x", StringComparison.OrdinalIgnoreCase));
            if (sigEntry == null || sigEntry.Length <= 4 || sigEntry.Length > 2 * 1024 * 1024)
            {
                return false;
            }

            using var entryStream = sigEntry.Open();
            using var ms = new MemoryStream();
            entryStream.CopyTo(ms);
            byte[] raw = ms.ToArray();
            // AppxSignature.p7x starts with the 4-byte "PKCX" magic header before the DER PKCS#7 blob.
            byte[] pkcs7 = raw.Length > 4 && raw[0] == (byte)'P' && raw[1] == (byte)'K' && raw[2] == (byte)'C' && raw[3] == (byte)'X'
                ? raw[4..]
                : raw;

            var thumbprints = ExtractPkcs7CertificateThumbprints(pkcs7);
            if (trustStatus == 0)
            {
                return thumbprints.Count > 0;
            }

            // Self-signed cert path: require the single embedded signer cert to match the pinned Lumiere thumbprint.
            return thumbprints.Count == 1 &&
                   string.Equals(thumbprints[0], ExpectedSignerThumbprint, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[UpdateService] Signature thumbprint check failed: {ex.Message}");
            return false;
        }
    }

    private static List<string> ExtractPkcs7CertificateThumbprints(byte[] pkcs7Bytes)
    {
        var thumbprints = new List<string>();
        IntPtr rawPtr = Marshal.AllocHGlobal(pkcs7Bytes.Length);
        IntPtr blobPtr = IntPtr.Zero;
        IntPtr certStore = IntPtr.Zero;
        IntPtr cryptMsg = IntPtr.Zero;
        try
        {
            Marshal.Copy(pkcs7Bytes, 0, rawPtr, pkcs7Bytes.Length);
            var blob = new CryptoApiBlob { cbData = (uint)pkcs7Bytes.Length, pbData = rawPtr };
            blobPtr = Marshal.AllocHGlobal(Marshal.SizeOf<CryptoApiBlob>());
            Marshal.StructureToPtr(blob, blobPtr, false);

            const uint CERT_QUERY_OBJECT_BLOB = 2;
            const uint CERT_QUERY_CONTENT_FLAG_PKCS7_SIGNED = 1 << 8;
            const uint CERT_QUERY_CONTENT_FLAG_PKCS7_SIGNED_EMBED = 1 << 10;
            const uint CERT_QUERY_FORMAT_FLAG_BINARY = 1 << 1;

            if (!CryptQueryObject(
                CERT_QUERY_OBJECT_BLOB,
                blobPtr,
                CERT_QUERY_CONTENT_FLAG_PKCS7_SIGNED | CERT_QUERY_CONTENT_FLAG_PKCS7_SIGNED_EMBED,
                CERT_QUERY_FORMAT_FLAG_BINARY,
                0,
                out _,
                out _,
                out _,
                out certStore,
                out cryptMsg,
                out _))
            {
                return thumbprints;
            }

            IntPtr ctxPtr = IntPtr.Zero;
            while ((ctxPtr = CertEnumCertificatesInStore(certStore, ctxPtr)) != IntPtr.Zero)
            {
                var ctx = Marshal.PtrToStructure<CertContext>(ctxPtr);
                if (ctx.pbCertEncoded != IntPtr.Zero && ctx.cbCertEncoded > 0 && ctx.cbCertEncoded < 128 * 1024)
                {
                    byte[] der = new byte[ctx.cbCertEncoded];
                    Marshal.Copy(ctx.pbCertEncoded, der, 0, der.Length);
                    using var cert = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadCertificate(der);
                    thumbprints.Add(cert.Thumbprint);
                }
            }
        }
        finally
        {
            if (certStore != IntPtr.Zero) CertCloseStore(certStore, 0);
            if (cryptMsg != IntPtr.Zero) CryptMsgClose(cryptMsg);
            if (blobPtr != IntPtr.Zero) Marshal.FreeHGlobal(blobPtr);
            Marshal.FreeHGlobal(rawPtr);
        }

        return thumbprints;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CryptoApiBlob
    {
        public uint cbData;
        public IntPtr pbData;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CertContext
    {
        public uint dwCertEncodingType;
        public IntPtr pbCertEncoded;
        public uint cbCertEncoded;
        public IntPtr pCertInfo;
        public IntPtr hCertStore;
    }

    [DllImport("crypt32.dll", SetLastError = true)]
    private static extern bool CryptQueryObject(
        uint dwObjectType,
        IntPtr pvObject,
        uint dwExpectedContentTypeFlags,
        uint dwExpectedFormatTypeFlags,
        uint dwFlags,
        out uint pdwMsgAndCertEncodingType,
        out uint pdwContentType,
        out uint pdwFormatType,
        out IntPtr phCertStore,
        out IntPtr phMsg,
        out IntPtr ppvContext);

    [DllImport("crypt32.dll", SetLastError = true)]
    private static extern IntPtr CertEnumCertificatesInStore(IntPtr hCertStore, IntPtr pPrevCertContext);

    [DllImport("crypt32.dll", SetLastError = true)]
    private static extern bool CertCloseStore(IntPtr hCertStore, uint dwFlags);

    [DllImport("crypt32.dll", SetLastError = true)]
    private static extern bool CryptMsgClose(IntPtr hCryptMsg);

    private static uint CheckAuthenticodeTrust(string filePath)
    {
        var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
        IntPtr filePathPtr = Marshal.StringToCoTaskMemUni(filePath);
        IntPtr fileInfoPtr = IntPtr.Zero;
        try
        {
            var fileInfo = new WinTrustFileInfo
            {
                cbStruct = (uint)Marshal.SizeOf<WinTrustFileInfo>(),
                pcwszFilePath = filePathPtr
            };
            fileInfoPtr = Marshal.AllocCoTaskMem(Marshal.SizeOf<WinTrustFileInfo>());
            Marshal.StructureToPtr(fileInfo, fileInfoPtr, false);

            var data = new WinTrustData
            {
                cbStruct = (uint)Marshal.SizeOf<WinTrustData>(),
                dwUIChoice = 2, // WTD_UI_NONE
                fdwRevocationChecks = 0, // WTD_REVOKE_NONE
                dwUnionChoice = 1, // WTD_CHOICE_FILE
                pInfoStruct = fileInfoPtr,
                dwStateAction = 0, // WTD_STATEACTION_IGNORE
                dwProvFlags = 0x00000010 | 0x00000400 // WTD_SAFER_FLAG | WTD_CACHE_ONLY_URL_RETRIEVAL
            };

            return unchecked((uint)WinVerifyTrust(IntPtr.Zero, ref action, ref data));
        }
        finally
        {
            if (fileInfoPtr != IntPtr.Zero)
            {
                Marshal.DestroyStructure<WinTrustFileInfo>(fileInfoPtr);
                Marshal.FreeCoTaskMem(fileInfoPtr);
            }
            Marshal.FreeCoTaskMem(filePathPtr);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustFileInfo
    {
        public uint cbStruct;
        public IntPtr pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustData
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pInfoStruct;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszUrlReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr hwnd, [In] ref Guid pgActionID, [In] ref WinTrustData pWVTData);

    private static bool IsCurrentProcessPackaged()
    {
        try
        {
            _ = Package.Current.Id;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<UpdateInstallOutcome> TryInstallOrLaunchPackageAsync(
        string localPackagePath,
        bool isPackaged,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return UpdateInstallOutcome.Cancelled;
        }

        string ext = Path.GetExtension(localPackagePath);
        if ((ext.Equals(".msixbundle", StringComparison.OrdinalIgnoreCase) ||
             ext.Equals(".msix", StringComparison.OrdinalIgnoreCase)) &&
            !VerifyPackageSignatureAndThumbprint(localPackagePath))
        {
            Debug.WriteLine($"[UpdateService] Rejected update package failing Authenticode/thumbprint verification: {localPackagePath}");
            DeleteFileQuietly(localPackagePath);
            return UpdateInstallOutcome.Failed;
        }

        // Unpackaged execution can deploy directly via PackageManager without packageManagement manifest limits.
        if (!isPackaged && await TryInstallViaPackageManagerAsync(localPackagePath, cancellationToken).ConfigureAwait(false))
        {
            return UpdateInstallOutcome.InstalledInApp;
        }

        // Launch downloaded package via WinRT StorageFile on the UI thread so Windows App Installer handles
        // app shutdown, MSIX bundle installation, and automatic relaunch cleanly.
        try
        {
            bool launched = await InvokeOnUiThreadAsync(async () =>
            {
                var storageFile = await Windows.Storage.StorageFile.GetFileFromPathAsync(localPackagePath);
                return await Windows.System.Launcher.LaunchFileAsync(storageFile);
            }).ConfigureAwait(false);

            if (launched)
            {
                return UpdateInstallOutcome.InstallerLaunched;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[UpdateService] LaunchFileAsync failed: {ex.Message}");
        }

        // ShellExecute fallback: COM DelegateExecute activations for .msixbundle often return a null Process handle
        // on success and throw Win32Exception on failure.
        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = localPackagePath,
                UseShellExecute = true
            });
            return UpdateInstallOutcome.InstallerLaunched;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[UpdateService] Process.Start fallback failed: {ex.Message}");
        }

        // Last local resort if App Installer UI could not be opened on packaged systems.
        if (isPackaged && await TryInstallViaPackageManagerAsync(localPackagePath, cancellationToken).ConfigureAwait(false))
        {
            return UpdateInstallOutcome.InstalledInApp;
        }

        return UpdateInstallOutcome.Failed;
    }

    private static async Task<bool> TryInstallViaPackageManagerAsync(string localPackagePath, CancellationToken cancellationToken)
    {
        try
        {
            // Persist current resume timestamp before ForceApplicationShutdown tears down the process.
            try
            {
                if (LumiereMediaPlayer.App.Services != null)
                {
                    await InvokeOnUiThreadAsync(() =>
                    {
                        try { AppServices.Playback?.SaveCurrentResumePosition(); } catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
                        return Task.FromResult(true);
                    }).ConfigureAwait(false);
                }
            }
            catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }

            var packageManager = new Windows.Management.Deployment.PackageManager();
            var deploymentOp = packageManager.AddPackageAsync(
                new Uri(localPackagePath),
                null,
                Windows.Management.Deployment.DeploymentOptions.ForceApplicationShutdown);

            var deployResult = await deploymentOp.AsTask(cancellationToken).ConfigureAwait(false);
            if (deployResult != null && (deployResult.IsRegistered || deployResult.ExtendedErrorCode == null))
            {
                return true;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[UpdateService] PackageManager fallback: {ex.Message}");
        }

        return false;
    }

    private static Task<bool> InvokeOnUiThreadAsync(Func<Task<bool>> action)
    {
        var dispatcher = LumiereMediaPlayer.App.MainDispatcher;
        if (dispatcher == null || LumiereMediaPlayer.App.IsOnMainUiThread)
        {
            return action();
        }

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool enqueued = dispatcher.TryEnqueue(async () =>
        {
            try
            {
                bool result = await action();
                tcs.TrySetResult(result);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });

        if (!enqueued)
        {
            return action();
        }

        return tcs.Task;
    }
}
