using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace LyraEuropa.Installer.Tests;

/// <summary>
/// The privileges of the test process. With <see cref="Debug"/>, which an elevated administrator has, Windows opens any
/// process whatever its access rules say; .NET turns it on by itself the first time a process is listed or started.
/// </summary>
internal static partial class ProcessPrivilege
{
    public const string Debug = "SeDebugPrivilege";

    private const uint AdjustPrivileges = 0x20;
    private const uint Query = 0x8;
    private const int PrivilegesInformation = 3;
    private const uint Enabled = 0x2;
    private const uint Removed = 0x4;
    private const int NotAllAssigned = 1300;

    /// <summary>
    /// Removes a privilege from the test process until it ends; nothing to do when it does not have it. Removed rather than
    /// turned off: nothing, .NET included, can turn it on again.
    /// </summary>
    public static void GiveUp(string name)
    {
        Adjust(name, Removed);
        if (IsHeld(name))
        {
            throw new InvalidOperationException($"The test process still has {name} after giving it up.");
        }
    }

    /// <summary>Turns a privilege on, as .NET does; false when the process does not have it.</summary>
    public static bool TryEnable(string name) => Adjust(name, Enabled);

    /// <summary>Whether the process has the privilege, turned on or not.</summary>
    public static bool IsHeld(string name)
    {
        long wanted = Find(name);
        using SafeAccessTokenHandle token = OpenToken(Query);
        GetTokenInformation(token, PrivilegesInformation, null, 0, out int size);
        byte[] bytes = new byte[size];
        if (!GetTokenInformation(token, PrivilegesInformation, bytes, size, out _))
        {
            throw new Win32Exception();
        }

        // TOKEN_PRIVILEGES: how many, then for each one its identifier (8 bytes) and its state (4 bytes).
        int count = BitConverter.ToInt32(bytes, 0);
        return Enumerable.Range(0, count).Any(index => BitConverter.ToInt64(bytes, 4 + (12 * index)) == wanted);
    }

    // False when the process does not have the privilege: Windows then reports a success, with that error.
    private static bool Adjust(string name, uint state)
    {
        using SafeAccessTokenHandle token = OpenToken(AdjustPrivileges);
        var change = new PrivilegeChange { Count = 1, Privilege = Find(name), State = state };
        bool done = AdjustTokenPrivileges(token, false, in change, 0, 0, 0);
        int error = Marshal.GetLastPInvokeError();
        if (!done || error is not (0 or NotAllAssigned))
        {
            throw new Win32Exception(error);
        }

        return error == 0;
    }

    private static long Find(string name) =>
        LookupPrivilegeValue(null, name, out long privilege) ? privilege : throw new Win32Exception();

    private static SafeAccessTokenHandle OpenToken(uint access) =>
        OpenProcessToken(GetCurrentProcess(), access, out SafeAccessTokenHandle token) ? token : throw new Win32Exception();

    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentProcess();

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenProcessToken(nint process, uint access, out SafeAccessTokenHandle token);

    [LibraryImport("advapi32.dll", EntryPoint = "LookupPrivilegeValueW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool LookupPrivilegeValue(string? system, string name, out long privilege);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetTokenInformation(SafeAccessTokenHandle token, int kind, [Out] byte[]? information, int length, out int size);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AdjustTokenPrivileges(
        SafeAccessTokenHandle token, [MarshalAs(UnmanagedType.Bool)] bool disableAll, in PrivilegeChange change, int length, nint previous, nint previousLength);

    // TOKEN_PRIVILEGES with one privilege.
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PrivilegeChange
    {
        public uint Count;
        public long Privilege;
        public uint State;
    }
}
