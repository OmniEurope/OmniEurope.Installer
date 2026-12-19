namespace LyraEuropa.Installer.Msi;

/// <summary>
/// Where <see cref="Building.MsiPackageBuilder"/> writes the MSI database: msi.dll (<see cref="MsiDatabase"/>) or the
/// managed writer, which needs no Windows component. Both receive the same <c>CREATE TABLE</c> and
/// <c>INSERT INTO ... VALUES (?, ...)</c> statements.
/// </summary>
internal interface IMsiDatabaseWriter : IDisposable
{
    void Execute(string sql, params object?[] parameters);

    /// <summary>An <c>INSERT</c> run once per row.</summary>
    IMsiInsert Prepare(string sql);

    void SetSummaryInformation(IReadOnlyDictionary<uint, object> properties);

    /// <summary>Writes the database to the file it was opened for.</summary>
    void Save();
}

/// <summary>A prepared <c>INSERT</c>, executed with one row of values at a time.</summary>
internal interface IMsiInsert : IDisposable
{
    void Execute(params object?[] parameters);
}
