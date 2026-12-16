namespace OmniEurope.Installer.Compound;

/// <summary>
/// The red-black tree that links the directory entries of a compound file: the streams, already sorted, become a
/// balanced search tree whose only red nodes are the ones of its incomplete last level, so every path holds the same
/// number of black nodes. Directory entry ids are the stream index plus one (entry 0 is the root storage).
/// </summary>
internal sealed class DirectoryTree
{
    private const uint NoStream = 0xFFFFFFFF;

    private readonly uint[] _left;
    private readonly uint[] _right;
    private readonly bool[] _red;

    public DirectoryTree(int count)
    {
        _left = new uint[count];
        _right = new uint[count];
        _red = new bool[count];
        Array.Fill(_left, NoStream);
        Array.Fill(_right, NoStream);
        if (count == 0)
        {
            Root = NoStream;
            return;
        }

        int levels = (int)Math.Floor(Math.Log2(count));
        bool perfect = count == (1 << (levels + 1)) - 1;
        Root = Build(0, count, 0, levels, perfect);
    }

    /// <summary>The directory entry id of the root of the tree, the child of the root storage.</summary>
    public uint Root { get; }

    public uint Left(int index) => _left[index];

    public uint Right(int index) => _right[index];

    public bool IsRed(int index) => _red[index];

    private uint Build(int low, int high, int depth, int levels, bool perfect)
    {
        if (low >= high)
        {
            return NoStream;
        }

        int middle = (low + high) / 2;
        _left[middle] = Build(low, middle, depth + 1, levels, perfect);
        _right[middle] = Build(middle + 1, high, depth + 1, levels, perfect);
        _red[middle] = !perfect && depth == levels;
        return (uint)(middle + 1);
    }
}
