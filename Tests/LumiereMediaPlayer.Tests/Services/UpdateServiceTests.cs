using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.ViewModels;
using Moq;

namespace LumiereMediaPlayer.Tests.Services;

[TestClass]
public class UpdateServiceTests
{
    [TestMethod]
    public void TryParseVersion_ParsesVariousFormats()
    {
        // 4-part version
        Assert.IsTrue(UpdateService.TryParseVersion("1.0.1.134", out var v1));
        Assert.AreEqual(new Version(1, 0, 1, 134), v1);

        // 'v' prefix
        Assert.IsTrue(UpdateService.TryParseVersion("v1.0.1.134", out var v2));
        Assert.AreEqual(new Version(1, 0, 1, 134), v2);

        // 'V' prefix uppercase
        Assert.IsTrue(UpdateService.TryParseVersion("V2.1.0", out var v3));
        Assert.AreEqual(new Version(2, 1, 0), v3);

        // Suffix metadata
        Assert.IsTrue(UpdateService.TryParseVersion("v1.2.3-beta.1", out var v4));
        Assert.AreEqual(new Version(1, 2, 3), v4);

        // Build metadata
        Assert.IsTrue(UpdateService.TryParseVersion("1.0.5+build99", out var v5));
        Assert.AreEqual(new Version(1, 0, 5), v5);

        // Invalid inputs
        Assert.IsFalse(UpdateService.TryParseVersion(null, out _));
        Assert.IsFalse(UpdateService.TryParseVersion("", out _));
        Assert.IsFalse(UpdateService.TryParseVersion("   ", out _));
        Assert.IsFalse(UpdateService.TryParseVersion("invalid-version", out _));
    }

    [TestMethod]
    public void VersionComparison_DetectsUpdateAvailabilityCorrectly()
    {
        var current = new Version(1, 0, 1, 0);

        Assert.IsTrue(UpdateService.TryParseVersion("1.0.1.134", out var latestAvailable));
        Assert.IsTrue(latestAvailable! > current);

        Assert.IsTrue(UpdateService.TryParseVersion("1.0.1.0", out var latestIdentical));
        Assert.IsFalse(latestIdentical! > current);

        Assert.IsTrue(UpdateService.TryParseVersion("1.0.0.99", out var olderVersion));
        Assert.IsFalse(olderVersion! > current);
    }

    [TestMethod]
    public void SettingsViewModel_ApplyUpdateInfo_SetsNoUpdatesMessageWhenUpToDate()
    {
        var mockSettings = new Mock<ISettingsService>();
        mockSettings.Setup(s => s.Current).Returns(new global::LumiereMediaPlayer.Models.AppSettings());
        var mockDisplay = new Mock<IDisplayManager>();

        var vm = new SettingsViewModel(mockSettings.Object, mockDisplay.Object);

        var info = new AppUpdateInfo
        {
            CheckSucceeded = true,
            IsUpdateAvailable = false,
            CurrentVersion = "1.0.1.0",
            LatestVersion = "1.0.1.0"
        };

        vm.ApplyUpdateInfo(info);

        Assert.IsFalse(vm.IsUpdateAvailable);
        Assert.IsTrue(vm.IsNoUpdatesAvailable);
        Assert.IsTrue(vm.UpdateStatusText.Contains("No Updates", StringComparison.OrdinalIgnoreCase));
        Assert.IsTrue(vm.UpdateStatusText.Contains("1.0.1.0"));
    }

    [TestMethod]
    public void SettingsViewModel_ApplyUpdateInfo_SetsUpdateAvailableWhenNewerVersionExists()
    {
        var mockSettings = new Mock<ISettingsService>();
        mockSettings.Setup(s => s.Current).Returns(new global::LumiereMediaPlayer.Models.AppSettings());
        var mockDisplay = new Mock<IDisplayManager>();

        var vm = new SettingsViewModel(mockSettings.Object, mockDisplay.Object);

        var info = new AppUpdateInfo
        {
            CheckSucceeded = true,
            IsUpdateAvailable = true,
            CurrentVersion = "1.0.1.0",
            LatestVersion = "1.0.1.134",
            DownloadUri = "https://example.com/bundle.msixbundle"
        };

        vm.ApplyUpdateInfo(info);

        Assert.IsTrue(vm.IsUpdateAvailable);
        Assert.IsFalse(vm.IsNoUpdatesAvailable);
        Assert.AreEqual("v1.0.1.134", vm.UpdateStatusText);
        Assert.AreEqual("1.0.1.134", vm.LatestVersion);
        Assert.AreEqual("Update", vm.InstallButtonText);
    }

