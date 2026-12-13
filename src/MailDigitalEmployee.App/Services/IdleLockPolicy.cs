using System.Runtime.InteropServices;

namespace MailDigitalEmployee.App.Services;

public static class IdleLockPolicy
{
    public static int Normalize(int minutes) => minutes is 0 or 5 or 10 ? minutes : 5;

    public static bool ShouldLock(int minutes, TimeSpan computerIdle, TimeSpan sinceUnlock)
    {
        var timeout = Normalize(minutes);
        return timeout != 0 && computerIdle >= TimeSpan.FromMinutes(timeout) && sinceUnlock >= TimeSpan.FromMinutes(timeout);
    }

    public static TimeSpan ComputerIdle()
    {
        var input = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
        // Fail closed if Windows cannot provide its idle state.
        if (!GetLastInputInfo(ref input)) return TimeSpan.MaxValue;
        return TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - input.Tick));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo { public uint Size; public uint Tick; }
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LastInputInfo input);
}
