using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lumiere.Application.Streaming.Ports;
using Lumiere.Domain.Streaming.Models;
using static Lumiere.Infrastructure.Streaming.Transport.LibDataChannelInterop;

namespace Lumiere.Infrastructure.Streaming.Transport;

/// <summary>
/// WebRTC DataChannel transport powered by native libdatachannel (ICE, STUN, optional BYO-TURN, DTLS 1.3).
/// Uses non-trickle complete SDP gathering to minimize HTTP mailbox round-trips and 4 MB SCTP HSTCP buffers.
/// </summary>
public sealed class LibDataChannelPeerTransport : IPeerTransport
{
    private const int SctpBufferBytes = 8 * 1024 * 1024;
    private const int MaxMessageSizeBytes = 256 * 1024;
    private const uint FragmentMagic = 0x4C584631; // "LXF1" internal WebRTC chunk fragment header
    private const int FragmentHeaderBytes = 16;
    private const int MaxFragmentPayloadBytes = 192 * 1024;
    private const int SctpBufferedHighWaterBytes = 4 * 1024 * 1024;
    private const int WanSendHighWaterBytes = 1 * 1024 * 1024;
    private const int TurnSendHighWaterBytes = 512 * 1024;
    private const int ControlHighWaterBytes = 256 * 1024;
    private const int SctpBufferedLowWaterBytes = 256 * 1024;

    /// <summary>
    /// Returns a link-aware per-channel SCTP send buffer high-water cap to prevent bufferbloat on WAN/hotspot/relay links.
    /// </summary>
    public static int GetSendHighWaterBytes(TransportLinkType linkType) => linkType switch
    {
        TransportLinkType.LocalHost => SctpBufferedHighWaterBytes,
        TransportLinkType.LanDirect => SctpBufferedHighWaterBytes,
        TransportLinkType.VirtualLanDirect => SctpBufferedHighWaterBytes,
        TransportLinkType.PortMappedDirectP2P => WanSendHighWaterBytes,
        TransportLinkType.WanStunDirectP2P => WanSendHighWaterBytes,
        TransportLinkType.TurnRelayed => TurnSendHighWaterBytes,
        _ => WanSendHighWaterBytes
    };

    private static int _globalInitialized;
    private static long _nextCallbackToken;
    private static readonly ConcurrentDictionary<IntPtr, RtcPeerSession> _sessionsByToken = new();
    private static readonly ConcurrentDictionary<IntPtr, RtcChannelBinding> _channelsByToken = new();
    private readonly ConcurrentDictionary<PeerId, RtcPeerSession> _sessions = new();

    // Pinned static delegates so GC never collects native callback targets.
    private static readonly unsafe RtcDescriptionCallback OnLocalDescCb = HandleLocalDescription;
    private static readonly unsafe RtcGatheringStateCallback OnGatheringStateCb = HandleGatheringState;
    private static readonly unsafe RtcStateChangeCallback OnStateChangeCb = HandleStateChange;
    private static readonly unsafe RtcDataChannelCallback OnDataChannelCb = HandleDataChannel;
    private static readonly unsafe RtcOpenCallback OnChannelOpenCb = HandleChannelOpen;
    private static readonly unsafe RtcClosedCallback OnChannelClosedCb = HandleChannelClosed;
    private static readonly unsafe RtcMessageCallback OnChannelMessageCb = HandleChannelMessage;
    private static readonly unsafe RtcBufferedAmountLowCallback OnChannelBufferedLowCb = HandleChannelBufferedAmountLow;

    public LibDataChannelPeerTransport()
    {
        EnsureGlobalSctpInit();
    }

    /// <summary>
    /// Stops native libdatachannel worker threads during final process shutdown after all sessions are disposed.
    /// </summary>
    public static void ShutdownNativeRuntime()
    {
        if (Interlocked.Exchange(ref _globalInitialized, 0) == 0)
        {
            return;
        }

        try
        {
            rtcCleanup();
        }
        catch
        {
        }
    }

    private static unsafe void EnsureGlobalSctpInit()
    {
        if (Interlocked.Exchange(ref _globalInitialized, 1) != 0)
        {
            return;
        }

        try
        {
            rtcInitLogger(RtcLogLevel.Warning, IntPtr.Zero);
            var sctp = new RtcSctpSettings
            {
                RecvBufferSize = SctpBufferBytes,
                SendBufferSize = SctpBufferBytes,
                MaxChunksOnQueue = 4096,
                InitialCongestionWindow = 64,
                MaxBurst = 0,
                CongestionControlModule = 1, // HSTCP for high-BDP Wi-Fi streams
                DelayedSackTimeMs = 25,
                MinRetransmitTimeoutMs = 200,
                MaxRetransmitTimeoutMs = 2000,
                InitialRetransmitTimeoutMs = 400,
                MaxRetransmitAttempts = 8,
                HeartbeatIntervalMs = 5000
            };
            rtcSetSctpSettings(&sctp);
        }
        catch
        {
            // Deferred to runtime when native datachannel.dll is present.
        }
    }