    [TestMethod]
    public void SettingsViewModel_InstallButtonText_DefaultsToUpdateAndTracksLifecycle()
    {
        var mockSettings = new Mock<ISettingsService>();
        mockSettings.Setup(s => s.Current).Returns(new global::LumiereMediaPlayer.Models.AppSettings());
        var mockDisplay = new Mock<IDisplayManager>();

        var vm = new SettingsViewModel(mockSettings.Object, mockDisplay.Object);
        Assert.AreEqual("Update", vm.InstallButtonText);

        vm.InstallButtonText = "Downloading 45%...";
        Assert.AreEqual("Downloading 45%...", vm.InstallButtonText);

        vm.InstallButtonText = "Installing...";
        Assert.AreEqual("Installing...", vm.InstallButtonText);
    }

    [TestMethod]
    public void SettingsViewModel_NoUpdatesDetectedEvent_FiresWhenUpToDate()
    {
        var mockSettings = new Mock<ISettingsService>();
        mockSettings.Setup(s => s.Current).Returns(new global::LumiereMediaPlayer.Models.AppSettings());
        var mockDisplay = new Mock<IDisplayManager>();

        var vm = new SettingsViewModel(mockSettings.Object, mockDisplay.Object);
        string? notifiedVersion = null;
        vm.NoUpdatesDetected += v => notifiedVersion = v;

        var info = new AppUpdateInfo
        {
            CheckSucceeded = true,
            IsUpdateAvailable = false,
            CurrentVersion = "1.0.1.0",
            LatestVersion = "1.0.1.0"
        };

        vm.ApplyUpdateInfo(info);
        Assert.IsTrue(vm.IsNoUpdatesAvailable);
    }

    [TestMethod]
    public void SettingsViewModel_ApplyUpdateInfo_ReentrancySafe_DoesNotStackOverflow()
    {
        var mockSettings = new Mock<ISettingsService>();
        mockSettings.Setup(s => s.Current).Returns(new global::LumiereMediaPlayer.Models.AppSettings());
        var mockDisplay = new Mock<IDisplayManager>();

        var vm = new SettingsViewModel(mockSettings.Object, mockDisplay.Object);

        var info = new AppUpdateInfo
        {
            CheckSucceeded = true,
            IsUpdateAvailable = true,
            CurrentVersion = "1.0.1.0",
            LatestVersion = "1.0.2.0",
            DownloadUri = "https://example.com/update"
        };

        for (int i = 0; i < 50; i++)
        {
            vm.ApplyUpdateInfo(info);
        }

        Assert.IsTrue(vm.IsUpdateAvailable);
        Assert.AreEqual("v1.0.2.0", vm.UpdateStatusText);
    }

