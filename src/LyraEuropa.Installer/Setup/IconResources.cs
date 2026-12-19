using System.Buffers.Binary;
using LyraEuropa.Installer.Pe;

namespace LyraEuropa.Installer.Setup;

/// <summary>
/// Copies the first icon group of one executable into another, so the setup program shows the product's icon in
/// Explorer, the taskbar and its own window. The resources are read and written as plain PE data (see
/// <see cref="PeResourceReader"/> and <see cref="PeResourceWriter"/>), so this runs on every operating system.
/// </summary>
internal static class IconResources
{
    private const int GroupHeaderLength = 6;
    private const int GroupEntryLength = 14;
    private const int ImageIdOffset = 12;
    private static readonly ResourceId IconType = ResourceId.OfNumber(3);
    private static readonly ResourceId GroupIconType = ResourceId.OfNumber(14);

    /// <summary>Writes the icon group of <paramref name="sourceExecutable"/> into <paramref name="targetExecutable"/>.</summary>
    /// <exception cref="InvalidOperationException">The source has no icon.</exception>
    /// <exception cref="InvalidDataException">One of the files is not a PE executable.</exception>
    public static void Copy(string sourceExecutable, string targetExecutable)
    {
        (byte[] group, List<(ushort Id, byte[] Data)> icons) = ReadFirstGroup(sourceExecutable);
        byte[] target = File.ReadAllBytes(targetExecutable);
        ResourceTree resources = PeResourceReader.Read(new MemoryStream(target), targetExecutable);
        foreach ((ushort id, byte[] data) in icons)
        {
            resources.Remove(IconType, ResourceId.OfNumber(id));
            resources.Set(IconType, ResourceId.OfNumber(id), 0, ResourceEntry.FromBytes(data));
        }

        // Language 0 (neutral) under the name 1, whatever languages the target held under that name.
        resources.Remove(GroupIconType, ResourceId.OfNumber(1));
        resources.Set(GroupIconType, ResourceId.OfNumber(1), 0, ResourceEntry.FromBytes(group));
        File.WriteAllBytes(targetExecutable, PeResourceWriter.Replace(target, resources, targetExecutable));
    }

    /// <summary>The first icon group of <paramref name="executable"/> with its images, renumbered 1 to n (the group entry's last two bytes hold the image id).</summary>
    /// <exception cref="InvalidOperationException">The executable has no icon, or an icon group that does not match its images.</exception>
    /// <exception cref="InvalidDataException">The file is not a PE executable.</exception>
    internal static (byte[] Group, List<(ushort Id, byte[] Data)> Icons) ReadFirstGroup(string executable)
    {
        ResourceTree resources = PeResourceReader.ReadFile(executable);
        ResourceId? groupName = resources.Names(GroupIconType).Cast<ResourceId?>().FirstOrDefault();
        ResourceEntry groupEntry = (groupName is { } name ? resources.Find(GroupIconType, name) : null)
            ?? throw new InvalidOperationException($"{executable} has no icon.");
        byte[] group = (byte[])groupEntry.Data.Clone();
        int count = group.Length >= GroupHeaderLength ? BinaryPrimitives.ReadUInt16LittleEndian(group.AsSpan(4)) : 0;
        if (count == 0 || group.Length < GroupHeaderLength + (count * GroupEntryLength))
        {
            throw new InvalidOperationException($"{executable} has an unreadable icon group.");
        }

        var icons = new List<(ushort, byte[])>(count);
        for (int index = 0; index < count; index++)
        {
            int entry = GroupHeaderLength + (index * GroupEntryLength);
            ushort sourceId = BinaryPrimitives.ReadUInt16LittleEndian(group.AsSpan(entry + ImageIdOffset));
            byte[] image = resources.Find(IconType, ResourceId.OfNumber(sourceId))?.Data
                ?? throw new InvalidOperationException($"{executable} lacks icon image {sourceId}.");
            ushort id = (ushort)(index + 1);
            BinaryPrimitives.WriteUInt16LittleEndian(group.AsSpan(entry + ImageIdOffset), id);
            icons.Add((id, image));
        }

        return (group, icons);
    }
}
