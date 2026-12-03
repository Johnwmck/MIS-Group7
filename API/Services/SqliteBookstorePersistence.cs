using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Team7Books.Api.Models;

namespace Team7Books.Api.Services;

// The store owns the process lock. Every snapshot replacement, including first
// import, is one SQLite transaction. No JSON document is stored in the database.
internal sealed partial class SqliteBookstorePersistence : IDisposable
{
    private const int ApplicationId = 0x54374253; // T7BS
    private readonly SqliteConnection connection;
    private static readonly CultureInfo invariant = CultureInfo.InvariantCulture;

    public SqliteBookstorePersistence(string path)
    {
        connection = new SqliteConnection(new SqliteConnectionStringBuilder {
            DataSource = path, Mode = SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true, Pooling = false, DefaultTimeout = 5
        }.ToString());
        try
        {
            connection.Open();
            Execute("PRAGMA synchronous = FULL;");
            if ((string?)Scalar("PRAGMA quick_check;") != "ok")
                throw new InvalidDataException("Bookstore database failed its integrity check. Preserve it and restore a backup.");
        }
        catch (SqliteException error)
        {
            connection.Dispose();
            throw new InvalidDataException("Cannot open bookstore SQLite database. It was not replaced. Preserve it and check its format and permissions.", error);
        }
        catch { connection.Dispose(); throw; }
    }

    public BookstoreState Initialize(Func<BookstoreState> initialState, bool importLegacy)
    {
        using var transaction = connection.BeginTransaction();
        var version = Convert.ToInt32(Scalar("PRAGMA user_version;", transaction));
        var applicationId = Convert.ToInt32(Scalar("PRAGMA application_id;", transaction));
        // Only a truly pristine file is recoverable after an interrupted first
        // transaction. Unknown schemas and missing initialization markers fail.
        if (version == 0)
        {
            if (applicationId != 0 || Convert.ToInt32(Scalar("SELECT count(*) FROM sqlite_master WHERE name NOT LIKE 'sqlite_%';", transaction)) != 0)
                throw new InvalidDataException("Unrecognized or incomplete bookstore database. It was not replaced.");
            var candidate = initialState(); // validate/import before creating tables
            ApplyMigrations(0, transaction);
            Write(candidate, transaction);
            Insert("StoreMetadata", transaction, ["Id", "Source", "InitializedAt"], 1, importLegacy ? "legacy-json" : "seed", DateTimeOffset.UtcNow.ToString("O", invariant));
            var loaded = Read(transaction);
            SavedStateValidation.Validate(loaded);
            // Verify every field, nested record, position, counter and decimal,
            // rather than accepting an import based only on row counts.
            if (!JsonElement.DeepEquals(JsonSerializer.SerializeToElement(candidate), JsonSerializer.SerializeToElement(loaded)))
                throw new InvalidDataException("SQLite import fidelity verification failed. The source was left unchanged.");
            transaction.Commit();
            return loaded;
        }
        if (applicationId != ApplicationId || version < 1 || version > Migrations.Length)
            throw new InvalidDataException("Unsupported bookstore database schema. It was not replaced.");
        if (importLegacy) throw new InvalidDataException("Legacy import requires an uninitialized SQLite destination. The existing database was not changed.");
        ApplyMigrations(version, transaction);
        if (Convert.ToInt32(Scalar("SELECT count(*) FROM StoreMetadata WHERE Id = 1;", transaction)) != 1)
            throw new InvalidDataException("Bookstore database initialization marker is missing. Preserve it and restore a backup.");
        var state = Read(transaction);
        SavedStateValidation.Validate(state);
        transaction.Commit();
        return state;
    }

    // Append ordered schema migrations here. SQLite DDL and user_version are
    // committed together, so a failed migration leaves the previous version.
    private void ApplyMigrations(int version, SqliteTransaction transaction)
    {
        for (var index = version; index < Migrations.Length; index++)
        {
            Execute(Migrations[index], transaction);
            Execute($"PRAGMA user_version = {index + 1};", transaction);
        }
        if (version == 0) Execute($"PRAGMA application_id = {ApplicationId};", transaction);
    }

