namespace LyraEuropa.Installer.Pe;

/// <summary>
/// The resources of a PE file as the three-level tree Windows keeps them in: type, then name, then language. Each level
/// is ordered the way a resource directory must be (see <see cref="ResourceId.CompareTo"/>).
/// </summary>
internal sealed class ResourceTree
{
    private readonly SortedDictionary<ResourceId, SortedDictionary<ResourceId, SortedDictionary<ushort, ResourceEntry>>> _types = [];

    /// <summary>The resource types present, in directory order.</summary>
    public IEnumerable<ResourceId> Types => _types.Keys;

    /// <summary>The names under <paramref name="type"/>, in directory order (none for an absent type).</summary>
    public IEnumerable<ResourceId> Names(ResourceId type) =>
        _types.TryGetValue(type, out var names) ? names.Keys : [];

    /// <summary>The languages of one resource, in ascending order (none when it is absent).</summary>
    public IEnumerable<ushort> Languages(ResourceId type, ResourceId name) =>
        _types.TryGetValue(type, out var names) && names.TryGetValue(name, out var languages) ? languages.Keys : [];

    /// <summary>The resource <paramref name="type"/>/<paramref name="name"/> in <paramref name="language"/>, or the neutral one, or the first language present; null when absent.</summary>
    public ResourceEntry? Find(ResourceId type, ResourceId name, ushort? language = null)
    {
        if (!_types.TryGetValue(type, out var names) || !names.TryGetValue(name, out var languages) || languages.Count == 0)
        {
            return null;
        }

        if (language is { } wanted && languages.TryGetValue(wanted, out ResourceEntry? exact))
        {
            return exact;
        }

        return languages.TryGetValue(0, out ResourceEntry? neutral) ? neutral : languages.First().Value;
    }

    /// <summary>Stores <paramref name="entry"/> under the three levels, replacing what was there.</summary>
    public void Set(ResourceId type, ResourceId name, ushort language, ResourceEntry entry)
    {
        if (!_types.TryGetValue(type, out var names))
        {
            names = [];
            _types.Add(type, names);
        }

        if (!names.TryGetValue(name, out var languages))
        {
            languages = [];
            names.Add(name, languages);
        }

        languages[language] = entry;
    }

    /// <summary>Removes every language of <paramref name="type"/>/<paramref name="name"/>, and the type when it becomes empty.</summary>
    public void Remove(ResourceId type, ResourceId name)
    {
        if (_types.TryGetValue(type, out var names) && names.Remove(name) && names.Count == 0)
        {
            _types.Remove(type);
        }
    }

    /// <summary>The <c>.rsrc</c> section bytes of this tree, laid out for a section starting at <paramref name="sectionRva"/>.</summary>
    public byte[] Serialize(uint sectionRva) => new ResourceSectionLayout(_types).Build(sectionRva);
}