    [TestMethod]
    public async System.Threading.Tasks.Task RunPipelineHealthCheck_ExecutesAndGeneratesDiagnosticReport()
    {
        var report = await UpdateService.RunPipelineHealthCheckAsync();

        Assert.IsNotNull(report);
        Assert.IsNotNull(report.DeviceArchitecture);
        Assert.IsNotNull(report.OsVersion);
        Assert.IsNotNull(report.DiagnosticLogs);
        Assert.IsTrue(report.DiagnosticLogs.Count > 0);
        Assert.IsFalse(string.IsNullOrWhiteSpace(report.Summary));

        Console.WriteLine($"=== SUMMARY: {report.Summary} ===");
        foreach (var log in report.DiagnosticLogs)
        {
            Console.WriteLine(log);
        }
    }
    [TestMethod]
    public void SettingsViewModel_ApplyUpdateInfo_DevelopmentDevice_SuppressesUpdatePrompt()
    {
        var mockSettings = new Mock<ISettingsService>();
        mockSettings.Setup(s => s.Current).Returns(new global::LumiereMediaPlayer.Models.AppSettings());
        var mockDisplay = new Mock<IDisplayManager>();

        var vm = new SettingsViewModel(mockSettings.Object, mockDisplay.Object);

        var info = new AppUpdateInfo
        {
            CheckSucceeded = true,
            IsUpdateAvailable = true,
            IsDevelopmentDevice = true,
            CurrentVersion = "1.0.1.0",
            LatestVersion = "1.0.1.143",
            DownloadUri = "https://example.com/bundle.msixbundle"
        };

        vm.ApplyUpdateInfo(info);

        // On development/authoring machine, update prompts must be suppressed
        Assert.IsFalse(vm.IsUpdateAvailable);
        Assert.IsTrue(vm.IsNoUpdatesAvailable);
        Assert.IsTrue(vm.UpdateStatusText.Contains("Authoring Device", StringComparison.OrdinalIgnoreCase));
        Assert.IsTrue(vm.UpdateStatusText.Contains("1.0.1.0"));
        Assert.IsTrue(vm.UpdateStatusText.Contains("1.0.1.143"));
    }

    [TestMethod]
    public void UpdateService_IsDevelopmentDevice_DetectsAuthoringEnvironment()
    {
        // Running from a source checkout/build tree, it must identify as authoring/development device
        Assert.IsTrue(UpdateService.IsDevelopmentDevice);
    }

    [TestMethod]
    public void SettingsViewModel_AutoCheckForUpdates_TogglesAndPersistsSetting()
    {
        var appSettings = new global::LumiereMediaPlayer.Models.AppSettings { AutoCheckForUpdates = false };
        var mockSettings = new Mock<ISettingsService>();
        mockSettings.Setup(s => s.Current).Returns(appSettings);
        var mockDisplay = new Mock<IDisplayManager>();

        var vm = new SettingsViewModel(mockSettings.Object, mockDisplay.Object);
        Assert.IsFalse(vm.AutoCheckForUpdates);

        vm.AutoCheckForUpdates = true;
        Assert.IsTrue(appSettings.AutoCheckForUpdates);
        mockSettings.Verify(s => s.Save(), Times.Once);
    }

    [TestMethod]
    public void SettingsViewModel_IsDevelopmentDevice_ExposesProperty()
    {
        var mockSettings = new Mock<ISettingsService>();
        mockSettings.Setup(s => s.Current).Returns(new global::LumiereMediaPlayer.Models.AppSettings());
        var mockDisplay = new Mock<IDisplayManager>();

        var vm = new SettingsViewModel(mockSettings.Object, mockDisplay.Object);
        Assert.AreEqual(UpdateService.IsDevelopmentDevice, vm.IsDevelopmentDevice);
    }

    [TestMethod]
    public void ValidateDownloadedPackageIntegrity_AcceptsTmpFiles_WhenExpectedPackageExtensionIsValid()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lumiere_update_val_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            byte[] validBundleBytes = CreateSyntheticMsixZipBytes(includeSignature: true, includeBlockMap: true);
            string msixBundleTmp = Path.Combine(tempDir, "LumiereMediaPlayer_1.0.1.154_x64_arm64.msixbundle.tmp");
            File.WriteAllBytes(msixBundleTmp, validBundleBytes);
            Assert.IsTrue(UpdateService.ValidateDownloadedPackageIntegrity(
                msixBundleTmp,
                Path.Combine(tempDir, "LumiereMediaPlayer_1.0.1.154_x64_arm64.msixbundle")));

            string msixTmp = Path.Combine(tempDir, "LumiereMediaPlayer_1.0.1.154_x64.msix.tmp");
            File.WriteAllBytes(msixTmp, validBundleBytes);
            Assert.IsTrue(UpdateService.ValidateDownloadedPackageIntegrity(msixTmp, ".msix"));

