using System.ComponentModel;
using System.Runtime.InteropServices;

namespace RemotePc.Agent.Services;

public enum LocalPowerAction
{
    Lock,
    Sleep,
    ShutDown,
    Restart
}

public sealed record ActionResult(bool Accepted, string Message);

public interface IWindowsActionExecutor
{
    ActionResult Execute(LocalPowerAction action);
}

public sealed class WindowsActionService : IWindowsActionExecutor
{
    private const uint ExitWindowsShutdown = 0x00000001;
    private const uint ExitWindowsReboot = 0x00000002;
    private const uint ShutdownReasonMajorOther = 0x00000000;
    private const uint ShutdownReasonMinorOther = 0x00000000;
    private const uint ShutdownReasonFlagUserDefined = 0x40000000;

    public ActionResult Execute(LocalPowerAction action)
    {
        return action switch
        {
            LocalPowerAction.Lock => LockWorkstation(),
            LocalPowerAction.Sleep => Sleep(),
            LocalPowerAction.ShutDown => ExitWindows(ExitWindowsShutdown),
            LocalPowerAction.Restart => ExitWindows(ExitWindowsReboot),
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, "Unsupported local action.")
        };
    }

    private static ActionResult LockWorkstation()
    {
        if (LockWorkStation())
        {
            return new ActionResult(true, "Windows accepted the lock request.");
        }

        return Failure("Lock workstation");
    }

    private static ActionResult Sleep()
    {
        if (SetSuspendState(hibernate: false, forceCritical: false, disableWakeEvent: false))
        {
            return new ActionResult(true, "Windows accepted the sleep request.");
        }

        return Failure("Sleep");
    }

    private static ActionResult ExitWindows(uint action)
    {
        TryEnableShutdownPrivilege();
        var reason = ShutdownReasonFlagUserDefined | ShutdownReasonMajorOther | ShutdownReasonMinorOther;
        if (ExitWindowsEx(action, reason))
        {
            return new ActionResult(true, "Windows accepted the power request; completion is not confirmed.");
        }

        return Failure("Power operation");
    }

    private static void TryEnableShutdownPrivilege()
    {
        const uint tokenAdjustPrivileges = 0x0020;
        const uint tokenQuery = 0x0008;
        const uint sePrivilegeEnabled = 0x00000002;

        if (!OpenProcessToken(GetCurrentProcess(), tokenAdjustPrivileges | tokenQuery, out var tokenHandle))
        {
            return;
        }

        try
        {
            if (!LookupPrivilegeValue(null, "SeShutdownPrivilege", out var luid))
            {
                return;
            }

            var privileges = new TOKEN_PRIVILEGES
            {
                PrivilegeCount = 1,
                Luid = luid,
                Attributes = sePrivilegeEnabled
            };

            AdjustTokenPrivileges(tokenHandle, disableAllPrivileges: false, ref privileges, 0, IntPtr.Zero, IntPtr.Zero);
        }
        finally
        {
            CloseHandle(tokenHandle);
        }
    }

    private static ActionResult Failure(string operation)
    {
        var error = new Win32Exception(Marshal.GetLastWin32Error());
        return new ActionResult(false, $"{operation} failed: {error.Message}");
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LockWorkStation();

    [DllImport("powrprof.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool SetSuspendState(
        [MarshalAs(UnmanagedType.U1)] bool hibernate,
        [MarshalAs(UnmanagedType.U1)] bool forceCritical,
        [MarshalAs(UnmanagedType.U1)] bool disableWakeEvent);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ExitWindowsEx(uint flags, uint reason);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LookupPrivilegeValue(string? lpSystemName, string lpName, out LUID lpLuid);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AdjustTokenPrivileges(
        IntPtr tokenHandle,
        [MarshalAs(UnmanagedType.Bool)] bool disableAllPrivileges,
        ref TOKEN_PRIVILEGES newState,
        uint bufferLength,
        IntPtr previousState,
        IntPtr returnLength);

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_PRIVILEGES
    {
        public uint PrivilegeCount;
        public LUID Luid;
        public uint Attributes;
    }
}
