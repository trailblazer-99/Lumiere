using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models.Streaming;

namespace LumiereMediaPlayer.Services.Streaming;

public sealed record TwitchThirdPartyEmote(string Name, string ImageUrl, string Provider, bool IsZeroWidth);

public sealed record TwitchThirdPartyEmotePack(
    IReadOnlyDictionary<string, TwitchThirdPartyEmote> ByName,
    IReadOnlyList<TwitchEmotePickerItem> PickerItems);

/// <summary>
/// Fetches public third-party Twitch emotes (BetterTTV, FrankerFaceZ, 7TV) over official
/// read-only HTTP endpoints with bounded LRU caching, streaming JSON parsing, and
/// <see cref="MemoryTrimHelper"/> integration.
/// </summary>
public sealed class TwitchThirdPartyEmoteService
{
    private const int MaxCachedChannels = 48;
    private static readonly TimeSpan ChannelCacheTtl = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan GlobalCacheTtl = TimeSpan.FromHours(6);
    private static readonly string[] FfzScales = ["2", "4", "1"];

    private readonly HttpClient _httpClient;
    private readonly Lock _cacheLock = new();
    private readonly Dictionary<string, (Dictionary<string, TwitchThirdPartyEmote> ChannelOnly, List<TwitchEmotePickerItem> ChannelPicker, DateTimeOffset ExpiresAtUtc, LinkedListNode<string> Node)> _channelCache = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _channelLru = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Task<List<TwitchThirdPartyEmote>>> _inFlightFetches = new(StringComparer.Ordinal);
    private readonly IDisposable _trimToken;

    private Dictionary<string, TwitchThirdPartyEmote>? _globalByName;
    private List<TwitchEmotePickerItem>? _globalPickerItems;
    private DateTimeOffset _globalExpiresAtUtc = DateTimeOffset.MinValue;

    public TwitchThirdPartyEmoteService(IHttpClientFactory httpClientFactory)
    {
        _httpClient = httpClientFactory.CreateClient("LumiereTwitchApi");
        _trimToken = MemoryTrimHelper.RegisterTrimAction("TwitchThirdPartyEmoteService", OnMemoryTrim);
    }

    public int CachedChannelCount
    {
        get { lock (_cacheLock) return _channelCache.Count; }
    }

    public void ClearCaches()
    {
        lock (_cacheLock)
        {
            _channelCache.Clear();
            _channelLru.Clear();
            _globalByName = null;
            _globalPickerItems = null;
            _globalExpiresAtUtc = DateTimeOffset.MinValue;
        }
    }

    private void OnMemoryTrim(MemoryTrimTier tier)
    {
        lock (_cacheLock)
        {
            if (tier >= MemoryTrimTier.Deep)
            {
                _channelCache.Clear();
                _channelLru.Clear();
                _globalByName = null;
                _globalPickerItems = null;
                _globalExpiresAtUtc = DateTimeOffset.MinValue;
                return;
            }

            DateTimeOffset now = DateTimeOffset.UtcNow;
            var expired = new List<string>();
            foreach (var kv in _channelCache)
            {
                if (kv.Value.ExpiresAtUtc <= now) expired.Add(kv.Key);
            }
            foreach (string key in expired)
            {
                if (_channelCache.Remove(key, out var entry))
                {
                    _channelLru.Remove(entry.Node);
                }
            }

            if (tier == MemoryTrimTier.Normal)
            {
                int target = MaxCachedChannels / 2;
                while (_channelCache.Count > target && _channelLru.Last != null)
                {
                    LinkedListNode<string> tail = _channelLru.Last;
                    _channelLru.RemoveLast();
                    _channelCache.Remove(tail.Value);
                }
            }
        }
    }