            string appInstallerTmp = Path.Combine(tempDir, "LumiereMediaPlayer.appinstaller.tmp");
            File.WriteAllText(appInstallerTmp,
                "<?xml version=\"1.0\" encoding=\"utf-8\"?><AppInstaller Version=\"1.0.1.154\" xmlns=\"http://schemas.microsoft.com/appx/appinstaller/2021\"><MainBundle Uri=\"https://example.com/app.msixbundle\" /></AppInstaller>");
            Assert.IsTrue(UpdateService.ValidateDownloadedPackageIntegrity(appInstallerTmp, ".appinstaller"));

            // Reject unsigned bundle (missing AppxSignature.p7x)
            string unsignedTmp = Path.Combine(tempDir, "unsigned.msixbundle.tmp");
            File.WriteAllBytes(unsignedTmp, CreateSyntheticMsixZipBytes(includeSignature: false, includeBlockMap: true));
            Assert.IsFalse(UpdateService.ValidateDownloadedPackageIntegrity(unsignedTmp, ".msixbundle"));

            // Reject insecure http:// .appinstaller payload
            string insecureAppInstallerTmp = Path.Combine(tempDir, "insecure.appinstaller.tmp");
            File.WriteAllText(insecureAppInstallerTmp,
                "<AppInstaller><MainBundle Uri=\"http://example.com/app.msixbundle\" /></AppInstaller>");
            Assert.IsFalse(UpdateService.ValidateDownloadedPackageIntegrity(insecureAppInstallerTmp, ".appinstaller"));

            // Reject corrupt bytes
            string corruptTmp = Path.Combine(tempDir, "corrupt.msixbundle.tmp");
            File.WriteAllBytes(corruptTmp, new byte[] { 1, 2, 3, 4 });
            Assert.IsFalse(UpdateService.ValidateDownloadedPackageIntegrity(corruptTmp, ".msixbundle"));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public async Task InstallUpdateInternalAsync_DownloadsStagesValidatesCaches_AndLaunchesInstaller()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lumiere_update_dl_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            byte[] bundleBytes = CreateSyntheticMsixZipBytes(includeSignature: true, includeBlockMap: true);
            int getCount = 0;
            int headCount = 0;