    public async Task<(string SdpOrEndpointOffer, TransportLinkType CandidateHint)> CreateOfferAsync(
        PeerId localPeerId,
        PeerId remotePeerId,
        PeerLinkEndpoints endpoints,
        CancellationToken ct)
    {
        if (_sessions.TryRemove(remotePeerId, out var previousSession))
        {
            try { await previousSession.DisposeAsync().ConfigureAwait(false); } catch { }
        }

        var session = CreateNativePeerSession(remotePeerId, endpoints, _sessions.IsEmpty);
        _sessions[remotePeerId] = session;

        // Open 1 dedicated Control channel + 3 striped Bulk channels so Control never stalls behind movie chunks.
        session.CreateDataChannels();

        SetLocalOfferDescription(session.PeerConnectionId);

        string sdp = await session.WaitCompleteLocalSdpAsync(TimeSpan.FromSeconds(8), ct).ConfigureAwait(false);
        return (sdp, endpoints.PortMappedUdpPort.HasValue ? TransportLinkType.PortMappedDirectP2P : TransportLinkType.WanStunDirectP2P);
    }

    public async Task<(IPeerConnection Connection, string SdpOrEndpointAnswer)> AcceptOfferAsync(
        PeerId localPeerId,
        PeerId remotePeerId,
        string offerPayload,
        PeerLinkEndpoints endpoints,
        CancellationToken ct)
    {
        if (_sessions.TryRemove(remotePeerId, out var previousSession))
        {
            try { await previousSession.DisposeAsync().ConfigureAwait(false); } catch { }
        }

        var session = CreateNativePeerSession(remotePeerId, endpoints, _sessions.IsEmpty);
        _sessions[remotePeerId] = session;

        int rc = SetRemoteDescription(session.PeerConnectionId, offerPayload, "offer");
        if (rc < 0)
        {
            _sessions.TryRemove(new KeyValuePair<PeerId, RtcPeerSession>(remotePeerId, session));
            await session.DisposeAsync().ConfigureAwait(false);
            throw new InvalidOperationException($"libdatachannel rtcSetRemoteDescription(offer) failed with code {rc}.");
        }

        // Return the SDP answer as soon as local ICE gathering completes so the offerer receives it
        // immediately instead of deadlocking waiting for the DataChannel before sending the answer.
        string answerSdp = await session.WaitCompleteLocalSdpAsync(TimeSpan.FromSeconds(8), ct).ConfigureAwait(false);
        session.RefreshLinkClassification(session.HasPortMap);
        return (session, answerSdp);
    }

    public async Task<IPeerConnection> CompleteOfferAsync(
        PeerId remotePeerId,
        string offerIdOrContext,
        string answerPayload,
        CancellationToken ct)
    {
        if (!_sessions.TryGetValue(remotePeerId, out var session))
        {
            throw new InvalidOperationException("No active outbound ICE session found for peer.");
        }

        int rc = SetRemoteDescription(session.PeerConnectionId, answerPayload, "answer");
        if (rc < 0)
        {
            throw new InvalidOperationException($"libdatachannel rtcSetRemoteDescription(answer) failed with code {rc}.");
        }

        await session.WaitConnectedAsync(TimeSpan.FromSeconds(22), ct).ConfigureAwait(false);
        session.RefreshLinkClassification(session.HasPortMap);
        return session;
    }

    public Task AddIceCandidateAsync(PeerId remotePeerId, string candidateJson, CancellationToken ct)
    {
        if (_sessions.TryGetValue(remotePeerId, out var session) && !string.IsNullOrWhiteSpace(candidateJson))
        {
            AddRemoteCandidateNative(session.PeerConnectionId, candidateJson);
        }

        return Task.CompletedTask;
    }

    private static unsafe void SetLocalOfferDescription(int pc)
    {
        using var offerTypeBytes = new Utf8Z("offer");
        rtcSetLocalDescription(pc, offerTypeBytes.Pointer);
    }

    private static unsafe int SetRemoteDescription(int pc, string sdp, string type)
    {
        using var sdpZ = new Utf8Z(sdp);
        using var typeZ = new Utf8Z(type);
        return rtcSetRemoteDescription(pc, sdpZ.Pointer, typeZ.Pointer);
    }

    private static unsafe void AddRemoteCandidateNative(int pc, string candidate)
    {
        using var candZ = new Utf8Z(candidate);
        using var midZ = new Utf8Z("0");
        rtcAddRemoteCandidate(pc, candZ.Pointer, midZ.Pointer);
    }