    private sealed class MergedEmoteDictionary(
        IReadOnlyDictionary<string, TwitchThirdPartyEmote> channelOnly,
        IReadOnlyDictionary<string, TwitchThirdPartyEmote> globals) : IReadOnlyDictionary<string, TwitchThirdPartyEmote>
    {
        public TwitchThirdPartyEmote this[string key] =>
            channelOnly.TryGetValue(key, out var c) ? c : globals[key];

        public IEnumerable<string> Keys
        {
            get
            {
                foreach (string k in channelOnly.Keys) yield return k;
                foreach (string k in globals.Keys)
                {
                    if (!channelOnly.ContainsKey(k)) yield return k;
                }
            }
        }

        public IEnumerable<TwitchThirdPartyEmote> Values
        {
            get
            {
                foreach (var v in channelOnly.Values) yield return v;
                foreach (var kv in globals)
                {
                    if (!channelOnly.ContainsKey(kv.Key)) yield return kv.Value;
                }
            }
        }

        public int Count
        {
            get
            {
                int extra = 0;
                foreach (string k in globals.Keys)
                {
                    if (!channelOnly.ContainsKey(k)) extra++;
                }
                return channelOnly.Count + extra;
            }
        }

        public bool ContainsKey(string key) => channelOnly.ContainsKey(key) || globals.ContainsKey(key);

        public bool TryGetValue(string key, out TwitchThirdPartyEmote value) =>
            channelOnly.TryGetValue(key, out value!) || globals.TryGetValue(key, out value!);

        public IEnumerator<KeyValuePair<string, TwitchThirdPartyEmote>> GetEnumerator()
        {
            foreach (var kv in channelOnly) yield return kv;
            foreach (var kv in globals)
            {
                if (!channelOnly.ContainsKey(kv.Key)) yield return kv;
            }
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public async Task<TwitchThirdPartyEmotePack> GetEmotesForChannelAsync(
        string? broadcasterId,
        CancellationToken cancellationToken = default)
    {
        _ = _trimToken;
        string key = broadcasterId?.Trim() ?? string.Empty;

        Dictionary<string, TwitchThirdPartyEmote>? cachedChannel = null;
        List<TwitchEmotePickerItem>? cachedChannelPicker = null;
        Dictionary<string, TwitchThirdPartyEmote>? globals = null;
        List<TwitchEmotePickerItem>? globalPicker = null;

        lock (_cacheLock)
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            if (_globalByName != null && _globalPickerItems != null && _globalExpiresAtUtc > now)
            {
                globals = _globalByName;
                globalPicker = _globalPickerItems;
            }
            if (!string.IsNullOrEmpty(key) && _channelCache.TryGetValue(key, out var cached) && cached.ExpiresAtUtc > now)
            {
                _channelLru.Remove(cached.Node);
                _channelLru.AddFirst(cached.Node);
                cachedChannel = cached.ChannelOnly;
                cachedChannelPicker = cached.ChannelPicker;
            }
        }

        Task<(Dictionary<string, TwitchThirdPartyEmote> ByName, List<TwitchEmotePickerItem> Picker)> globalTask =
            globals != null && globalPicker != null
                ? Task.FromResult((globals, globalPicker))
                : GetGlobalEmotesDedupedAsync(cancellationToken);

        Task<(Dictionary<string, TwitchThirdPartyEmote> ByName, List<TwitchEmotePickerItem> Picker)> channelTask;
        if (string.IsNullOrEmpty(key))
        {
            channelTask = Task.FromResult((new Dictionary<string, TwitchThirdPartyEmote>(StringComparer.Ordinal), new List<TwitchEmotePickerItem>()));
        }
        else if (cachedChannel != null && cachedChannelPicker != null)
        {
            channelTask = Task.FromResult((cachedChannel, cachedChannelPicker));
        }
        else
        {
            channelTask = FetchAndCacheChannelOnlyAsync(key, cancellationToken);
        }

        await Task.WhenAll(globalTask, channelTask).ConfigureAwait(false);
        var (gMap, gPicker) = await globalTask.ConfigureAwait(false);
        var (cMap, cPicker) = await channelTask.ConfigureAwait(false);

        if (cMap.Count == 0)
        {
            return new TwitchThirdPartyEmotePack(gMap, gPicker);
        }
        if (gMap.Count == 0)
        {
            return new TwitchThirdPartyEmotePack(cMap, cPicker);
        }

        var mergedPicker = new List<TwitchEmotePickerItem>(cPicker.Count + gPicker.Count);
        mergedPicker.AddRange(cPicker);
        foreach (TwitchEmotePickerItem gi in gPicker)
        {
            if (!cMap.ContainsKey(gi.Name))
            {
                mergedPicker.Add(gi);
            }
        }
        return new TwitchThirdPartyEmotePack(new MergedEmoteDictionary(cMap, gMap), mergedPicker);
    }

    private async Task<(Dictionary<string, TwitchThirdPartyEmote> ByName, List<TwitchEmotePickerItem> Picker)> FetchAndCacheChannelOnlyAsync(
        string key,
        CancellationToken cancellationToken)
    {
        Task<List<TwitchThirdPartyEmote>> bttvChannel = GetOrFetchDedupedAsync($"bttv:c:{key}", () => FetchBttvChannelAsync(key, CancellationToken.None), cancellationToken);
        Task<List<TwitchThirdPartyEmote>> ffzChannel = GetOrFetchDedupedAsync($"ffz:c:{key}", () => FetchFfzChannelAsync(key, CancellationToken.None), cancellationToken);
        Task<List<TwitchThirdPartyEmote>> sevenTvChannel = GetOrFetchDedupedAsync($"7tv:c:{key}", () => Fetch7TvChannelAsync(key, CancellationToken.None), cancellationToken);
        await Task.WhenAll(bttvChannel, ffzChannel, sevenTvChannel).ConfigureAwait(false);

        var byName = new Dictionary<string, TwitchThirdPartyEmote>(StringComparer.Ordinal);
        void Merge(List<TwitchThirdPartyEmote> list)
        {
            foreach (TwitchThirdPartyEmote em in list)
            {
                if (string.IsNullOrWhiteSpace(em.Name) || string.IsNullOrWhiteSpace(em.ImageUrl)) continue;
                byName[em.Name] = em;
            }
        }

        Merge(await bttvChannel.ConfigureAwait(false));
        Merge(await ffzChannel.ConfigureAwait(false));
        Merge(await sevenTvChannel.ConfigureAwait(false));

        var picker = new List<TwitchEmotePickerItem>(byName.Count);
        foreach (TwitchThirdPartyEmote em in byName.Values)
        {
            picker.Add(new TwitchEmotePickerItem($"{em.Provider}:{em.Name}", em.Name, em.ImageUrl, em.Provider));
        }

        if (byName.Count > 0)
        {
            lock (_cacheLock)
            {
                if (_channelCache.TryGetValue(key, out var existing))
                {
                    _channelLru.Remove(existing.Node);
                    _channelCache.Remove(key);
                }

                while (_channelCache.Count >= MaxCachedChannels && _channelLru.Last != null)
                {
                    LinkedListNode<string> tail = _channelLru.Last;
                    _channelLru.RemoveLast();
                    _channelCache.Remove(tail.Value);
                }

                LinkedListNode<string> node = _channelLru.AddFirst(key);
                _channelCache[key] = (byName, picker, DateTimeOffset.UtcNow.Add(ChannelCacheTtl), node);
            }
        }

        return (byName, picker);
    }

    private async Task<(Dictionary<string, TwitchThirdPartyEmote> ByName, List<TwitchEmotePickerItem> Picker)> GetGlobalEmotesDedupedAsync(CancellationToken ct)
    {
        Task<List<TwitchThirdPartyEmote>> bttv = GetOrFetchDedupedAsync("bttv:global", () => FetchBttvGlobalAsync(CancellationToken.None), ct);
        Task<List<TwitchThirdPartyEmote>> ffz = GetOrFetchDedupedAsync("ffz:global", () => FetchFfzGlobalAsync(CancellationToken.None), ct);
        Task<List<TwitchThirdPartyEmote>> sevenTv = GetOrFetchDedupedAsync("7tv:global", () => Fetch7TvGlobalAsync(CancellationToken.None), ct);
        await Task.WhenAll(bttv, ffz, sevenTv).ConfigureAwait(false);

        var dict = new Dictionary<string, TwitchThirdPartyEmote>(StringComparer.Ordinal);
        void Merge(List<TwitchThirdPartyEmote> list)
        {
            foreach (TwitchThirdPartyEmote em in list)
            {
                if (!string.IsNullOrWhiteSpace(em.Name) && !string.IsNullOrWhiteSpace(em.ImageUrl)) dict[em.Name] = em;
            }
        }

        Merge(await bttv.ConfigureAwait(false));
        Merge(await ffz.ConfigureAwait(false));
        Merge(await sevenTv.ConfigureAwait(false));

        var picker = new List<TwitchEmotePickerItem>(dict.Count);
        foreach (TwitchThirdPartyEmote em in dict.Values)
        {
            picker.Add(new TwitchEmotePickerItem($"{em.Provider}:{em.Name}", em.Name, em.ImageUrl, em.Provider));
        }

        if (dict.Count > 0)
        {
            lock (_cacheLock)
            {
                _globalByName = dict;
                _globalPickerItems = picker;
                _globalExpiresAtUtc = DateTimeOffset.UtcNow.Add(GlobalCacheTtl);
            }
        }

        return (dict, picker);
    }

    private async Task<List<TwitchThirdPartyEmote>> GetOrFetchDedupedAsync(
        string key,
        Func<Task<List<TwitchThirdPartyEmote>>> factory,
        CancellationToken ct)
    {
        Task<List<TwitchThirdPartyEmote>> task = _inFlightFetches.GetOrAdd(key, k => RunAndRemoveAsync(k, factory));
        return ct.CanBeCanceled
            ? await task.WaitAsync(ct).ConfigureAwait(false)
            : await task.ConfigureAwait(false);
    }

    private async Task<List<TwitchThirdPartyEmote>> RunAndRemoveAsync(string key, Func<Task<List<TwitchThirdPartyEmote>>> factory)
    {
        try
        {
            return await factory().ConfigureAwait(false);
        }
        finally
        {
            _inFlightFetches.TryRemove(key, out _);
        }
    }

    private async Task<JsonDocument?> TryFetchJsonAsync(string url, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            using HttpResponseMessage res = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode) return null;
            await using var stream = await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            return await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            return null;
        }
    }

    private async Task<List<TwitchThirdPartyEmote>> FetchBttvGlobalAsync(CancellationToken ct)
    {
        using JsonDocument? doc = await TryFetchJsonAsync("https://api.betterttv.net/3/cached/emotes/global", ct).ConfigureAwait(false);
        return doc != null ? ParseBttvArray(doc.RootElement) : [];
    }

    private async Task<List<TwitchThirdPartyEmote>> FetchBttvChannelAsync(string broadcasterId, CancellationToken ct)
    {
        using JsonDocument? doc = await TryFetchJsonAsync($"https://api.betterttv.net/3/cached/users/twitch/{Uri.EscapeDataString(broadcasterId)}", ct).ConfigureAwait(false);
        if (doc == null || doc.RootElement.ValueKind != JsonValueKind.Object) return [];
        var list = new List<TwitchThirdPartyEmote>();
        if (doc.RootElement.TryGetProperty("channelEmotes", out JsonElement ce)) list.AddRange(ParseBttvArray(ce));
        if (doc.RootElement.TryGetProperty("sharedEmotes", out JsonElement se)) list.AddRange(ParseBttvArray(se));
        return list;
    }

    internal static List<TwitchThirdPartyEmote> ParseBttvArray(JsonElement arr)
    {
        var list = new List<TwitchThirdPartyEmote>();
        if (arr.ValueKind != JsonValueKind.Array) return list;
        foreach (JsonElement item in arr.EnumerateArray())
        {
            string id = item.TryGetProperty("id", out JsonElement idEl) ? idEl.GetString() ?? string.Empty : string.Empty;
            string code = item.TryGetProperty("code", out JsonElement codeEl) ? codeEl.GetString() ?? string.Empty : string.Empty;
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(code)) continue;
            list.Add(new TwitchThirdPartyEmote(code, $"https://cdn.betterttv.net/emote/{id}/2x", "BTTV", false));
        }
        return list;
    }

    private async Task<List<TwitchThirdPartyEmote>> FetchFfzGlobalAsync(CancellationToken ct)
    {
        using JsonDocument? doc = await TryFetchJsonAsync("https://api.frankerfacez.com/v1/set/global", ct).ConfigureAwait(false);
        return doc != null ? ParseFfzSets(doc.RootElement) : [];
    }

    private async Task<List<TwitchThirdPartyEmote>> FetchFfzChannelAsync(string broadcasterId, CancellationToken ct)
    {
        using JsonDocument? doc = await TryFetchJsonAsync($"https://api.frankerfacez.com/v1/room/id/{Uri.EscapeDataString(broadcasterId)}", ct).ConfigureAwait(false);
        return doc != null ? ParseFfzSets(doc.RootElement) : [];
    }

    internal static List<TwitchThirdPartyEmote> ParseFfzSets(JsonElement root)
    {
        var list = new List<TwitchThirdPartyEmote>();
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("sets", out JsonElement sets) || sets.ValueKind != JsonValueKind.Object)
        {
            return list;
        }

        foreach (JsonProperty setProp in sets.EnumerateObject())
        {
            if (setProp.Value.ValueKind != JsonValueKind.Object ||
                !setProp.Value.TryGetProperty("emoticons", out JsonElement emotes) ||
                emotes.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (JsonElement em in emotes.EnumerateArray())
            {
                string name = em.TryGetProperty("name", out JsonElement nEl) ? nEl.GetString() ?? string.Empty : string.Empty;
                if (string.IsNullOrWhiteSpace(name) || !em.TryGetProperty("urls", out JsonElement urls) || urls.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                string? url = null;
                foreach (string scale in FfzScales)
                {
                    if (urls.TryGetProperty(scale, out JsonElement uEl) && uEl.ValueKind == JsonValueKind.String)
                    {
                        url = uEl.GetString();
                        break;
                    }
                }
                if (string.IsNullOrWhiteSpace(url)) continue;
                if (url.StartsWith("//", StringComparison.Ordinal)) url = "https:" + url;
                list.Add(new TwitchThirdPartyEmote(name, url, "FFZ", false));
            }
        }
        return list;
    }

    private async Task<List<TwitchThirdPartyEmote>> Fetch7TvGlobalAsync(CancellationToken ct)
    {
        using JsonDocument? doc = await TryFetchJsonAsync("https://7tv.io/v3/emote-sets/global", ct).ConfigureAwait(false);
        return doc != null ? Parse7TvEmoteSet(doc.RootElement) : [];
    }

    private async Task<List<TwitchThirdPartyEmote>> Fetch7TvChannelAsync(string broadcasterId, CancellationToken ct)
    {
        using JsonDocument? doc = await TryFetchJsonAsync($"https://7tv.io/v3/users/twitch/{Uri.EscapeDataString(broadcasterId)}", ct).ConfigureAwait(false);
        if (doc == null || doc.RootElement.ValueKind != JsonValueKind.Object) return [];
        if (doc.RootElement.TryGetProperty("emote_set", out JsonElement setEl))
        {
            return Parse7TvEmoteSet(setEl);
        }
        return [];
    }

    internal static List<TwitchThirdPartyEmote> Parse7TvEmoteSet(JsonElement setObj)
    {
        var list = new List<TwitchThirdPartyEmote>();
        if (setObj.ValueKind != JsonValueKind.Object ||
            !setObj.TryGetProperty("emotes", out JsonElement emotes) ||
            emotes.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        foreach (JsonElement em in emotes.EnumerateArray())
        {
            string name = em.TryGetProperty("name", out JsonElement nEl) ? nEl.GetString() ?? string.Empty : string.Empty;
            string id = em.TryGetProperty("id", out JsonElement idEl) ? idEl.GetString() ?? string.Empty : string.Empty;
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(id)) continue;

            bool zeroWidth = false;
            if (em.TryGetProperty("flags", out JsonElement fEl) && fEl.TryGetInt32(out int flags))
            {
                zeroWidth = (flags & 1) != 0;
            }
            else if (em.TryGetProperty("data", out JsonElement dataEl) &&
                     dataEl.ValueKind == JsonValueKind.Object &&
                     dataEl.TryGetProperty("flags", out JsonElement dfEl) && dfEl.TryGetInt32(out int dflags))
            {
                zeroWidth = (dflags & 256) != 0;
            }

            string url = $"https://cdn.7tv.app/emote/{id}/2x.webp";
            list.Add(new TwitchThirdPartyEmote(name, url, "7TV", zeroWidth));
        }
        return list;
    }
}
