using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace LyraEuropa.Installer.Setup;

/// <summary>
/// One process of the product, held from the moment it is identified until it is disposed. Windows gives the number of a
/// process to another one only when nobody holds the first any more: with a handle open, whatever is done by number, ending
/// it included, reaches the process that was identified, or none. Each right is asked for on its own, since Windows can
/// refuse one and grant another.
/// </summary>
internal sealed class ApplicationProcess : IDisposable
{
    private const uint TerminateRight = 0x1;
    private const uint QueryLimitedInformation = 0x1000;
    private const uint Synchronize = 0x100000;
    private const int NoSuchProcess = 87;
    private const uint Signaled = 0;

    // How often a process that cannot be waited for is looked at again.
    private static readonly TimeSpan Pace = TimeSpan.FromMilliseconds(100);

    private readonly Process _process;
    private readonly string _name;
    private readonly SafeProcessHandle _wait;
    private SafeProcessHandle _query = new SafeProcessHandle(IntPtr.Zero, false);

    /// <summary>Takes over <paramref name="process"/>, disposed with this object.</summary>
    /// <param name="process">A process of the process list.</param>
    /// <param name="name">The name it was listed under.</param>
    public ApplicationProcess(Process process, string name)
    {
        _process = process;
        _name = name;
        _wait = OpenProcess(Synchronize, false, process.Id);
    }

    public int Id => _process.Id;

    public void Dispose()
    {
        _query.Dispose();
        _wait.Dispose();
        _process.Dispose();
    }

    /// <summary>
    /// Where the process runs from; null, with the Windows error, when Windows does not say. Once a path is returned, the
    /// process is held.
    /// </summary>
    public string? ImagePath(out int error)
    {
        if (_query.IsInvalid)
        {
            _query.Dispose();
            _query = OpenProcess(QueryLimitedInformation, false, Id);
            if (_query.IsInvalid)
            {
                error = Marshal.GetLastWin32Error();
                return null;
            }
        }

        // QueryFullProcessImageName needs only the limited query right, granted on processes of other
        // sessions and integrity levels where Process.MainModule (which reads the process memory) fails.
        var buffer = new StringBuilder(32768);
        int size = buffer.Capacity;
        if (!QueryFullProcessImageName(_query, 0, buffer, ref size))
        {
            error = Marshal.GetLastWin32Error();
            return null;
        }

        // The listed process can end before it is held, and its number go to another one.
        bool listed = IsListed();
        error = listed ? 0 : NoSuchProcess;
        return listed ? buffer.ToString(0, size) : null;
    }

    /// <summary>Asks its main window to close, as a click on its close button does.</summary>
    public void AskToClose() => _process.CloseMainWindow();

    /// <summary>
    /// Waits for the process to end, until the deadline. An application started with administrator rights does not let a setup
    /// without them wait for it: it is then looked at again and again.
    /// </summary>
    public bool HasExited(DateTime deadline)
    {
        if (!_wait.IsInvalid)
        {
            return WaitForSingleObject(_wait, (uint)Math.Ceiling(Rest(deadline).TotalMilliseconds)) == Signaled || !IsListed();
        }

        while (IsListed())
        {
            TimeSpan rest = Rest(deadline);
            if (rest == TimeSpan.Zero)
            {
                return false;
            }

            Thread.Sleep(rest < Pace ? rest : Pace);
        }

        return true;
    }

    /// <summary>Ends the process, its unsaved work lost; the reason when Windows refuses, else null.</summary>
    public string? End()
    {
        // The process is held: its number is still its own.
        using SafeProcessHandle handle = OpenProcess(TerminateRight, false, Id);
        return !handle.IsInvalid && TerminateProcess(handle, uint.MaxValue)
            ? null
            : new Win32Exception(Marshal.GetLastWin32Error()).Message;
    }

    private static TimeSpan Rest(DateTime deadline)
    {
        TimeSpan rest = deadline - DateTime.UtcNow;
        return rest > TimeSpan.Zero ? rest : TimeSpan.Zero;
    }

    // The process list needs no right on the process, and holds it until its last thread is gone, its files closed. The exit
    // code says less: Windows gives it while the process is still ending.
    private bool IsListed()
    {
        Process[] running = Process.GetProcessesByName(_name);
        bool listed = Array.Exists(running, other => other.Id == Id);
        Array.ForEach(running, other => other.Dispose());
        return listed;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW")]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder name, ref int size);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateProcess(SafeProcessHandle process, uint exitCode);
}
