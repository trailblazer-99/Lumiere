using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Windows.Storage;

namespace LumiereMediaPlayer.Services.Search;

/// <summary>
/// Persists recent user search queries across the app and supports privacy clearing.
/// </summary>
public static class SearchHistoryService
{
    private const string SearchHistoryKey = "SearchHistoryQueries";
    private const int MaxEntries = 15;
    private static readonly object _lock = new();
    private static List<string>? _cache;

    public static event EventHandler? HistoryChanged;

    public static IReadOnlyList<string> GetRecentQueries()
    {
        lock (_lock)
        {
            EnsureLoadedLocked();
            return _cache!.ToList();
        }
    }

    public static void RecordQuery(string? query)
    {
        var trimmed = query?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed) || trimmed.Length < 2)
        {
            return;
        }

        lock (_lock)
        {
            EnsureLoadedLocked();
            _cache!.RemoveAll(q => string.Equals(q, trimmed, StringComparison.OrdinalIgnoreCase));
            _cache.Insert(0, trimmed);
            if (_cache.Count > MaxEntries)
            {
                _cache.RemoveRange(MaxEntries, _cache.Count - MaxEntries);
            }
            SaveLocked();
        }

        HistoryChanged?.Invoke(null, EventArgs.Empty);
    }

    public static void ClearHistory()
    {
        lock (_lock)
        {
            _cache = new List<string>();
            try
            {
                var values = ApplicationData.Current.LocalSettings.Values;
                values.Remove(SearchHistoryKey);
                var legacyKeys = values.Keys.Where(k => k.StartsWith("Search_", StringComparison.Ordinal)).ToList();
                foreach (var k in legacyKeys)
                {
                    values.Remove(k);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[SearchHistoryService] ClearHistory storage error: {ex.Message}");
            }
        }

        HistoryChanged?.Invoke(null, EventArgs.Empty);
    }

    private static void EnsureLoadedLocked()
    {
        if (_cache != null) return;
        _cache = new List<string>();

        try
        {
            var values = ApplicationData.Current.LocalSettings.Values;
            if (values.TryGetValue(SearchHistoryKey, out var raw) && raw is string json && !string.IsNullOrWhiteSpace(json))
            {
                var parsed = JsonSerializer.Deserialize<List<string>>(json);
                if (parsed != null)
                {
                    _cache = parsed
                        .Where(q => !string.IsNullOrWhiteSpace(q))
                        .Select(q => q.Trim())
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Take(MaxEntries)
                        .ToList();
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SearchHistoryService] Load error: {ex.Message}");
        }
    }

    private static void SaveLocked()
    {
        try
        {
            var values = ApplicationData.Current.LocalSettings.Values;
            values[SearchHistoryKey] = JsonSerializer.Serialize(_cache);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SearchHistoryService] Save error: {ex.Message}");
        }
    }
}
