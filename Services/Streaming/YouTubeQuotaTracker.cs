using System;
using System.Threading;
using LumiereMediaPlayer.Models.Streaming;

namespace LumiereMediaPlayer.Services.Streaming;

/// <summary>
/// Thread-safe daily quota ledger tracking Google's two YouTube Data API v3 pools separately:
/// the shared 10,000-unit default pool and the isolated 100 calls/day <c>search.list</c> bucket.
/// Both pools reset daily at midnight Pacific Time.
/// </summary>
public sealed class YouTubeQuotaTracker : IYouTubeQuotaTracker
{
    public const int DefaultDailyLimit = 10_000;
    public const int SearchDailyLimit = 100;

    private readonly IYouTubeLocalStore _store;
    private readonly Lock _sync = new();
    private readonly Func<DateTimeOffset> _utcNow;
    private YouTubeQuotaLedger _ledger;
    private bool _loaded;

    public YouTubeQuotaTracker(IYouTubeLocalStore store, Func<DateTimeOffset>? utcNow = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _ledger = new YouTubeQuotaLedger();
    }

    public YouTubeQuotaSnapshot GetSnapshot()
    {
        lock (_sync)
        {
            EnsureCurrentDayLocked();
            return new YouTubeQuotaSnapshot(
                _ledger.PacificDateKey,
                _ledger.DefaultUnitsUsed,
                DefaultDailyLimit,
                _ledger.SearchCallsUsed,
                SearchDailyLimit);
        }
    }

    public void RecordDefaultUnits(int units)
    {
        if (units <= 0) return;
        lock (_sync)
        {
            EnsureCurrentDayLocked();
            _ledger.DefaultUnitsUsed = Math.Min(DefaultDailyLimit * 2, _ledger.DefaultUnitsUsed + units);
            _store.SaveQuotaLedger(_ledger);
        }
    }

    public void RecordSearchCall()
    {
        lock (_sync)
        {
            EnsureCurrentDayLocked();
            _ledger.SearchCallsUsed = Math.Min(SearchDailyLimit * 2, _ledger.SearchCallsUsed + 1);
            _store.SaveQuotaLedger(_ledger);
        }
    }

    public bool CanPerformSearch()
    {
        lock (_sync)
        {
            EnsureCurrentDayLocked();
            return _ledger.SearchCallsUsed < SearchDailyLimit;
        }
    }

    public void ResetForSignOutOrWipe()
    {
        lock (_sync)
        {
            _ledger = new YouTubeQuotaLedger
            {
                PacificDateKey = GetPacificDateKey(_utcNow()),
                DefaultUnitsUsed = 0,
                SearchCallsUsed = 0
            };
            _loaded = true;
        }
    }

    public static string GetPacificDateKey(DateTimeOffset utcNow)
    {
        TimeZoneInfo pacific = ResolvePacificTimeZone();
        DateTime local = TimeZoneInfo.ConvertTime(utcNow, pacific).DateTime;
        return local.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
    }

    private void EnsureCurrentDayLocked()
    {
        if (!_loaded)
        {
            _ledger = _store.GetQuotaLedger() ?? new YouTubeQuotaLedger();
            _loaded = true;
        }

        string todayKey = GetPacificDateKey(_utcNow());
        if (!string.Equals(_ledger.PacificDateKey, todayKey, StringComparison.Ordinal))
        {
            _ledger = new YouTubeQuotaLedger
            {
                PacificDateKey = todayKey,
                DefaultUnitsUsed = 0,
                SearchCallsUsed = 0
            };
            _store.SaveQuotaLedger(_ledger);
        }
    }

    private static TimeZoneInfo ResolvePacificTimeZone()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time");
        }
        catch (TimeZoneNotFoundException)
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById("America/Los_Angeles");
            }
            catch (TimeZoneNotFoundException)
            {
                return TimeZoneInfo.CreateCustomTimeZone("PT", TimeSpan.FromHours(-8), "PT", "PT");
            }
        }
    }
}
