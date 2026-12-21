using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Lumiere.Application.Streaming.Ports;
using Lumiere.Domain.Streaming.Models;

namespace Lumiere.Infrastructure.Streaming.Storage;

/// <summary>
/// Persists the local ECDH P-256 identity encrypted with Windows DPAPI (CryptProtectData),
/// paired peer ACL records, and offline catalog snapshots under LocalApplicationData.
/// </summary>
public sealed class DpapiTrustedPeerStore : ITrustedPeerStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _rootDir;
    private readonly string _identityPath;
    private readonly string _peersPath;
    private readonly string _catalogsDir;
    private readonly SemaphoreSlim _ioLock = new(1, 1);

    private sealed record StoredIdentityDto(string PeerId, string DisplayName, string PublicKeyBase64, string ProtectedPrivateKeyBase64);

    public DpapiTrustedPeerStore(string? storageRootDirectory = null)
    {
        _rootDir = storageRootDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LumiereMediaPlayer",
            "Lumex");

        _identityPath = Path.Combine(_rootDir, "identity.dat");
        _peersPath = Path.Combine(_rootDir, "peers.json");
        _catalogsDir = Path.Combine(_rootDir, "catalogs");
    }

    public async Task<DeviceIdentity> GetOrCreateDeviceIdentityAsync(string defaultDisplayName, CancellationToken ct)
    {
        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(_rootDir);

            if (File.Exists(_identityPath))
            {
                string json = await File.ReadAllTextAsync(_identityPath, ct).ConfigureAwait(false);
                var dto = JsonSerializer.Deserialize<StoredIdentityDto>(json, JsonOptions);
                if (dto != null)
                {
                    byte[] protectedBytes = Convert.FromBase64String(dto.ProtectedPrivateKeyBase64);
                    byte[] rawPrivate = UnprotectBytes(protectedBytes);
                    try
                    {
                        return new DeviceIdentity(
                            new PeerId(dto.PeerId),
                            dto.DisplayName,
                            dto.PublicKeyBase64,
                            Convert.ToBase64String(rawPrivate));
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(rawPrivate);
                    }
                }
            }

            using var ecdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
            byte[] pubSpki = ecdh.PublicKey.ExportSubjectPublicKeyInfo();
            byte[] privPkcs8 = ecdh.ExportPkcs8PrivateKey();
            try
            {
                var peerId = PeerId.FromPublicKey(pubSpki);
                string displayName = string.IsNullOrWhiteSpace(defaultDisplayName) ? Environment.MachineName : defaultDisplayName.Trim();
                string pubBase64 = Convert.ToBase64String(pubSpki);
                string privBase64 = Convert.ToBase64String(privPkcs8);

                var newDto = new StoredIdentityDto(
                    peerId.Value,
                    displayName,
                    pubBase64,
                    Convert.ToBase64String(ProtectBytes(privPkcs8)));

                await File.WriteAllTextAsync(_identityPath, JsonSerializer.Serialize(newDto, JsonOptions), ct).ConfigureAwait(false);
                return new DeviceIdentity(peerId, displayName, pubBase64, privBase64);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(privPkcs8);
            }
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task UpdateLocalDisplayNameAsync(string displayName, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(displayName))
        {
            return;
        }

        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_identityPath))
            {
                return;
            }

            string json = await File.ReadAllTextAsync(_identityPath, ct).ConfigureAwait(false);
            var dto = JsonSerializer.Deserialize<StoredIdentityDto>(json, JsonOptions);
            if (dto == null)
            {
                return;
            }

            var updated = dto with { DisplayName = displayName.Trim() };
            await File.WriteAllTextAsync(_identityPath, JsonSerializer.Serialize(updated, JsonOptions), ct).ConfigureAwait(false);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task<IReadOnlyList<TrustedPeerRecord>> GetTrustedPeersAsync(CancellationToken ct)
    {
        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_peersPath))
            {
                return Array.Empty<TrustedPeerRecord>();
            }

            string json = await File.ReadAllTextAsync(_peersPath, ct).ConfigureAwait(false);
            return JsonSerializer.Deserialize<List<TrustedPeerRecord>>(json, JsonOptions) ?? new List<TrustedPeerRecord>();
        }
        catch
        {
            return Array.Empty<TrustedPeerRecord>();
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task SaveTrustedPeerAsync(TrustedPeerRecord peer, CancellationToken ct)
    {
        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(_rootDir);
            var peers = await ReadPeersUnsafeAsync(ct).ConfigureAwait(false);
            int idx = peers.FindIndex(p => p.Id == peer.Id);
            if (idx >= 0)
            {
                peers[idx] = peer;
            }
            else
            {
                peers.Add(peer);
            }

            await File.WriteAllTextAsync(_peersPath, JsonSerializer.Serialize(peers, JsonOptions), ct).ConfigureAwait(false);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task RemoveTrustedPeerAsync(PeerId peerId, CancellationToken ct)
    {
        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var peers = await ReadPeersUnsafeAsync(ct).ConfigureAwait(false);
            peers.RemoveAll(p => p.Id == peerId);
            Directory.CreateDirectory(_rootDir);
            await File.WriteAllTextAsync(_peersPath, JsonSerializer.Serialize(peers, JsonOptions), ct).ConfigureAwait(false);

            string catFile = ResolveCatalogPath(peerId);
            if (File.Exists(catFile))
            {
                File.Delete(catFile);
            }
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task<VirtualCatalogSnapshot?> GetCachedCatalogAsync(PeerId peerId, CancellationToken ct)
    {
        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            string catFile = ResolveCatalogPath(peerId);
            if (!File.Exists(catFile))
            {
                return null;
            }

            string json = await File.ReadAllTextAsync(catFile, ct).ConfigureAwait(false);
            return JsonSerializer.Deserialize<VirtualCatalogSnapshot>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task SaveCachedCatalogAsync(VirtualCatalogSnapshot snapshot, CancellationToken ct)
    {
        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(_catalogsDir);
            string catFile = ResolveCatalogPath(snapshot.OwnerPeerId);
            await File.WriteAllTextAsync(catFile, JsonSerializer.Serialize(snapshot, JsonOptions), ct).ConfigureAwait(false);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    private string ResolveCatalogPath(PeerId peerId)
    {
        if (peerId.IsEmpty)
        {
            throw new ArgumentException("PeerId cannot be empty.", nameof(peerId));
        }

        string root = Path.GetFullPath(_catalogsDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string candidate = Path.GetFullPath(Path.Combine(root, $"{peerId.Value}.json"));
        if (!candidate.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException("Catalog path escaped catalogs directory.");
        }

        return candidate;
    }

    private async Task<List<TrustedPeerRecord>> ReadPeersUnsafeAsync(CancellationToken ct)
    {
        if (!File.Exists(_peersPath))
        {
            return new List<TrustedPeerRecord>();
        }

        // Propagate parse/I/O failures on write paths so transient corruption never silently wipes saved trust records or revocations.
        string json = await File.ReadAllTextAsync(_peersPath, ct).ConfigureAwait(false);
        return JsonSerializer.Deserialize<List<TrustedPeerRecord>>(json, JsonOptions) ?? new List<TrustedPeerRecord>();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Auto)]
    private static extern bool CryptProtectData(
        ref DataBlob pDataIn,
        string? szDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Auto)]
    private static extern bool CryptUnprotectData(
        ref DataBlob pDataIn,
        IntPtr ppszDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DataBlob pDataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private static byte[] ProtectBytes(byte[] plain)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("DPAPI identity key protection requires Windows.");
        }

        IntPtr ptr = Marshal.AllocHGlobal(plain.Length);
        try
        {
            Marshal.Copy(plain, 0, ptr, plain.Length);
            var inBlob = new DataBlob { cbData = plain.Length, pbData = ptr };
            if (!CryptProtectData(ref inBlob, "LumexIdentity", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1 /* CRYPTPROTECT_UI_FORBIDDEN */, out var outBlob))
            {
                throw new CryptographicException(Marshal.GetLastWin32Error());
            }

            try
            {
                byte[] encrypted = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, encrypted, 0, outBlob.cbData);
                return encrypted;
            }
            finally
            {
                if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
            }
        }
        finally
        {
            ZeroUnmanaged(ptr, plain.Length);
            Marshal.FreeHGlobal(ptr);
        }
    }

    private static byte[] UnprotectBytes(byte[] encrypted)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("DPAPI identity key unprotection requires Windows.");
        }

        IntPtr ptr = Marshal.AllocHGlobal(encrypted.Length);
        try
        {
            Marshal.Copy(encrypted, 0, ptr, encrypted.Length);
            var inBlob = new DataBlob { cbData = encrypted.Length, pbData = ptr };
            if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out var outBlob))
            {
                throw new CryptographicException(Marshal.GetLastWin32Error());
            }

            try
            {
                byte[] plain = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, plain, 0, outBlob.cbData);
                return plain;
            }
            finally
            {
                if (outBlob.pbData != IntPtr.Zero)
                {
                    ZeroUnmanaged(outBlob.pbData, outBlob.cbData);
                    LocalFree(outBlob.pbData);
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    private static unsafe void ZeroUnmanaged(IntPtr ptr, int length)
    {
        if (ptr != IntPtr.Zero && length > 0)
        {
            new Span<byte>((void*)ptr, length).Clear();
        }
    }
}
