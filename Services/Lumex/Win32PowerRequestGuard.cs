using LumiereMediaPlayer.Helpers;
using System;
using System.Runtime.InteropServices;
using System.Threading;
using Lumiere.Application.Streaming.Ports;

namespace LumiereMediaPlayer.Services.Lumex;

/// <summary>
/// Scoped Win32 execution state guard preventing Windows 11 Modern Standby sleep strictly while
/// peers are actively streaming from this host.
/// </summary>
public sealed class Win32PowerRequestGuard : IHostPowerGuard
{
    private const uint ES_CONTINUOUS = 0x80000000;
    private const uint ES_SYSTEM_REQUIRED = 0x00000001;

    private int _activeLockCount;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint SetThreadExecutionState(uint esFlags);

    public IDisposable AcquireActiveTransferLock(string reason)
    {
        if (Interlocked.Increment(ref _activeLockCount) == 1)
        {
            try { SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }

        return new LockScope(this);
    }

    private void ReleaseLock()
    {
        if (Interlocked.Decrement(ref _activeLockCount) <= 0)
        {
            Interlocked.Exchange(ref _activeLockCount, 0);
            try { SetThreadExecutionState(ES_CONTINUOUS); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
    }

    private sealed class LockScope : IDisposable
    {
        private Win32PowerRequestGuard? _owner;

        public LockScope(Win32PowerRequestGuard owner) => _owner = owner;

        public void Dispose()
        {
            var owner = Interlocked.Exchange(ref _owner, null);
            owner?.ReleaseLock();
        }
    }
}
