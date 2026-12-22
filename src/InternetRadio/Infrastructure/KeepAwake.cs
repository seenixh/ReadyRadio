using System.Runtime.InteropServices;
using InternetRadio.Services;

namespace InternetRadio.Infrastructure;

/// <summary>
/// Keeps the PC from going to sleep by itself while something needs it awake (a recording). The screen may still turn
/// off, and the user can still put the PC to sleep. For the UI thread: Windows counts it by thread, so the thread has to
/// last as long as the reason does.
/// </summary>
public static class KeepAwake
{
    private const uint Continuous = 0x80000000, SystemRequired = 0x00000001;

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);

    private static int _reasons;

    /// <summary>Keeps the PC awake until the result is disposed.</summary>
    public static IDisposable While(string reason) => new Lease(reason);

    private sealed class Lease : IDisposable
    {
        private bool _done;

        public Lease(string reason)
        {
            if (_reasons++ > 0) return;
            if (SetThreadExecutionState(Continuous | SystemRequired) == 0) Log.Info($"Windows wouldn't keep the PC awake for {reason}");
        }

        public void Dispose()
        {
            if (_done) return;
            _done = true;
            if (--_reasons == 0) SetThreadExecutionState(Continuous);
        }
    }
}
