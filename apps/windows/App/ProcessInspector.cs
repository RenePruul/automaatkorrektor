using System.Runtime.InteropServices;
using System.Text;

namespace Automaatkorrektor.App;

/// <summary>Reads process facts with the least access, which also works for elevated processes.</summary>
internal static class ProcessInspector
{
    public static string? ExecutablePath(int processId)
    {
        var process = NativeMethods.OpenProcess(NativeMethods.ProcessQueryLimitedInformation, false, processId);
        if (process == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var path = new StringBuilder(32_768);
            var size = path.Capacity;
            return NativeMethods.QueryFullProcessImageName(process, 0, path, ref size) ? path.ToString() : null;
        }
        finally
        {
            NativeMethods.CloseHandle(process);
        }
    }

    /// <summary>True when the process has higher integrity than ours or its integrity cannot be read.</summary>
    public static bool IsElevatedAboveCurrent(int processId)
    {
        var process = NativeMethods.OpenProcess(NativeMethods.ProcessQueryLimitedInformation, false, processId);
        if (process == IntPtr.Zero)
        {
            return true;
        }

        try
        {
            return IntegrityLevel(process) is not { } target
                || IntegrityLevel(NativeMethods.GetCurrentProcess()) is not { } current
                || target > current;
        }
        finally
        {
            NativeMethods.CloseHandle(process);
        }
    }

    private static uint? IntegrityLevel(IntPtr process)
    {
        if (!NativeMethods.OpenProcessToken(process, NativeMethods.TokenQuery, out var token))
        {
            return null;
        }

        var buffer = IntPtr.Zero;
        try
        {
            const int kind = NativeMethods.TokenIntegrityLevel;
            NativeMethods.GetTokenInformation(token, kind, IntPtr.Zero, 0, out var length);
            if (length == 0)
            {
                return null;
            }

            buffer = Marshal.AllocHGlobal(length);
            if (!NativeMethods.GetTokenInformation(token, kind, buffer, length, out _))
            {
                return null;
            }

            // TOKEN_MANDATORY_LABEL starts with the SID pointer; its last part is the level.
            var sid = Marshal.ReadIntPtr(buffer);
            var count = Marshal.ReadByte(NativeMethods.GetSidSubAuthorityCount(sid));
            return count == 0
                ? null
                : unchecked((uint)Marshal.ReadInt32(NativeMethods.GetSidSubAuthority(sid, (uint)(count - 1))));
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
            NativeMethods.CloseHandle(token);
        }
    }
}
