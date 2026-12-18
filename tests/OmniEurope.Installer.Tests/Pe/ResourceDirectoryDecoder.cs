using System.Buffers.Binary;
using System.Reflection.PortableExecutable;
using System.Text;

namespace OmniEurope.Installer.Tests.Pe;

/// <summary>
/// An independent reader of the Win32 resources of a PE file, written from the format (IMAGE_RESOURCE_DIRECTORY,
/// directory entries, data entries) and not from the code under test: it follows the data directory of the PE headers
/// parsed by the framework, and returns every resource as <c>type/name/language</c> to its data and code page.
/// </summary>
internal static class ResourceDirectoryDecoder
{
    public static Dictionary<string, (byte[] Data, uint CodePage)> Decode(byte[] file)
    {
        var headers = new PEHeaders(new MemoryStream(file));
        var directory = headers.PEHeader!.ResourceTableDirectory;
        var found = new Dictionary<string, (byte[], uint)>();
        if (directory.RelativeVirtualAddress == 0)
        {
            return found;
        }

        SectionHeader section = headers.SectionHeaders.Single(candidate => directory.RelativeVirtualAddress >= candidate.VirtualAddress
            && directory.RelativeVirtualAddress < candidate.VirtualAddress + Math.Max(candidate.VirtualSize, candidate.SizeOfRawData));
        int Offset(int rva) => section.PointerToRawData + (rva - section.VirtualAddress);
        int root = Offset(directory.RelativeVirtualAddress);

        void Walk(int table, string path, int depth)
        {
            int count = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(table + 12)) + BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(table + 14));
            for (int index = 0; index < count; index++)
            {
                int entry = table + 16 + (8 * index);
                uint name = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(entry));
                uint target = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(entry + 4));
                string label;
                if ((name & 0x80000000) != 0)
                {
                    int text = root + (int)(name & 0x7FFFFFFF);
                    label = Encoding.Unicode.GetString(file, text + 2, 2 * BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(text)));
                }
                else
                {
                    label = name.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }

                string next = path.Length == 0 ? label : path + "/" + label;
                if ((target & 0x80000000) != 0)
                {
                    Walk(root + (int)(target & 0x7FFFFFFF), next, depth + 1);
                    continue;
                }

                int data = root + (int)target;
                int rva = (int)BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(data));
                int size = (int)BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(data + 4));
                found[next] = (file.AsSpan(Offset(rva), size).ToArray(), BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(data + 8)));
            }
        }

        Walk(root, string.Empty, 0);
        return found;
    }
}
