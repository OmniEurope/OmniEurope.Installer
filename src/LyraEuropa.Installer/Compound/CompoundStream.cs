namespace LyraEuropa.Installer.Compound;

/// <summary>A stream stored directly under the root storage of a compound file.</summary>
/// <param name="Name">The stream name: 1 to 31 UTF-16 code units, none of <c>/ \ : !</c>, unique ignoring case.</param>
/// <param name="Data">The bytes of the stream.</param>
internal sealed record CompoundStream(string Name, ReadOnlyMemory<byte> Data);
