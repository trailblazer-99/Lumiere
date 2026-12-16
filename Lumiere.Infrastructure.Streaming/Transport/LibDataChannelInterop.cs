using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Lumiere.Infrastructure.Streaming.Transport;

/// <summary>
/// Direct P/Invoke bindings to libdatachannel v0.25.0 C API (rtc.h).
/// Uses byte fields for C99 stdbool members to guarantee exact struct layout on x64 and ARM64.
/// </summary>
internal static unsafe class LibDataChannelInterop
{
    private const string LibraryName = "datachannel";

    static LibDataChannelInterop()
    {
        NativeLibrary.SetDllImportResolver(typeof(LibDataChannelInterop).Assembly, ResolveNativeLibrary);
    }

    private static IntPtr ResolveNativeLibrary(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!string.Equals(libraryName, LibraryName, StringComparison.OrdinalIgnoreCase))
        {
            return IntPtr.Zero;
        }

        string rid = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.Arm64 => "win-arm64",
            _ => "win-x64"
        };

        string baseDir = AppContext.BaseDirectory;
        string candidate = Path.Combine(baseDir, "runtimes", rid, "native", "datachannel.dll");
        if (File.Exists(candidate) && NativeLibrary.TryLoad(candidate, out IntPtr handle))
        {
            return handle;
        }

        string flatCandidate = Path.Combine(baseDir, "datachannel.dll");
        if (File.Exists(flatCandidate) && NativeLibrary.TryLoad(flatCandidate, out IntPtr flatHandle))
        {
            return flatHandle;
        }

        return IntPtr.Zero;
    }

    internal enum RtcState
    {
        New = 0,
        Connecting = 1,
        Connected = 2,
        Disconnected = 3,
        Failed = 4,
        Closed = 5
    }

    internal enum RtcGatheringState
    {
        New = 0,
        InProgress = 1,
        Complete = 2
    }

    internal enum RtcLogLevel
    {
        None = 0,
        Fatal = 1,
        Error = 2,
        Warning = 3,
        Info = 4,
        Debug = 5,
        Verbose = 6
    }

    internal enum RtcCertificateType
    {
        Default = 0,
        Ecdsa = 1,
        Rsa = 2
    }

    internal enum RtcTransportPolicy
    {
        All = 0,
        Relay = 1
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RtcConfiguration
    {
        public byte** IceServers;
        public int IceServersCount;
        public byte* ProxyServer;
        public byte* BindAddress;
        public RtcCertificateType CertificateType;
        public byte* CertificatePemFile;
        public byte* KeyPemFile;
        public byte* KeyPemPass;
        public RtcTransportPolicy IceTransportPolicy;
        public byte EnableIceTcp;
        public byte EnableIceUdpMux;
        public byte DisableAutoNegotiation;
        public byte ForceMediaTransport;
        public ushort PortRangeBegin;
        public ushort PortRangeEnd;
        public int Mtu;
        public int MaxMessageSize;
        public byte DisableFingerprintVerification;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RtcReliability
    {
        public byte Unordered;
        public byte Unreliable;
        public uint MaxPacketLifeTime;
        public uint MaxRetransmits;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RtcDataChannelInit
    {
        public RtcReliability Reliability;
        public byte* Protocol;
        public byte Negotiated;
        public byte ManualStream;
        public ushort Stream;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RtcSctpSettings
    {
        public int RecvBufferSize;
        public int SendBufferSize;
        public int MaxChunksOnQueue;
        public int InitialCongestionWindow;
        public int MaxBurst;
        public int CongestionControlModule; // 0: RFC2581, 1: HSTCP, 2: H-TCP, 3: RTCC
        public int DelayedSackTimeMs;
        public int MinRetransmitTimeoutMs;
        public int MaxRetransmitTimeoutMs;
        public int InitialRetransmitTimeoutMs;
        public int MaxRetransmitAttempts;
        public int HeartbeatIntervalMs;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void RtcDescriptionCallback(int pc, byte* sdp, byte* type, void* ptr);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void RtcCandidateCallback(int pc, byte* cand, byte* mid, void* ptr);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void RtcStateChangeCallback(int pc, RtcState state, void* ptr);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void RtcGatheringStateCallback(int pc, RtcGatheringState state, void* ptr);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void RtcDataChannelCallback(int pc, int dc, void* ptr);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void RtcOpenCallback(int id, void* ptr);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void RtcClosedCallback(int id, void* ptr);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void RtcErrorCallback(int id, byte* error, void* ptr);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void RtcMessageCallback(int id, byte* message, int size, void* ptr);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void RtcBufferedAmountLowCallback(int id, void* ptr);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void rtcInitLogger(RtcLogLevel level, IntPtr cb);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void rtcSetUserPointer(int id, void* ptr);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rtcSetSctpSettings(RtcSctpSettings* settings);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rtcCreatePeerConnection(RtcConfiguration* config);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rtcClosePeerConnection(int pc);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rtcDeletePeerConnection(int pc);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rtcSetLocalDescriptionCallback(int pc, RtcDescriptionCallback cb);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rtcSetLocalCandidateCallback(int pc, RtcCandidateCallback cb);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rtcSetStateChangeCallback(int pc, RtcStateChangeCallback cb);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rtcSetGatheringStateChangeCallback(int pc, RtcGatheringStateCallback cb);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rtcSetDataChannelCallback(int pc, RtcDataChannelCallback cb);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rtcSetLocalDescription(int pc, byte* type);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rtcSetRemoteDescription(int pc, byte* sdp, byte* type);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rtcAddRemoteCandidate(int pc, byte* cand, byte* mid);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rtcGetLocalDescription(int pc, byte* buffer, int size);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rtcGetSelectedCandidatePair(int pc, byte* local, int localSize, byte* remote, int remoteSize);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rtcCreateDataChannelEx(int pc, byte* label, RtcDataChannelInit* init);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rtcDeleteDataChannel(int dc);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rtcGetDataChannelLabel(int dc, byte* buffer, int size);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern byte rtcIsOpen(int id);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rtcSetOpenCallback(int id, RtcOpenCallback cb);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rtcSetClosedCallback(int id, RtcClosedCallback cb);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rtcSetErrorCallback(int id, RtcErrorCallback cb);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rtcSetMessageCallback(int id, RtcMessageCallback cb);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rtcSendMessage(int id, byte* data, int size);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rtcGetBufferedAmount(int id);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rtcSetBufferedAmountLowThreshold(int id, int amount);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rtcSetBufferedAmountLowCallback(int id, RtcBufferedAmountLowCallback cb);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void rtcCleanup();
}
