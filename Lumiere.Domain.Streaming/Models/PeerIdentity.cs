using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lumiere.Domain.Streaming.Models;

/// <summary>
/// Stable cryptographic identifier derived from the SHA-256 digest of a peer's public identity key.
/// </summary>
[JsonConverter(typeof(PeerIdJsonConverter))]
public readonly record struct PeerId
{
    public string Value { get; }

    public PeerId(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("PeerId cannot be null or whitespace.", nameof(value));
        }

        string normalized = value.Trim().ToLowerInvariant();
        if (normalized.Length > 64)
        {
            throw new ArgumentException("PeerId exceeds maximum length of 64 hex characters.", nameof(value));
        }

        for (int i = 0; i < normalized.Length; i++)
        {
            char c = normalized[i];
            bool isHex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f');
            if (!isHex)
            {
                throw new ArgumentException("PeerId must contain only hexadecimal characters.", nameof(value));
            }
        }

        Value = normalized;
    }

    public bool IsEmpty => string.IsNullOrEmpty(Value);

    public string ShortLabel => Value.Length >= 8 ? Value[..8] : Value;

    public static PeerId FromPublicKey(ReadOnlySpan<byte> subjectPublicKeyInfo)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(subjectPublicKeyInfo, hash);
        return new PeerId(Convert.ToHexString(hash).ToLowerInvariant());
    }

    public static PeerId FromPublicKeyBase64(string publicKeyBase64)
    {
        var bytes = Convert.FromBase64String(publicKeyBase64);
        return FromPublicKey(bytes);
    }

    public static string ComputeShortAuthString(PeerId left, PeerId right, ReadOnlySpan<byte> sessionNonce)
    {
        var orderedFirst = string.CompareOrdinal(left.Value, right.Value) <= 0 ? left.Value : right.Value;
        var orderedSecond = string.CompareOrdinal(left.Value, right.Value) <= 0 ? right.Value : left.Value;
        var input = Encoding.UTF8.GetBytes($"{orderedFirst}|{orderedSecond}|");
        var combined = new byte[input.Length + sessionNonce.Length];
        input.CopyTo(combined, 0);
        sessionNonce.CopyTo(combined.AsSpan(input.Length));

        Span<byte> digest = stackalloc byte[32];
        SHA256.HashData(combined, digest);
        uint numeric = (uint)((digest[0] << 24) | (digest[1] << 16) | (digest[2] << 8) | digest[3]) % 1_000_000u;
        return numeric.ToString("D6");
    }

    public override string ToString() => Value;
}

public sealed class PeerIdJsonConverter : JsonConverter<PeerId>
{
    public override PeerId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            string? val = reader.GetString();
            return string.IsNullOrWhiteSpace(val) ? default : new PeerId(val);
        }

        if (reader.TokenType == JsonTokenType.StartObject)
        {
            string? found = null;
            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                if (reader.TokenType == JsonTokenType.PropertyName)
                {
                    string prop = reader.GetString() ?? string.Empty;
                    reader.Read();
                    if (string.Equals(prop, "value", StringComparison.OrdinalIgnoreCase) && reader.TokenType == JsonTokenType.String)
                    {
                        found = reader.GetString();
                    }
                    else
                    {
                        reader.Skip();
                    }
                }
            }
            return string.IsNullOrWhiteSpace(found) ? default : new PeerId(found);
        }

        return default;
    }

    public override void Write(Utf8JsonWriter writer, PeerId value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value.Value ?? string.Empty);
    }
}

[Flags]
public enum SharePermissions
{
    None = 0,
    BrowseCatalog = 1 << 0,
    StreamDirect = 1 << 1,
    StreamVariable = 1 << 2,
    All = BrowseCatalog | StreamDirect | StreamVariable
}

/// <summary>
/// Persisted trust relationship and host ACLs for a mutually paired peer device.
/// </summary>
public sealed record TrustedPeerRecord
{
    public required PeerId Id { get; init; }
    public required string DisplayName { get; init; }
    public required string PublicKeyBase64 { get; init; }
    public IReadOnlyList<Guid> AllowedShareIds { get; init; } = Array.Empty<Guid>();
    public long MaxUploadBitsPerSecond { get; init; } // 0 = inherit host global cap
    public bool AllowLiveTranscode { get; init; } = true;
    public SharePermissions Permissions { get; init; } = SharePermissions.All;
    public DateTimeOffset PairedAtUtc { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset LastSeenUtc { get; init; } = DateTimeOffset.UtcNow;
    public bool IsRevoked { get; init; }

    public bool CanAccessShare(Guid shareId)
    {
        if (IsRevoked || !Permissions.HasFlag(SharePermissions.BrowseCatalog))
        {
            return false;
        }

        // Empty ACL means all shared roots are accessible unless narrowed by explicit folder selection.
        if (AllowedShareIds.Count == 0)
        {
            return true;
        }

        for (int i = 0; i < AllowedShareIds.Count; i++)
        {
            if (AllowedShareIds[i] == shareId)
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// Short-lived pairing invite token exchanged once to establish a persistent two-way peer trust.
/// </summary>
public sealed record PairingInvite(
    string InviteCode,
    PeerId HostPeerId,
    string HostDisplayName,
    string HostPublicKeyBase64,
    string ShortAuthString,
    DateTimeOffset ExpiresAtUtc,
    bool SingleUse = true)
{
    public bool IsExpiredAt(DateTimeOffset nowUtc) => nowUtc >= ExpiresAtUtc;
}

/// <summary>
/// Host-level safety guardrails limiting concurrent peers, upload bandwidth, and GPU transcoding load.
/// </summary>
public sealed record ShareSessionPolicy
{
    public int MaxConcurrentPeers { get; init; } = 3;
    public int MaxConcurrentTranscodes { get; init; } = 1;
    public long GlobalMaxUploadBitsPerSecond { get; init; } // 0 = uncapped
    public bool AllowLiveTranscoding { get; init; } = true;
    public bool AllowDirectOverRelayByDefault { get; init; }
    public TimeSpan SessionTokenTtl { get; init; } = TimeSpan.FromMinutes(15);
}

/// <summary>
/// Short-lived, per-session authorization token scoped to a peer and optional share/media target.
/// </summary>
public sealed record ScopedSessionToken(
    Guid TokenId,
    PeerId IssuedToPeerId,
    Guid? ScopedShareId,
    Guid? ScopedVirtualMediaId,
    DateTimeOffset IssuedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    bool IsRevoked = false)
{
    public bool IsValidAt(DateTimeOffset nowUtc, PeerId presenterPeerId, Guid? requestedShareId = null, Guid? requestedMediaId = null)
    {
        if (IsRevoked || nowUtc >= ExpiresAtUtc || IssuedToPeerId != presenterPeerId)
        {
            return false;
        }

        if (ScopedShareId.HasValue && ScopedShareId.Value != requestedShareId)
        {
            return false;
        }

        if (ScopedVirtualMediaId.HasValue && ScopedVirtualMediaId.Value != requestedMediaId)
        {
            return false;
        }

        return true;
    }
}
