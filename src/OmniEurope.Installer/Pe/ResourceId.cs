namespace OmniEurope.Installer.Pe;

/// <summary>The identifier of a Win32 resource type, name or language level: a 16-bit number or a string.</summary>
internal readonly record struct ResourceId : IComparable<ResourceId>
{
    private ResourceId(ushort number, string? text)
    {
        Number = number;
        Text = text;
    }

    /// <summary>The number of an integer identifier (0 for a string one).</summary>
    public ushort Number { get; }

    /// <summary>The text of a string identifier, null for an integer one.</summary>
    public string? Text { get; }

    /// <summary>Whether this is a string identifier.</summary>
    public bool IsText => Text is not null;

    /// <summary>An integer identifier.</summary>
    public static ResourceId OfNumber(ushort number) => new(number, null);

    /// <summary>A string identifier.</summary>
    public static ResourceId OfText(string text) => new(0, text);

    /// <summary>Named entries come first, compared without case, then the numbers in ascending order: the order a resource directory keeps.</summary>
    public int CompareTo(ResourceId other)
    {
        if (IsText != other.IsText)
        {
            return IsText ? -1 : 1;
        }

        return IsText
            ? string.CompareOrdinal(Text!.ToUpperInvariant(), other.Text!.ToUpperInvariant())
            : Number.CompareTo(other.Number);
    }

    /// <inheritdoc />
    public override string ToString() => Text ?? Number.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