    public void Save(BookstoreState candidate)
    {
        using var transaction = connection.BeginTransaction();
        Write(candidate, transaction);
        transaction.Commit();
    }

    private SqliteCommand Command(string sql, SqliteTransaction? transaction = null)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        return command;
    }

    private void Execute(string sql, SqliteTransaction? transaction = null)
    { using var command = Command(sql, transaction); command.ExecuteNonQuery(); }
    private object? Scalar(string sql, SqliteTransaction? transaction = null)
    { using var command = Command(sql, transaction); return command.ExecuteScalar(); }

    // Table/column names come only from the static mappings below. All values
    // use parameters, including identities and ordering positions.
    private void Insert(string table, SqliteTransaction transaction, string[] columns, params object?[] values)
    {
        using var command = Command($"INSERT INTO {table} ({string.Join(',', columns)}) VALUES ({string.Join(',', columns.Select((_, i) => "$p" + i))});", transaction);
        for (var i = 0; i < values.Length; i++) command.Parameters.AddWithValue("$p" + i, values[i] ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    private List<T> Rows<T>(string table, SqliteTransaction transaction, Func<SqliteDataReader, T> map)
    {
        using var command = Command($"SELECT * FROM {table} ORDER BY Position;", transaction);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read()) rows.Add(map(reader));
        return rows;
    }

    private static object? Cents(decimal? value, string field)
    {
        if (value is null) return null;
        try
        {
            var scaled = checked(value.Value * 100m);
            if (decimal.Truncate(scaled) != scaled || scaled < 0 || scaled > long.MaxValue)
                throw new InvalidDataException($"Monetary field {field} cannot be represented as nonnegative Int64 cents. No data was rounded or saved.");
            return checked((long)scaled);
        }
        catch (OverflowException error) { throw new InvalidDataException($"Monetary field {field} exceeds SQLite cent storage. No data was saved.", error); }
    }

    private static string? Exact(decimal? value) => value?.ToString(invariant);
    private static string? Timestamp(DateTimeOffset? value) => value?.ToString("O", invariant);
    private static string? Token(Guid? value) => value?.ToString("D");
    private static int Int(SqliteDataReader r, string name) => checked((int)r.GetInt64(r.GetOrdinal(name)));
    private static string Text(SqliteDataReader r, string name) => r.GetString(r.GetOrdinal(name));
    private static string? OptionalText(SqliteDataReader r, string name) => r.IsDBNull(r.GetOrdinal(name)) ? null : Text(r, name);
    private static int? OptionalInt(SqliteDataReader r, string name) => r.IsDBNull(r.GetOrdinal(name)) ? null : Int(r, name);
    private static decimal Money(SqliteDataReader r, string name) => r.GetInt64(r.GetOrdinal(name)) / 100m;
    private static decimal? OptionalMoney(SqliteDataReader r, string name) => r.IsDBNull(r.GetOrdinal(name)) ? null : Money(r, name);
    private static decimal Decimal(SqliteDataReader r, string name) => ExactDecimal.Parse(Text(r, name), name);
    private static decimal? OptionalDecimal(SqliteDataReader r, string name) => r.IsDBNull(r.GetOrdinal(name)) ? null : Decimal(r, name);
    private static Guid GuidValue(SqliteDataReader r, string name) => Guid.ParseExact(Text(r, name), "D");
    private static Guid? OptionalGuid(SqliteDataReader r, string name) => r.IsDBNull(r.GetOrdinal(name)) ? null : GuidValue(r, name);
    private static DateTimeOffset Date(SqliteDataReader r, string name) => DateTimeOffset.ParseExact(Text(r, name), "O", invariant);
    private static bool Bool(SqliteDataReader r, string name) => Int(r, name) switch { 0 => false, 1 => true, _ => throw new InvalidDataException("Invalid database boolean.") };
    private static bool? OptionalBool(SqliteDataReader r, string name) => r.IsDBNull(r.GetOrdinal(name)) ? null : Bool(r, name);
    public void Dispose() => connection.Dispose();
}
