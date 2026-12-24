using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;

namespace LyraEuropa.Installer.Tests;

/// <summary>
/// Changes who may open a process started by a test, so that Windows really refuses to give its image path, as it can for
/// an application that is closing. The owner of a process may always change its access rules.
/// </summary>
internal static partial class HiddenProcess
{
    /// <summary>Its end can be waited for (SYNCHRONIZE), its path cannot be read.</summary>
    public const string WaitOnly = "D:(A;;0x00100000;;;WD)";

    /// <summary>Nothing at all can be asked about it.</summary>
    public const string Nothing = "D:";

    /// <summary>
    /// Its path can be read, but it can be neither waited for nor ended (PROCESS_QUERY_LIMITED_INFORMATION).
    /// </summary>
    public const string PathOnly = "D:(A;;0x00001000;;;WD)";

    /// <summary>Its path can be read and its end waited for, but it cannot be ended.</summary>
    public const string PathAndWait = "D:(A;;0x00101000;;;WD)";

    /// <summary>The path can be read again (PROCESS_ALL_ACCESS).</summary>
    public const string Everything = "D:(A;;0x001FFFFF;;;WD)";

    private const uint WriteAccessRules = 0x00040000;
    private const int HighestHandle = 0x40000;
    private const uint AccessRulesInformation = 4;
    private const int AccessDenied = 5;

    // The rights the setup asks for.
    private static readonly (uint Right, string Purpose)[] AskedRights =
    [
        (0x00001000, "to read its path"),
        (0x00100000, "to wait for its end"),
        (0x00000001, "to end it"),
    ];

    /// <summary>
    /// Sets the access rules of a process, and makes sure that Windows applies them to the test process, which gives up for
    /// that the privilege of opening any process.
    /// </summary>
    public static void Restrict(int processId, string accessRules)
    {
        ProcessPrivilege.GiveUp(ProcessPrivilege.Debug);
        SetAccessRules(processId, accessRules);
        Verify(processId, accessRules);
    }

    /// <summary>Fails when Windows does not grant and refuse the test process exactly what the access rules say.</summary>
    public static void Verify(int processId, string accessRules)
    {
        int allowed = new RawSecurityDescriptor(accessRules).DiscretionaryAcl!.Cast<CommonAce>().Aggregate(0, (rights, rule) => rights | rule.AccessMask);
        foreach ((uint right, string purpose) in AskedRights)
        {
            int expected = ((uint)allowed & right) == right ? 0 : AccessDenied;
            int actual = TryOpen(processId, right);
            if (actual != expected)
            {
                throw new InvalidOperationException(
                    $"The access rules {accessRules} are not in effect on process {processId}: the right {purpose} is {Describe(actual)}, expected {Describe(expected)}. "
                    + $"A test that needs this refusal proves nothing here ({ProcessPrivilege.Debug} held: {ProcessPrivilege.IsHeld(ProcessPrivilege.Debug)}).");
            }
        }
    }

    private static string Describe(int error) => error == 0 ? "granted" : $"refused (error {error})";

    // The Windows error, 0 when the right is granted.
    private static int TryOpen(int processId, uint right)
    {
        nint handle = OpenProcess(right, false, processId);
        if (handle == 0)
        {
            return Marshal.GetLastPInvokeError();
        }

        CloseHandle(handle);
        return 0;
    }

    private static void SetAccessRules(int processId, string accessRules)
    {
        var descriptor = new RawSecurityDescriptor(accessRules);
        byte[] bytes = new byte[descriptor.BinaryLength];
        descriptor.GetBinaryForm(bytes, 0);
        nint handle = OpenProcess(WriteAccessRules, false, processId);
        if (handle == 0)
        {
            throw new Win32Exception();
        }

        try
        {
            if (!SetKernelObjectSecurity(handle, AccessRulesInformation, bytes))
            {
                throw new Win32Exception();
            }
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    /// <summary>
    /// Whether the test process has an open handle on that process, ended or not: Windows gives its number to no other
    /// process meanwhile. Handles are multiples of four; one that is not on a process, or not open, has no process number.
    /// </summary>
    public static bool IsHeldHere(int processId)
    {
        for (nint handle = 4; handle < HighestHandle; handle += 4)
        {
            if (GetProcessId(handle) == (uint)processId)
            {
                return true;
            }
        }

        return false;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, int processId);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetKernelObjectSecurity(nint handle, uint information, [In] byte[] descriptor);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetProcessId(nint handle);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
}