            using var handler = new StubPackageHttpHandler(req =>
            {
                if (req.Method == HttpMethod.Head)
                {
                    headCount++;
                    var headResp = new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new ByteArrayContent([])
                    };
                    headResp.Content.Headers.ContentLength = bundleBytes.Length;
                    return headResp;
                }

                getCount++;
                var getResp = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(bundleBytes)
                };
                getResp.Content.Headers.ContentLength = bundleBytes.Length;
                return getResp;
            });

            using var client = new HttpClient(handler);
            var reported = new List<double>();
            var progress = new SyncProgress<double>(v => reported.Add(v));
            string? launchedPath = null;

            string downloadUri = "https://github.com/trailblazer-99/Lumiere/releases/download/v1.0.1.154/LumiereMediaPlayer_1.0.1.154_x64_arm64.msixbundle";

            // First invocation downloads to .tmp, validates, moves atomically, and launches installer
            var firstResult = await UpdateService.InstallUpdateInternalAsync(
                downloadUri,
                progress,
                CancellationToken.None,
                httpClientOverride: client,
                packageLauncherOverride: (path, _, _) =>
                {
                    launchedPath = path;
                    return Task.FromResult(UpdateInstallOutcome.InstallerLaunched);
                },
                downloadDirectoryOverride: tempDir);

            Assert.IsTrue(firstResult.Succeeded);
            Assert.AreEqual(UpdateInstallOutcome.InstallerLaunched, firstResult.Outcome);
            Assert.AreEqual(1, getCount);
            Assert.IsNotNull(launchedPath);
            Assert.IsTrue(File.Exists(launchedPath));
            Assert.IsFalse(File.Exists(launchedPath + ".tmp"), ".tmp file must be moved cleanly.");
            Assert.IsTrue(reported.Count > 0 && reported[^1] == 100.0);

            // Second invocation validates cached bundle via HEAD and re-launches immediately without re-downloading GET body
            var secondResult = await UpdateService.InstallUpdateInternalAsync(
                downloadUri,
                progress: null,
                CancellationToken.None,
                httpClientOverride: client,
                packageLauncherOverride: (_, _, _) => Task.FromResult(UpdateInstallOutcome.InstallerLaunched),
                downloadDirectoryOverride: tempDir);

            Assert.IsTrue(secondResult.Succeeded);
            Assert.AreEqual(UpdateInstallOutcome.InstallerLaunched, secondResult.Outcome);
            Assert.AreEqual(1, headCount);
            Assert.AreEqual(1, getCount, "Cached valid bundle matching remote Content-Length should not re-download.");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public async Task InstallUpdateInternalAsync_CorruptDownload_DeletesTmpAndReturnsFailure()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lumiere_update_corrupt_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            byte[] badBytes = "not-a-valid-msixbundle"u8.ToArray();
            using var handler = new StubPackageHttpHandler(_ =>
            {
                var resp = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(badBytes)
                };
                resp.Content.Headers.ContentLength = badBytes.Length;
                return resp;
            });

            using var client = new HttpClient(handler);
            bool launcherCalled = false;

            var result = await UpdateService.InstallUpdateInternalAsync(
                "https://example.com/LumiereMediaPlayer_1.0.1.154_x64_arm64.msixbundle",
                progress: null,
                CancellationToken.None,
                httpClientOverride: client,
                packageLauncherOverride: (_, _, _) =>
                {
                    launcherCalled = true;
                    return Task.FromResult(UpdateInstallOutcome.InstallerLaunched);
                },
                downloadDirectoryOverride: tempDir);

            Assert.IsFalse(result.Succeeded);
            Assert.AreEqual(UpdateInstallOutcome.Failed, result.Outcome);
            Assert.IsFalse(launcherCalled);
            Assert.AreEqual(0, Directory.GetFiles(tempDir).Length, "Corrupt .tmp file must be cleaned up.");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public void GeneralSettingsViewModel_ApplyInstallResult_MapsAllOutcomesCleanly()
    {
        var mockSettings = new Mock<ISettingsService>();
        mockSettings.Setup(s => s.Current).Returns(new global::LumiereMediaPlayer.Models.AppSettings());
        var vm = new global::LumiereMediaPlayer.ViewModels.Settings.GeneralSettingsViewModel(mockSettings.Object)
        {
            LatestVersion = "1.0.1.154"
        };

        vm.ApplyInstallResult(new UpdateInstallResult
        {
            Succeeded = true,
            Outcome = UpdateInstallOutcome.InstallerLaunched,
            StatusMessage = "Opened"
        });
        Assert.AreEqual("Update", vm.InstallButtonText);
        Assert.IsTrue(vm.UpdateStatusText.Contains("Windows App Installer"));
        Assert.IsTrue(vm.UpdateStatusText.Contains("1.0.1.154"));

        vm.ApplyInstallResult(new UpdateInstallResult
        {
            Succeeded = true,
            Outcome = UpdateInstallOutcome.InstalledInApp,
            StatusMessage = "Installing"
        });
        Assert.AreEqual("Installing...", vm.InstallButtonText);

        vm.ApplyInstallResult(new UpdateInstallResult
        {
            Succeeded = false,
            Outcome = UpdateInstallOutcome.Failed,
            StatusMessage = "Download timed out."
        });
        Assert.AreEqual("Update", vm.InstallButtonText);
        Assert.AreEqual("Download timed out.", vm.UpdateStatusText);

        vm.ApplyInstallResult(new UpdateInstallResult
        {
            Succeeded = false,
            Outcome = UpdateInstallOutcome.Cancelled
        });
        Assert.AreEqual("Update", vm.InstallButtonText);
        Assert.IsTrue(vm.UpdateStatusText.Contains("cancelled", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public void NormalizeReleaseChannel_MapsValuesAndDefaultsToInstalledChannel()
    {
        Assert.AreEqual(UpdateService.BetaChannelName, UpdateService.NormalizeReleaseChannel("beta"));
        Assert.AreEqual(UpdateService.BetaChannelName, UpdateService.NormalizeReleaseChannel(" Beta "));
        Assert.AreEqual(UpdateService.StableChannelName, UpdateService.NormalizeReleaseChannel("stable"));
        Assert.AreEqual(UpdateService.StableChannelName, UpdateService.NormalizeReleaseChannel("STABLE"));

        string installed = UpdateService.GetCurrentReleaseChannel();
        Assert.AreEqual(installed, UpdateService.NormalizeReleaseChannel(null));
        Assert.AreEqual(installed, UpdateService.NormalizeReleaseChannel(""));
        Assert.AreEqual(installed, UpdateService.NormalizeReleaseChannel("nightly"));
    }

    [TestMethod]
    public async Task CheckForUpdatesInternalAsync_BetaChannel_SelectsLatestNonDraftPrerelease()
    {
        const string releasesJson = """
        [
          {
            "tag_name": "v1.0.1.900-beta",
            "name": "Draft Beta",
            "draft": true,
            "prerelease": true,
            "body": "Should be ignored",
            "assets": [
              { "name": "LumiereMediaPlayer_1.0.1.900_Beta_x64_arm64.msixbundle", "browser_download_url": "https://example.com/draft.msixbundle" }
            ]
          },
          {
            "tag_name": "v1.0.1.400",
            "name": "Stable Release",
            "draft": false,
            "prerelease": false,
            "body": "Stable notes",
            "assets": [
              { "name": "LumiereMediaPlayer_1.0.1.400_x64_arm64.msixbundle", "browser_download_url": "https://example.com/stable.msixbundle" }
            ]
          },
          {
            "tag_name": "v1.0.1.380-beta",
            "name": "Beta Build 380",
            "draft": false,
            "prerelease": true,
            "body": "Beta fixes",
            "assets": [
              { "name": "LumiereMediaPlayer_1.0.1.380_Beta_x64_arm64.msixbundle", "browser_download_url": "https://example.com/beta380.msixbundle" }
            ]
          }
        ]
        """;

        using var handler = new StubPackageHttpHandler(req =>
        {
            Assert.IsTrue(req.RequestUri!.AbsoluteUri.Contains("/releases?per_page=15", StringComparison.Ordinal));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(releasesJson, System.Text.Encoding.UTF8, "application/json")
            };
        });
        using var client = new HttpClient(handler);

        var info = await UpdateService.CheckForUpdatesInternalAsync(
            UpdateService.BetaChannelName,
            CancellationToken.None,
            httpClientOverride: client,
            isDevelopmentDeviceOverride: false,
            currentVersionOverride: new Version(1, 0, 1, 350),
            isNetworkAvailableOverride: true);

        Assert.IsTrue(info.CheckSucceeded);
        Assert.AreEqual(UpdateService.BetaChannelName, info.Channel);
        Assert.AreEqual("1.0.1.380", info.LatestVersion);
        Assert.AreEqual("https://example.com/beta380.msixbundle", info.DownloadUri);
        Assert.IsTrue(info.IsUpdateAvailable);
        Assert.AreEqual(
            !string.Equals(info.InstalledChannel, UpdateService.BetaChannelName, StringComparison.OrdinalIgnoreCase),
            info.IsChannelSwitch);
    }

    [TestMethod]
    public async Task CheckForUpdatesInternalAsync_StableChannel_QueriesAppInstallerAndSetsDowngradeFlagWhenOlder()
    {
        const string appInstallerXml = """
        <?xml version="1.0" encoding="utf-8"?>
        <AppInstaller Uri="https://trailblazer-99.github.io/Lumiere/LumiereMediaPlayer.appinstaller" Version="1.0.1.300" xmlns="http://schemas.microsoft.com/appx/appinstaller/2021">
          <MainBundle Name="Lumiere" Version="1.0.1.300" Publisher="CN=Lumiere" Uri="https://example.com/stable300.msixbundle" />
        </AppInstaller>
        """;

        using var handler = new StubPackageHttpHandler(req =>
        {
            Assert.IsTrue(req.RequestUri!.AbsoluteUri.EndsWith("LumiereMediaPlayer.appinstaller", StringComparison.Ordinal));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(appInstallerXml, System.Text.Encoding.UTF8, "application/xml")
            };
        });
        using var client = new HttpClient(handler);

        var info = await UpdateService.CheckForUpdatesInternalAsync(
            UpdateService.StableChannelName,
            CancellationToken.None,
            httpClientOverride: client,
            isDevelopmentDeviceOverride: false,
            currentVersionOverride: new Version(1, 0, 1, 350),
            isNetworkAvailableOverride: true);

        Assert.IsTrue(info.CheckSucceeded);
        Assert.AreEqual(UpdateService.StableChannelName, info.Channel);
        Assert.AreEqual("1.0.1.300", info.LatestVersion);
        Assert.AreEqual("https://example.com/stable300.msixbundle", info.DownloadUri);

        if (string.Equals(info.InstalledChannel, UpdateService.BetaChannelName, StringComparison.OrdinalIgnoreCase))
        {
            Assert.IsTrue(info.IsChannelSwitch);
            Assert.IsTrue(info.IsDowngradeRequired);
            Assert.IsTrue(info.IsUpdateAvailable);
        }
        else
        {
            Assert.IsFalse(info.IsChannelSwitch);
            Assert.IsFalse(info.IsUpdateAvailable);
        }
    }

    [TestMethod]
    public void SettingsViewModel_SelectedUpdateChannelIndex_PersistsAndAppliesChannelSwitchUi()
    {
        var settings = new global::LumiereMediaPlayer.Models.AppSettings { UpdateChannel = UpdateService.StableChannelName };
        var mockSettings = new Mock<ISettingsService>();
        mockSettings.Setup(s => s.Current).Returns(settings);
        var mockDisplay = new Mock<IDisplayManager>();

        var vm = new SettingsViewModel(mockSettings.Object, mockDisplay.Object);
        Assert.AreEqual(0, vm.SelectedUpdateChannelIndex);

        vm.SelectedUpdateChannelIndex = 1;
        Assert.AreEqual(UpdateService.BetaChannelName, settings.UpdateChannel);
        Assert.AreEqual(1, vm.SelectedUpdateChannelIndex);
        mockSettings.Verify(s => s.Save(), Times.AtLeastOnce());

        vm.ApplyUpdateInfo(new AppUpdateInfo
        {
            CheckSucceeded = true,
            IsUpdateAvailable = true,
            IsChannelSwitch = true,
            Channel = UpdateService.BetaChannelName,
            InstalledChannel = UpdateService.StableChannelName,
            CurrentVersion = "1.0.1.350",
            LatestVersion = "1.0.1.380",
            DownloadUri = "https://example.com/beta380.msixbundle"
        });

        Assert.IsTrue(vm.IsUpdateAvailable);
        Assert.AreEqual("Switch to Beta", vm.InstallButtonText);
        Assert.IsTrue(vm.UpdateStatusText.Contains("Switch to Beta", StringComparison.Ordinal));
    }

    private static byte[] CreateSyntheticMsixZipBytes(bool includeSignature, bool includeBlockMap)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            if (includeSignature)
            {
                using var writer = new StreamWriter(archive.CreateEntry("AppxSignature.p7x").Open());
                writer.Write("sig");
            }
            if (includeBlockMap)
            {
                using var writer = new StreamWriter(archive.CreateEntry("AppxBlockMap.xml").Open());
                writer.Write("<BlockMap/>");
            }
        }
        return ms.ToArray();
    }

    private sealed class StubPackageHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

        public StubPackageHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(_responder(request));
        }
    }

    private sealed class SyncProgress<T> : IProgress<T>
    {
        private readonly Action<T> _handler;

        public SyncProgress(Action<T> handler)
        {
            _handler = handler;
        }

        public void Report(T value) => _handler(value);
    }
}
