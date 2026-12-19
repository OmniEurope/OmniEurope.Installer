using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace LyraEuropa.Installer.Tests;

/// <summary>
/// Reads a compound file through Windows itself (ole32 structured storage, the component msi.dll builds on), whatever
/// the writer: the managed writer, or msi.dll with its 4096-byte sectors.
/// </summary>
internal static class WindowsStorage
{
    private const int ReadExclusive = 0x10;
    private const int StatStream = 2;

    /// <summary>Every stream directly under the root storage, with the class of the root storage.</summary>
    public static (Guid RootClass, IReadOnlyList<(string Name, byte[] Data)> Streams) Read(string path)
    {
        Guid iid = typeof(IStorage).GUID;
        Marshal.ThrowExceptionForHR(NativeMethods.StgOpenStorageEx(path, ReadExclusive, 0, 0, IntPtr.Zero, IntPtr.Zero, ref iid, out IntPtr pointer));
        var storage = (IStorage)Marshal.GetObjectForIUnknown(pointer);
        try
        {
            storage.Stat(out STATSTG root, 1);
            storage.EnumElements(0, IntPtr.Zero, 0, out IEnumSTATSTG enumerator);
            var streams = new List<(string, byte[])>();
            var item = new STATSTG[1];
            while (enumerator.Next(1, item, out uint fetched) == 0 && fetched == 1)
            {
                if (item[0].type != StatStream)
                {
                    throw new InvalidDataException($"'{item[0].pwcsName}' is not a stream.");
                }

                streams.Add((item[0].pwcsName, ReadStream(storage, item[0].pwcsName, item[0].cbSize)));
            }

            Marshal.ReleaseComObject(enumerator);
            return (root.clsid, streams);
        }
        finally
        {
            Marshal.ReleaseComObject(storage);
            Marshal.Release(pointer);
        }
    }

    private static byte[] ReadStream(IStorage storage, string name, long length)
    {
        storage.OpenStream(name, IntPtr.Zero, ReadExclusive, 0, out IStream stream);
        try
        {
            byte[] data = new byte[length];
            int read = 0;
            IntPtr count = Marshal.AllocHGlobal(sizeof(int));
            try
            {
                while (read < data.Length)
                {
                    byte[] chunk = new byte[Math.Min(65536, data.Length - read)];
                    stream.Read(chunk, chunk.Length, count);
                    int got = Marshal.ReadInt32(count);
                    if (got <= 0)
                    {
                        throw new InvalidDataException($"Stream '{name}' ended after {read} of {length} bytes.");
                    }

                    Array.Copy(chunk, 0, data, read, got);
                    read += got;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(count);
            }

            return data;
        }
        finally
        {
            Marshal.ReleaseComObject(stream);
        }
    }

    [ComImport]
    [Guid("0000000B-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IStorage
    {
        void CreateStream([MarshalAs(UnmanagedType.LPWStr)] string name, int mode, int reserved1, int reserved2, out IStream stream);

        void OpenStream([MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr reserved1, int mode, int reserved2, out IStream stream);

        void CreateStorage([MarshalAs(UnmanagedType.LPWStr)] string name, int mode, int reserved1, int reserved2, out IntPtr storage);

        void OpenStorage([MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr priority, int mode, IntPtr exclude, int reserved, out IntPtr storage);

        void CopyTo(int excludeCount, IntPtr excludeIids, IntPtr excludeNames, IntPtr destination);

        void MoveElementTo([MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr destination, [MarshalAs(UnmanagedType.LPWStr)] string newName, int flags);

        void Commit(int flags);

        void Revert();

        void EnumElements(int reserved1, IntPtr reserved2, int reserved3, out IEnumSTATSTG enumerator);

        void DestroyElement([MarshalAs(UnmanagedType.LPWStr)] string name);

        void RenameElement([MarshalAs(UnmanagedType.LPWStr)] string oldName, [MarshalAs(UnmanagedType.LPWStr)] string newName);

        void SetElementTimes([MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr created, IntPtr accessed, IntPtr modified);

        void SetClass(ref Guid clsid);

        void SetStateBits(int bits, int mask);

        void Stat(out STATSTG statstg, int flag);
    }

    [ComImport]
    [Guid("0000000D-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumSTATSTG
    {
        [PreserveSig]
        int Next(uint count, [Out, MarshalAs(UnmanagedType.LPArray)] STATSTG[] items, out uint fetched);

        void Skip(uint count);

        void Reset();

        void Clone(out IEnumSTATSTG clone);
    }

    private static class NativeMethods
    {
        [DllImport("ole32.dll", CharSet = CharSet.Unicode)]
        public static extern int StgOpenStorageEx(string name, int mode, int format, int attributes, IntPtr options, IntPtr reserved, ref Guid iid, out IntPtr storage);
    }
}
