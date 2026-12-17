using OmniEurope.Installer.Msi;

namespace OmniEurope.Installer.Database;

/// <summary>The managed writer behind <see cref="IMsiDatabaseWriter"/>: the rows are kept in memory, then written to <c>path</c> by <see cref="Save"/>.</summary>
internal sealed class ManagedMsiDatabaseFile(string path, int codepage) : IMsiDatabaseWriter
{
    private readonly ManagedMsiDatabase _database = new(codepage);

    public void Execute(string sql, params object?[] parameters) => _database.Execute(sql, parameters);

    public IMsiInsert Prepare(string sql) => new Insert(_database, sql);

    public void SetSummaryInformation(IReadOnlyDictionary<uint, object> properties) => _database.SetSummaryInformation(properties);

    public void Save()
    {
        using FileStream output = File.Create(path);
        _database.Write(output);
    }

    public void Dispose()
    {
        // Nothing is held open: the file only exists once Save has written it.
    }

    private sealed class Insert(ManagedMsiDatabase database, string sql) : IMsiInsert
    {
        public void Execute(params object?[] parameters) => database.Execute(sql, parameters);

        public void Dispose()
        {
            // Every row was stored by Execute.
        }
    }
}
