using LumiereMediaPlayer.Helpers;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace LumiereMediaPlayer.Services.Streaming
{
    public class RegionItem
    {
        public string Code { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public override string ToString() => Name;
    }

    public static class RegionHelper
    {
        private static string? _cachedRegion;

        public static string NormalizeIsoRegion(string? regionCode)
        {
            if (string.IsNullOrWhiteSpace(regionCode)) return "US";
            string upper = regionCode.Trim().ToUpperInvariant();
            if (upper == "UK") return "GB";
            if (upper.Length == 2 && char.IsAsciiLetterUpper(upper[0]) && char.IsAsciiLetterUpper(upper[1]))
            {
                return upper;
            }
            return "US";
        }

        public static bool IsValidIsoRegion(string? regionCode)
        {
            if (string.IsNullOrWhiteSpace(regionCode)) return false;
            string upper = regionCode.Trim().ToUpperInvariant();
            if (upper == "UK") return true;
            return upper.Length == 2 && char.IsAsciiLetterUpper(upper[0]) && char.IsAsciiLetterUpper(upper[1]);
        }

        public static string GetDefaultDetectedRegion()
        {
            try
            {
                var saved = LumiereMediaPlayer.AppServices.Settings?.Current?.PreferredStreamingRegion;
                if (IsValidIsoRegion(saved))
                {
                    _cachedRegion = NormalizeIsoRegion(saved);
                    return _cachedRegion;
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            if (!string.IsNullOrEmpty(_cachedRegion))
                return _cachedRegion;

            try
            {
                var sysRegion = RegionInfo.CurrentRegion.TwoLetterISORegionName;
                if (IsValidIsoRegion(sysRegion))
                {
                    _cachedRegion = NormalizeIsoRegion(sysRegion);
                    return _cachedRegion;
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            return "US";
        }

        public static void ClearLocationCache()
        {
            LocationRegionService.Instance.ClearCache();
        }

        public static async Task<string> GetCurrentRegionAsync()
        {
            var settings = LumiereMediaPlayer.App.Services != null
                ? LumiereMediaPlayer.AppServices.Settings?.Current
                : null;
            if (settings?.UseLocationForRegion == true)
            {
                try
                {
                    var cachedLocation = LocationRegionService.Instance.CurrentRegion;
                    if (IsValidIsoRegion(cachedLocation))
                    {
                        _cachedRegion = NormalizeIsoRegion(cachedLocation);
                        return _cachedRegion;
                    }

                    var locationRegion = await LocationRegionService.Instance.RequestAndDetectRegionAsync(forceRefresh: false);
                    if (IsValidIsoRegion(locationRegion))
                    {
                        _cachedRegion = NormalizeIsoRegion(locationRegion);
                        return _cachedRegion;
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Failed to get region from Location: {ex.Message}");
                }
            }

            try
            {
                var saved = settings?.PreferredStreamingRegion;
                if (IsValidIsoRegion(saved))
                {
                    _cachedRegion = NormalizeIsoRegion(saved);
                    return _cachedRegion;
                }
            }
            catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }

            if (!string.IsNullOrEmpty(_cachedRegion) && _cachedRegion != "US")
                return _cachedRegion;

            try
            {
                string detected = await AntiGravityLocationEngine.GetCountryCodeAsync();
                if (IsValidIsoRegion(detected))
                {
                    _cachedRegion = NormalizeIsoRegion(detected);
                    return _cachedRegion;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to get region from IP: {ex.Message}");
            }

            _cachedRegion = GetDefaultDetectedRegion();
            return _cachedRegion;
        }

        public static List<RegionItem> GetAllRegions()
        {
            var regions = new List<RegionItem>
            {
                new() { Code = "US", Name = "United States" },
                new() { Code = "GB", Name = "United Kingdom" },
                new() { Code = "IN", Name = "India" },
                new() { Code = "CA", Name = "Canada" },
                new() { Code = "AU", Name = "Australia" },
                new() { Code = "DE", Name = "Germany" },
                new() { Code = "FR", Name = "France" },
                new() { Code = "JP", Name = "Japan" },
                new() { Code = "KR", Name = "South Korea" },
                new() { Code = "BR", Name = "Brazil" },
                new() { Code = "MX", Name = "Mexico" },
                new() { Code = "ES", Name = "Spain" },
                new() { Code = "IT", Name = "Italy" },
                new() { Code = "NL", Name = "Netherlands" },
                new() { Code = "SE", Name = "Sweden" },
                new() { Code = "NZ", Name = "New Zealand" },
                new() { Code = "IE", Name = "Ireland" },
                new() { Code = "SG", Name = "Singapore" },
                new() { Code = "AE", Name = "United Arab Emirates" },
                new() { Code = "ZA", Name = "South Africa" }
            };

            string active = GetDefaultDetectedRegion();
            if (!regions.Any(r => string.Equals(r.Code, active, StringComparison.OrdinalIgnoreCase)))
            {
                string displayName = active;
                try
                {
                    displayName = new RegionInfo(active).EnglishName;
                }
                catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
                regions.Insert(0, new RegionItem { Code = active, Name = displayName });
            }

            return regions;
        }
    }
}