    private static void AppendFormattedIceUrl(List<string> target, string rawUrl, string? username, string? credential)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            return;
        }

        string url = rawUrl.Trim();
        if (!url.StartsWith("turn:", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("turns:", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("stun:", StringComparison.OrdinalIgnoreCase))
        {
            url = $"turn:{url}";
        }

        if ((url.StartsWith("turn:", StringComparison.OrdinalIgnoreCase) || url.StartsWith("turns:", StringComparison.OrdinalIgnoreCase)) &&
            !string.IsNullOrWhiteSpace(username) &&
            !string.IsNullOrWhiteSpace(credential) &&
            !url.Contains('@'))
        {
            int colon = url.IndexOf(':');
            if (colon > 0)
            {
                string scheme = url[..colon];
                string rest = url[(colon + 1)..].TrimStart('/');
                url = $"{scheme}:{Uri.EscapeDataString(username)}:{Uri.EscapeDataString(credential)}@{rest}";
            }
        }

        if (!target.Contains(url, StringComparer.OrdinalIgnoreCase))
        {
            target.Add(url);
        }
    }

    public static IReadOnlyList<string> BuildIceServerUrls(PeerLinkEndpoints endpoints)
    {
        var iceUrls = new List<string>();
        foreach (string stun in endpoints.StunServers)
        {
            if (!string.IsNullOrWhiteSpace(stun))
            {
                string formatted = stun.Trim();
                iceUrls.Add(formatted.StartsWith("stun:", StringComparison.OrdinalIgnoreCase) ? formatted : $"stun:{formatted}");
            }
        }

        if (!string.IsNullOrWhiteSpace(endpoints.TurnServerUrl))
        {
            foreach (string rawUrl in endpoints.TurnServerUrl.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                AppendFormattedIceUrl(iceUrls, rawUrl, endpoints.TurnUsername, endpoints.TurnCredential);
            }
        }
        else if (endpoints.RelayServers is { Count: > 0 })
        {
            foreach (var relay in endpoints.RelayServers)
            {
                foreach (string rawUrl in relay.Urls)
                {
                    AppendFormattedIceUrl(iceUrls, rawUrl, relay.Username, relay.Credential);
                }
            }
        }

        return iceUrls;
    }

    private static unsafe RtcPeerSession CreateNativePeerSession(PeerId remotePeerId, PeerLinkEndpoints endpoints, bool preferMappedPort)
    {
        // libjuice supports UDP STUN/TURN only and emits warnings when ignoring turns:/transport=tcp entries.
        IReadOnlyList<string> rawIceUrls = BuildIceServerUrls(endpoints);
        var iceUrls = new List<string>(rawIceUrls.Count);
        for (int i = 0; i < rawIceUrls.Count; i++)
        {
            string url = rawIceUrls[i];
            if (url.StartsWith("turns:", StringComparison.OrdinalIgnoreCase) ||
                url.Contains("transport=tcp", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            iceUrls.Add(url);
        }

        var pinnedUrls = new Utf8Z[iceUrls.Count];
        byte** serverPtrs = iceUrls.Count > 0 ? (byte**)Marshal.AllocHGlobal(IntPtr.Size * iceUrls.Count) : null;
        try
        {
            for (int i = 0; i < iceUrls.Count; i++)
            {
                pinnedUrls[i] = new Utf8Z(iceUrls[i]);
                serverPtrs[i] = pinnedUrls[i].Pointer;
            }

            bool hasMappedPort = preferMappedPort && endpoints.PortMappedUdpPort is > 0 and <= 65535;
            // With EnableIceUdpMux=0, never pin a 1-port PortRangeBegin==PortRangeEnd;
            // multi-homed adapters (Wi-Fi + Hotspot + vEthernet + STUN + TURN) need separate ephemeral UDP sockets.
            var config = new RtcConfiguration
            {
                IceServers = serverPtrs,
                IceServersCount = iceUrls.Count,
                CertificateType = RtcCertificateType.Ecdsa,
                IceTransportPolicy = RtcTransportPolicy.All,
                EnableIceTcp = 1,
                EnableIceUdpMux = 0,
                Mtu = 1200,
                MaxMessageSize = MaxMessageSizeBytes,
                PortRangeBegin = 0,
                PortRangeEnd = 0
            };

            int pc = rtcCreatePeerConnection(&config);
            if (pc <= 0)
            {
                throw new InvalidOperationException($"rtcCreatePeerConnection failed ({pc}).");
            }

            var session = new RtcPeerSession(remotePeerId, pc, hasMappedPort);
            _sessionsByToken[session.CallbackToken] = session;
            void* userPtr = session.CallbackToken.ToPointer();
            rtcSetUserPointer(pc, userPtr);
            rtcSetLocalDescriptionCallback(pc, OnLocalDescCb);
            rtcSetGatheringStateChangeCallback(pc, OnGatheringStateCb);
            rtcSetStateChangeCallback(pc, OnStateChangeCb);
            rtcSetDataChannelCallback(pc, OnDataChannelCb);
            return session;
        }
        finally
        {
            for (int i = 0; i < pinnedUrls.Length; i++)
            {
                pinnedUrls[i].Dispose();
            }
            if (serverPtrs != null)
            {
                Marshal.FreeHGlobal((IntPtr)serverPtrs);
            }
        }
    }

    private static unsafe void HandleLocalDescription(int pc, byte* sdp, byte* type, void* ptr)
    {
        if (ptr != null && _sessionsByToken.TryGetValue((IntPtr)ptr, out var session))
        {
            session.NotifyLocalDescription(Marshal.PtrToStringUTF8((IntPtr)sdp) ?? string.Empty);
        }
    }

    private static unsafe void HandleGatheringState(int pc, RtcGatheringState state, void* ptr)
    {
        if (ptr != null && _sessionsByToken.TryGetValue((IntPtr)ptr, out var session) && state == RtcGatheringState.Complete)
        {
            session.NotifyGatheringComplete();
        }
    }

    private static unsafe void HandleStateChange(int pc, RtcState state, void* ptr)
    {
        if (ptr != null && _sessionsByToken.TryGetValue((IntPtr)ptr, out var session))
        {
            session.NotifyConnectionState(state);
        }
    }

    private static unsafe void HandleDataChannel(int pc, int dc, void* ptr)
    {
        if (ptr != null && _sessionsByToken.TryGetValue((IntPtr)ptr, out var session))
        {
            session.AttachIncomingChannel(dc);
        }
    }

    private static unsafe void HandleChannelOpen(int id, void* ptr)
    {
        if (ptr != null && _channelsByToken.TryGetValue((IntPtr)ptr, out var binding))
        {
            binding.Session.NotifyChannelOpened(binding);
        }
    }

    private static unsafe void HandleChannelClosed(int id, void* ptr)
    {
        if (ptr != null && _channelsByToken.TryGetValue((IntPtr)ptr, out var binding))
        {
            binding.Session.NotifyChannelClosed(binding);
        }
    }

    private static unsafe void HandleChannelMessage(int id, byte* message, int size, void* ptr)
    {
        if (ptr == null || message == null) return;
        const int MaxWireMessageBytes = MaxMessageSizeBytes + 4096;
        if (size > MaxWireMessageBytes) return;
        if (_channelsByToken.TryGetValue((IntPtr)ptr, out var binding))
        {
            byte[] payload;
            if (size < 0)
            {
                string text = Marshal.PtrToStringUTF8((IntPtr)message) ?? string.Empty;
                if (Encoding.UTF8.GetByteCount(text) > MaxWireMessageBytes) return;
                payload = Encoding.UTF8.GetBytes(text);
            }
            else
            {
                payload = new ReadOnlySpan<byte>(message, size).ToArray();
            }

            binding.Session.DispatchMessage(binding, payload);
        }
    }

    private static unsafe void HandleChannelBufferedAmountLow(int id, void* ptr)
    {
        if (ptr != null && _channelsByToken.TryGetValue((IntPtr)ptr, out var binding))
        {
            binding.NotifyBufferedAmountLow();
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var session in _sessions.Values)
        {
            await session.DisposeAsync().ConfigureAwait(false);
        }
        _sessions.Clear();
    }

    private sealed class FragmentAccumulator
    {
        private readonly byte[][] _parts;
        private readonly bool[] _received;
        private int _receivedCount;
        private int _totalBytes;
        public int TotalBytes => _totalBytes;

        public FragmentAccumulator(int totalParts)
        {
            _parts = new byte[totalParts][];
            _received = new bool[totalParts];
        }

        public bool TryAddPart(int index, ReadOnlySpan<byte> slice, out byte[] assembled)
        {
            assembled = Array.Empty<byte>();
            if (index < 0 || index >= _parts.Length)
            {
                return false;
            }

            if (!_received[index])
            {
                _received[index] = true;
                byte[] copy = slice.ToArray();
                _parts[index] = copy;
                _receivedCount++;
                _totalBytes += copy.Length;
            }

            if (_receivedCount < _parts.Length)
            {
                return false;
            }

            assembled = new byte[_totalBytes];
            int offset = 0;
            for (int i = 0; i < _parts.Length; i++)
            {
                byte[] part = _parts[i];
                Buffer.BlockCopy(part, 0, assembled, offset, part.Length);
                offset += part.Length;
            }

            return true;
        }
    }

    private sealed class RtcChannelBinding
    {
        public required RtcPeerSession Session { get; init; }
        public required int ChannelId { get; init; }
        public required bool IsControlChannel { get; init; }
        public IntPtr CallbackToken { get; set; }
        public volatile bool IsOpen;
        public SemaphoreSlim SendGate { get; } = new(1, 1);
        public object ReassemblyLock { get; } = new();
        public Dictionary<uint, FragmentAccumulator> InFlightFragments { get; } = new();
        public Queue<uint> FragmentOrder { get; } = new();
        public long InFlightFragmentBytes;
        public const long MaxInFlightFragmentBytes = 64L * 1024 * 1024;

        private TaskCompletionSource? _lowBufferTcs;

        public TaskCompletionSource ArmLowBufferWait()
        {
            lock (ReassemblyLock)
            {
                if (_lowBufferTcs == null || _lowBufferTcs.Task.IsCompleted)
                {
                    _lowBufferTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                }
                return _lowBufferTcs;
            }
        }

        public void NotifyBufferedAmountLow()
        {
            TaskCompletionSource? tcs;
            lock (ReassemblyLock)
            {
                tcs = _lowBufferTcs;
                _lowBufferTcs = null;
            }
            tcs?.TrySetResult();
        }
    }

    private sealed class RtcPeerSession : IPeerConnection
    {
        private readonly TaskCompletionSource<string> _gatheringTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _connectedTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _bulkReadyTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ConcurrentDictionary<int, RtcChannelBinding> _channels = new();
        private readonly List<RtcChannelBinding> _bulkChannels = new();
        private readonly object _bulkLock = new();

        private RtcChannelBinding? _controlChannel;
        private int _bulkStripeIndex;
        private int _nextFragmentMsgId;
        private string _latestLocalSdp = string.Empty;
        private int _connectedNotified;
        private int _disconnectedNotified;
        private bool _disposed;

        public RtcPeerSession(PeerId remotePeerId, int peerConnectionId, bool hasPortMap = false)
        {
            RemotePeerId = remotePeerId;
            PeerConnectionId = peerConnectionId;
            HasPortMap = hasPortMap;
            CallbackToken = (IntPtr)Interlocked.Increment(ref _nextCallbackToken);
        }

        public bool HasPortMap { get; }
        public int PeerConnectionId { get; }
        public IntPtr CallbackToken { get; }
        public PeerId RemotePeerId { get; }
        public TransportLinkType LinkType { get; private set; } = TransportLinkType.WanStunDirectP2P;
        public int CurrentRttMs { get; private set; } = 25;
        public bool IsConnected => !_disposed && _controlChannel?.IsOpen == true;

        public event EventHandler? Connected;
        public event EventHandler<ReadOnlyMemory<byte>>? ControlMessageReceived;
        public event EventHandler<ReadOnlyMemory<byte>>? BulkFrameReceived;
        public event EventHandler<string>? Disconnected;

        public void CreateDataChannels()
        {
            CreateAndBindChannel("lumex-control", isControl: true);
            CreateAndBindChannel("lumex-bulk-0", isControl: false);
            CreateAndBindChannel("lumex-bulk-1", isControl: false);
            CreateAndBindChannel("lumex-bulk-2", isControl: false);
        }

        public unsafe void AttachIncomingChannel(int dc)
        {
            byte* buf = stackalloc byte[64];
            int len = rtcGetDataChannelLabel(dc, buf, 64);
            string label = len > 0 ? (Marshal.PtrToStringUTF8((IntPtr)buf) ?? string.Empty) : string.Empty;
            bool isControl = label.Equals("lumex-control", StringComparison.OrdinalIgnoreCase);

            var binding = new RtcChannelBinding
            {
                Session = this,
                ChannelId = dc,
                IsControlChannel = isControl,
                CallbackToken = (IntPtr)Interlocked.Increment(ref _nextCallbackToken)
            };
            _channelsByToken[binding.CallbackToken] = binding;
            WireChannelCallbacks(binding);
            if (rtcIsOpen(dc) != 0)
            {
                NotifyChannelOpened(binding);
            }
        }

        public async Task<string> WaitCompleteLocalSdpAsync(TimeSpan timeout, CancellationToken ct)
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeout);
            using var reg = timeoutCts.Token.Register(() =>
            {
                string currentSdp = GetCurrentLocalDescription();
                if (!string.IsNullOrEmpty(currentSdp))
                {
                    _gatheringTcs.TrySetResult(currentSdp);
                }
                else
                {
                    _gatheringTcs.TrySetCanceled(timeoutCts.Token);
                }
            });

            return await _gatheringTcs.Task.ConfigureAwait(false);
        }

        public async Task WaitConnectedAsync(TimeSpan timeout, CancellationToken ct)
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeout);
            using var reg = timeoutCts.Token.Register(() => _connectedTcs.TrySetCanceled(timeoutCts.Token));
            await _connectedTcs.Task.ConfigureAwait(false);
        }

        public unsafe void RefreshLinkClassification(bool hasPortMap)
        {
            byte* localBuf = stackalloc byte[256];
            byte* remoteBuf = stackalloc byte[256];
            if (rtcGetSelectedCandidatePair(PeerConnectionId, localBuf, 256, remoteBuf, 256) < 0)
            {
                return;
            }

            string local = Marshal.PtrToStringUTF8((IntPtr)localBuf) ?? string.Empty;
            string remote = Marshal.PtrToStringUTF8((IntPtr)remoteBuf) ?? string.Empty;

            if (local.Contains("typ relay", StringComparison.OrdinalIgnoreCase) ||
                remote.Contains("typ relay", StringComparison.OrdinalIgnoreCase))
            {
                LinkType = TransportLinkType.TurnRelayed;
            }
            else if (IsPrivateAddressCandidate(remote) ||
                     (local.Contains("typ host", StringComparison.OrdinalIgnoreCase) && remote.Contains("typ host", StringComparison.OrdinalIgnoreCase)))
            {
                LinkType = TransportLinkType.LanDirect;
            }
            else
            {
                LinkType = hasPortMap ? TransportLinkType.PortMappedDirectP2P : TransportLinkType.WanStunDirectP2P;
            }
        }

        public async Task SendControlAsync(ReadOnlyMemory<byte> utf8Payload, CancellationToken ct)
        {
            var ctrl = _controlChannel;
            if (ctrl == null || !ctrl.IsOpen)
            {
                throw new InvalidOperationException("Control DataChannel is not open.");
            }

            if (utf8Payload.Length > MaxMessageSizeBytes)
            {
                throw new ArgumentOutOfRangeException(nameof(utf8Payload), $"Control length {utf8Payload.Length} exceeds DataChannel limit.");
            }

            await ctrl.SendGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await WaitForSendWindowAsync(ctrl, ControlHighWaterBytes, ct).ConfigureAwait(false);
                SendRawSpan(ctrl.ChannelId, utf8Payload.Span, ct);
            }
            finally
            {
                ctrl.SendGate.Release();
            }
        }

        public async Task SendBulkFrameAsync(ReadOnlyMemory<byte> frameBytes, CancellationToken ct)
        {
            RtcChannelBinding? target = TryPickOpenBulkChannel();
            if (target == null && !_disposed)
            {
                using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                waitCts.CancelAfter(TimeSpan.FromSeconds(5));
                try
                {
                    await _bulkReadyTcs.Task.WaitAsync(waitCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                }
                target = TryPickOpenBulkChannel();
            }

            if (target == null || !target.IsOpen)
            {
                throw new InvalidOperationException("No open Bulk DataChannel available.");
            }

            await target.SendGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                int highWaterBytes = GetSendHighWaterBytes(LinkType);
                bool startsWithFragMagic = frameBytes.Length >= 4 &&
                    BinaryPrimitives.ReadUInt32LittleEndian(frameBytes.Span) == FragmentMagic;

                if (frameBytes.Length <= MaxMessageSizeBytes && !startsWithFragMagic)
                {
                    await WaitForSendWindowAsync(target, highWaterBytes, ct).ConfigureAwait(false);
                    SendRawSpan(target.ChannelId, frameBytes.Span, ct);
                    return;
                }

                uint msgId = (uint)Interlocked.Increment(ref _nextFragmentMsgId);
                int totalParts = Math.Max(1, (frameBytes.Length + MaxFragmentPayloadBytes - 1) / MaxFragmentPayloadBytes);
                byte[] rented = ArrayPool<byte>.Shared.Rent(FragmentHeaderBytes + MaxFragmentPayloadBytes);
                try
                {
                    for (int partIdx = 0; partIdx < totalParts; partIdx++)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (!target.IsOpen || _disposed)
                        {
                            throw new InvalidOperationException("Bulk DataChannel closed during transfer.");
                        }

                        int offset = partIdx * MaxFragmentPayloadBytes;
                        int sliceLen = Math.Min(MaxFragmentPayloadBytes, frameBytes.Length - offset);

                        BinaryPrimitives.WriteUInt32LittleEndian(rented.AsSpan(0, 4), FragmentMagic);
                        BinaryPrimitives.WriteUInt32LittleEndian(rented.AsSpan(4, 4), msgId);
                        BinaryPrimitives.WriteInt32LittleEndian(rented.AsSpan(8, 4), partIdx);
                        BinaryPrimitives.WriteInt32LittleEndian(rented.AsSpan(12, 4), totalParts);
                        frameBytes.Span.Slice(offset, sliceLen).CopyTo(rented.AsSpan(FragmentHeaderBytes, sliceLen));

                        await WaitForSendWindowAsync(target, highWaterBytes, ct).ConfigureAwait(false);
                        SendRawSpan(target.ChannelId, rented.AsSpan(0, FragmentHeaderBytes + sliceLen), ct);
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(rented);
                }
            }
            finally
            {
                target.SendGate.Release();
            }
        }

        private static async Task WaitForSendWindowAsync(RtcChannelBinding channel, int highWaterBytes, CancellationToken ct)
        {
            while (channel.IsOpen)
            {
                int buffered = rtcGetBufferedAmount(channel.ChannelId);
                if (buffered <= highWaterBytes)
                {
                    return;
                }

                var tcs = channel.ArmLowBufferWait();
                if (rtcGetBufferedAmount(channel.ChannelId) <= highWaterBytes)
                {
                    return;
                }

                using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                waitCts.CancelAfter(TimeSpan.FromMilliseconds(250));
                try
                {
                    await tcs.Task.WaitAsync(waitCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    // Re-poll buffered amount cleanly.
                }
            }
        }

        private static unsafe void SendRawSpan(int channelId, ReadOnlySpan<byte> payload, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (payload.Length > MaxMessageSizeBytes)
            {
                throw new ArgumentOutOfRangeException(nameof(payload), $"Frame length {payload.Length} exceeds DataChannel limit.");
            }

            fixed (byte* ptr = payload)
            {
                int rc = rtcSendMessage(channelId, ptr, payload.Length);
                if (rc < 0)
                {
                    throw new InvalidOperationException($"rtcSendMessage failed with code {rc}.");
                }
            }
        }

        public void NotifyLocalDescription(string sdp)
        {
            if (!_disposed) _latestLocalSdp = sdp;
        }

        private unsafe string GetCurrentLocalDescription()
        {
            byte* buf = stackalloc byte[16384];
            int len = rtcGetLocalDescription(PeerConnectionId, buf, 16384);
            return len > 0 ? (Marshal.PtrToStringUTF8((IntPtr)buf) ?? _latestLocalSdp) : _latestLocalSdp;
        }

        public void NotifyGatheringComplete()
        {
            if (_disposed) return;
            _gatheringTcs.TrySetResult(GetCurrentLocalDescription());
        }

        public void NotifyConnectionState(RtcState state)
        {
            if (_disposed) return;
            if (state == RtcState.Connected)
            {
                RefreshLinkClassification(HasPortMap);
            }
            else if (state is RtcState.Failed or RtcState.Closed or RtcState.Disconnected)
            {
                _connectedTcs.TrySetException(new InvalidOperationException($"Peer connection transitioned to {state}."));
                RaiseDisconnectedOnce(state.ToString());
            }
        }

        private RtcChannelBinding? TryPickOpenBulkChannel()
        {
            lock (_bulkLock)
            {
                int count = _bulkChannels.Count;
                if (count > 0)
                {
                    int start = Math.Abs(Interlocked.Increment(ref _bulkStripeIndex)) % count;
                    RtcChannelBinding? best = null;
                    int bestBuffered = int.MaxValue;
                    for (int i = 0; i < count; i++)
                    {
                        var candidate = _bulkChannels[(start + i) % count];
                        if (!candidate.IsOpen)
                        {
                            continue;
                        }

                        int buffered = rtcGetBufferedAmount(candidate.ChannelId);
                        if (buffered < 0)
                        {
                            buffered = int.MaxValue;
                        }

                        if (best == null || buffered < bestBuffered)
                        {
                            best = candidate;
                            bestBuffered = buffered;
                        }
                    }

                    return best;
                }
            }

            return null;
        }

        public void NotifyChannelOpened(RtcChannelBinding binding)
        {
            if (_disposed) return;
            binding.IsOpen = true;
            if (!binding.IsControlChannel)
            {
                _bulkReadyTcs.TrySetResult();
            }
            else
            {
                _controlChannel = binding;
                RefreshLinkClassification(HasPortMap);
                _connectedTcs.TrySetResult();
                if (!_disposed && Interlocked.Exchange(ref _connectedNotified, 1) == 0)
                {
                    Connected?.Invoke(this, EventArgs.Empty);
                }
            }
        }

        public void NotifyChannelClosed(RtcChannelBinding binding)
        {
            binding.IsOpen = false;
            binding.NotifyBufferedAmountLow();
            if (!_disposed && binding.IsControlChannel)
            {
                RaiseDisconnectedOnce("Control channel closed");
            }
        }

        private void RaiseDisconnectedOnce(string reason)
        {
            if (Interlocked.Exchange(ref _disconnectedNotified, 1) == 0)
            {
                Disconnected?.Invoke(this, reason);
            }
        }

        public void DispatchMessage(RtcChannelBinding binding, byte[] payload)
        {
            if (_disposed) return;
            if (binding.IsControlChannel)
            {
                ControlMessageReceived?.Invoke(this, payload);
                return;
            }

            if (payload.Length >= FragmentHeaderBytes &&
                BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(0, 4)) == FragmentMagic)
            {
                uint msgId = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(4, 4));
                int partIndex = BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(8, 4));
                int totalParts = BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(12, 4));

                if (totalParts <= 0 || totalParts > 4096 || partIndex < 0 || partIndex >= totalParts)
                {
                    return;
                }

                byte[]? reassembled = null;
                lock (binding.ReassemblyLock)
                {
                    if (!binding.InFlightFragments.TryGetValue(msgId, out var acc))
                    {
                        acc = new FragmentAccumulator(totalParts);
                        binding.InFlightFragments[msgId] = acc;
                        binding.FragmentOrder.Enqueue(msgId);
                        while (binding.InFlightFragments.Count > 16 && binding.FragmentOrder.TryDequeue(out uint oldestId))
                        {
                            if (binding.InFlightFragments.Remove(oldestId, out var removed))
                            {
                                binding.InFlightFragmentBytes = Math.Max(0, binding.InFlightFragmentBytes - removed.TotalBytes);
                            }
                        }
                    }

                    var slice = payload.AsSpan(FragmentHeaderBytes);
                    if (binding.InFlightFragmentBytes + slice.Length > RtcChannelBinding.MaxInFlightFragmentBytes)
                    {
                        while (binding.InFlightFragments.Count > 0 &&
                               binding.InFlightFragmentBytes + slice.Length > RtcChannelBinding.MaxInFlightFragmentBytes &&
                               binding.FragmentOrder.TryDequeue(out uint evictId))
                        {
                            if (binding.InFlightFragments.Remove(evictId, out var evicted))
                            {
                                binding.InFlightFragmentBytes = Math.Max(0, binding.InFlightFragmentBytes - evicted.TotalBytes);
                            }
                        }
                        if (binding.InFlightFragmentBytes + slice.Length > RtcChannelBinding.MaxInFlightFragmentBytes)
                        {
                            return;
                        }
                    }

                    int beforeBytes = acc.TotalBytes;
                    if (acc.TryAddPart(partIndex, slice, out var fullBytes))
                    {
                        binding.InFlightFragments.Remove(msgId);
                        binding.InFlightFragmentBytes = Math.Max(0, binding.InFlightFragmentBytes - beforeBytes);
                        reassembled = fullBytes;
                    }
                    else
                    {
                        binding.InFlightFragmentBytes += Math.Max(0, acc.TotalBytes - beforeBytes);
                    }
                }

                if (reassembled != null)
                {
                    BulkFrameReceived?.Invoke(this, reassembled);
                }
                return;
            }

            BulkFrameReceived?.Invoke(this, payload);
        }

        private unsafe void CreateAndBindChannel(string label, bool isControl)
        {
            using var labelZ = new Utf8Z(label);
            var init = new RtcDataChannelInit
            {
                Reliability = new RtcReliability { Unordered = 0, Unreliable = 0 },
                Protocol = null,
                Negotiated = 0,
                ManualStream = 0
            };

            int dc = rtcCreateDataChannelEx(PeerConnectionId, labelZ.Pointer, &init);
            if (dc <= 0)
            {
                throw new InvalidOperationException($"Failed to create DataChannel '{label}'.");
            }

            var binding = new RtcChannelBinding
            {
                Session = this,
                ChannelId = dc,
                IsControlChannel = isControl,
                CallbackToken = (IntPtr)Interlocked.Increment(ref _nextCallbackToken)
            };
            _channelsByToken[binding.CallbackToken] = binding;
            WireChannelCallbacks(binding);
            if (rtcIsOpen(dc) != 0)
            {
                NotifyChannelOpened(binding);
            }
        }

        private unsafe void WireChannelCallbacks(RtcChannelBinding binding)
        {
            _channels[binding.ChannelId] = binding;
            if (binding.IsControlChannel)
            {
                _controlChannel = binding;
            }
            else
            {
                lock (_bulkLock)
                {
                    _bulkChannels.Add(binding);
                }
            }

            rtcSetUserPointer(binding.ChannelId, binding.CallbackToken.ToPointer());
            rtcSetOpenCallback(binding.ChannelId, OnChannelOpenCb);
            rtcSetClosedCallback(binding.ChannelId, OnChannelClosedCb);
            rtcSetMessageCallback(binding.ChannelId, OnChannelMessageCb);
            rtcSetBufferedAmountLowThreshold(binding.ChannelId, SctpBufferedLowWaterBytes);
            rtcSetBufferedAmountLowCallback(binding.ChannelId, OnChannelBufferedLowCb);
        }

        private static bool IsPrivateAddressCandidate(string cand)
        {
            foreach (string token in cand.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (IPAddress.TryParse(token, out var ip))
                {
                    byte[] bytes = ip.GetAddressBytes();
                    if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                    {
                        if (bytes[0] == 10 ||
                            (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) ||
                            (bytes[0] == 192 && bytes[1] == 168) ||
                            (bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127)) // Tailscale CGNAT mesh
                        {
                            return true;
                        }
                    }
                    else if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        public unsafe ValueTask DisposeAsync()
        {
            if (_disposed) return ValueTask.CompletedTask;
            _disposed = true;

            _gatheringTcs.TrySetCanceled();
            _connectedTcs.TrySetCanceled();
            _bulkReadyTcs.TrySetCanceled();

            _sessionsByToken.TryRemove(CallbackToken, out _);
            try { rtcSetUserPointer(PeerConnectionId, null); } catch { }
            try { rtcSetLocalDescriptionCallback(PeerConnectionId, null!); } catch { }
            try { rtcSetGatheringStateChangeCallback(PeerConnectionId, null!); } catch { }
            try { rtcSetStateChangeCallback(PeerConnectionId, null!); } catch { }
            try { rtcSetDataChannelCallback(PeerConnectionId, null!); } catch { }

            foreach (var binding in _channels.Values)
            {
                binding.IsOpen = false;
                binding.NotifyBufferedAmountLow();
                _channelsByToken.TryRemove(binding.CallbackToken, out _);
                try { rtcSetUserPointer(binding.ChannelId, null); } catch { }
                try { rtcSetOpenCallback(binding.ChannelId, null!); } catch { }
                try { rtcSetClosedCallback(binding.ChannelId, null!); } catch { }
                try { rtcSetMessageCallback(binding.ChannelId, null!); } catch { }
                try { rtcSetBufferedAmountLowCallback(binding.ChannelId, null!); } catch { }
                try { rtcDeleteDataChannel(binding.ChannelId); } catch { }
            }
            _channels.Clear();

            try
            {
                rtcClosePeerConnection(PeerConnectionId);
                rtcDeletePeerConnection(PeerConnectionId);
            }
            catch { }

            return ValueTask.CompletedTask;
        }
    }

    private readonly unsafe struct Utf8Z : IDisposable
    {
        public byte* Pointer { get; }

        public int Length { get; }

        public Utf8Z(string value)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(value);
            Length = utf8.Length;
            Pointer = (byte*)Marshal.AllocHGlobal(utf8.Length + 1);
            Marshal.Copy(utf8, 0, (IntPtr)Pointer, utf8.Length);
            Pointer[utf8.Length] = 0;
        }

        public void Dispose()
        {
            if (Pointer != null)
            {
                new Span<byte>(Pointer, Length + 1).Clear();
                Marshal.FreeHGlobal((IntPtr)Pointer);
            }
        }
    }
}
