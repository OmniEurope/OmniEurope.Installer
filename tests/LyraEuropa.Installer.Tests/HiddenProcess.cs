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

    /// <summary>The path can be read again (PROCESS_ALL_ACCESS).</summary>
    public const string Everything = "D:(A;;0x001FFFFF;;;WD)";

    private const uint WriteAccessRules = 0x00040000;
    private const uint AccessRulesInformation = 4;

    public static void Restrict(int processId, string accessRules)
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

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, int processId);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetKernelObjectSecurity(nint handle, uint information, [In] byte[] descriptor);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
}
