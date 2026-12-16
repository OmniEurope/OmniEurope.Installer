using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using OmniEurope.Installer.Compound;
using Shouldly;

namespace OmniEurope.Installer.Tests;

/// <summary>Windows itself (ole32 structured storage, the component msi.dll builds on) reads the files the managed writer produces.</summary>
public sealed class CompoundFileWindowsTests : IDisposable
{
    private const int ReadExclusive = 0x10;
    private static readonly Guid MsiClass = Guid.Parse("000C1084-0000-0000-C000-000000000046");

    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    [WindowsFact]
    public void Windows_reads_every_stream_and_the_class_of_a_file_with_every_size_class()
    {
        CompoundStream[] streams =
        [
            .. Enumerable.Range(0, 40).Select(index => new CompoundStream($"\u4840Table{index}", CompoundFileWriterTests.Bytes(index * 131 % 5000, index))),
            new("Empty", Array.Empty<byte>()),
            new("Large", CompoundFileWriterTests.Bytes(300_000, 99)),
        ];

        AssertWindowsReads(streams);
    }

    [WindowsFact]
    public void Windows_reads_a_file_whose_fat_is_listed_by_a_difat_chain()
    {
        AssertWindowsReads([new CompoundStream("Big", CompoundFileWriterTests.Bytes(9 * 1024 * 1024, 5)), new CompoundStream("Small", CompoundFileWriterTests.Bytes(77, 6))]);
    }

    private void AssertWindowsReads(CompoundStream[] streams)
    {
        string path = _temp.Combine("file.cfb");
        File.WriteAllBytes(path, CompoundFileWriterTests.Write(streams));

        Guid iid = typeof(IStorage).GUID;
        Marshal.ThrowExceptionForHR(NativeMethods.StgOpenStorageEx(path, ReadExclusive, 0, 0, IntPtr.Zero, IntPtr.Zero, ref iid, out IntPtr pointer));
        var storage = (IStorage)Marshal.GetObjectForIUnknown(pointer);
        try
        {
            storage.Stat(out STATSTG root, 1);
            root.clsid.ShouldBe(MsiClass);

            storage.EnumElements(0, IntPtr.Zero, 0, out IEnumSTATSTG enumerator);
            var names = new List<string>();
            var item = new STATSTG[1];
            while (enumerator.Next(1, item, out uint fetched) == 0 && fetched == 1)
            {
                names.Add(item[0].pwcsName);
                item[0].type.ShouldBe((int)STGTY.STGTY_STREAM);
                item[0].cbSize.ShouldBe(streams.Single(stream => stream.Name == item[0].pwcsName).Data.Length);
            }

            names.OrderBy(name => name, StringComparer.Ordinal).ShouldBe(streams.Select(stream => stream.Name).OrderBy(name => name, StringComparer.Ordinal));
            foreach (CompoundStream expected in streams)
            {
                storage.OpenStream(expected.Name, IntPtr.Zero, ReadExclusive, 0, out IStream stream);
                byte[] actual = new byte[expected.Data.Length];
                int read = 0;
                while (read < actual.Length)
                {
                    byte[] chunk = new byte[Math.Min(65536, actual.Length - read)];
                    IntPtr count = Marshal.AllocHGlobal(sizeof(int));
                    try
                    {
                        stream.Read(chunk, chunk.Length, count);
                        int got = Marshal.ReadInt32(count);
                        got.ShouldBeGreaterThan(0, expected.Name);
                        Array.Copy(chunk, 0, actual, read, got);
                        read += got;
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(count);
                    }
                }

                actual.ShouldBe(expected.Data.ToArray(), expected.Name);
                Marshal.ReleaseComObject(stream);
            }

            Marshal.ReleaseComObject(enumerator);
        }
        finally
        {
            Marshal.ReleaseComObject(storage);
            Marshal.Release(pointer);
        }
    }

    private enum STGTY
    {
        STGTY_STREAM = 2,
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
