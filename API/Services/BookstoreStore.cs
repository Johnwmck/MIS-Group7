using System.Text.Json;
using Microsoft.Data.Sqlite;
using Team7Books.Api.Models;

namespace Team7Books.Api.Services;

// Only one API process may own a database. All mutations prepare a detached
// candidate, persist it, then publish it under the shared lock.
public sealed class BookstoreStore : IDisposable
{
    // --- Storage configuration and current state ---
    private static readonly JsonSerializerOptions json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly string seedPath;
    private readonly FileStream ownership;
    private readonly SqliteBookstorePersistence database;
    private BookstoreState state;
    private readonly IConfiguration configuration;
    private readonly bool development;
    public List<Promotion> Promotions => state.Promotions;
    public List<RewardEntry> Rewards => state.Rewards;
    public List<StaffAccount> Staff => state.Staff;
    public object SyncRoot { get; } = new();
    public List<Book> Books => state.Books;
    public List<Order> Orders => state.Orders;
    public int NextBookId => state.NextBookId;
    public int NextOrderId => state.NextOrderId;
    public List<Customer> Customers => state.Customers;
    public int NextCustomerId => state.NextCustomerId;

    // --- Startup loading and exclusive file ownership ---
    // Saved state wins over seeds. A bad saved file must never trigger a reset.

    public BookstoreStore(IWebHostEnvironment environment, IConfiguration configuration)
    {
        this.configuration = configuration;
        development = environment.IsDevelopment();
        seedPath = Path.GetFullPath(configuration["Bookstore:SeedPath"] ??
            Path.Combine(AppContext.BaseDirectory, "SeedData", "Team7_SeedBooks.csv"));
        var databasePath = Path.GetFullPath(configuration["Bookstore:DatabasePath"] ??
            Path.Combine(environment.ContentRootPath, "App_Data", "bookstore.db"));
        var import = configuration.GetValue<bool>("Bookstore:ImportLegacy");
        var configuredSource = configuration["Bookstore:LegacySourcePath"];
        if (import && string.IsNullOrWhiteSpace(configuredSource))
            throw new InvalidDataException("Explicit import requires Bookstore:LegacySourcePath pointing to the JSON source.");
        var sourcePath = import ? Path.GetFullPath(configuredSource!) : null;
        if (string.Equals(sourcePath, databasePath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The SQLite destination and legacy JSON source must be different files.");

        var directory = Path.GetDirectoryName(databasePath)!;
        Directory.CreateDirectory(directory);
        ownership = new FileStream(databasePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            database = new SqliteBookstorePersistence(databasePath);
            state = database.Initialize(() =>
            {
                if (sourcePath is not null)
                    return LegacyBookstoreImport.Read(sourcePath, seedPath, configuration, development);

                var archive = Path.Combine(directory, "legacy");
                if (File.Exists(Path.Combine(directory, "bookstore-state.json")) ||
                    Directory.Exists(archive) && Directory.EnumerateFiles(archive, "*.json").Any() ||
                    File.Exists(configuration["Bookstore:StatePath"]) || File.Exists(configuredSource))
                    throw new InvalidDataException("Legacy bookstore data exists but SQLite is not initialized. Restore an existing SQLite backup or explicitly import with Bookstore:ImportLegacy=true and Bookstore:LegacySourcePath. No catalog was seeded.");

                var initial = SeedCatalog.Load(seedPath);
                StateMigration.Apply(initial, configuration, development);
                SavedStateValidation.Validate(initial);
                return initial;
            }, import);
        }
        catch (Exception error)
        {
            database?.Dispose(); ownership.Dispose();
            if (error is SqliteException)
                throw new InvalidDataException("Unable to initialize/load the bookstore SQLite schema. The source was not reset. Preserve the files and check the schema, permissions and available disk space.", error);
            throw;
        }
    }

    // --- Snapshot preparation and durable commit ---
    // Called only while SyncRoot is held. Deep-copy prevents failed saves from
    // changing the catalog, orders, or ID counters visible to other requests.
    public BookstoreState CreateSnapshot() =>
        JsonSerializer.Deserialize<BookstoreState>(JsonSerializer.Serialize(state, json), json)!;

    // Caller holds SyncRoot through validation, transaction commit, and publication.
    public void Commit(BookstoreState candidate)
    {
        SavedStateValidation.Validate(candidate);
        try { WriteState(candidate); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SqliteException)
        {
            throw new StatePersistenceException("Unable to save bookstore data. No changes were applied.", error);
        }
        state = candidate;
    }

    // --- Explicit demo reset ---

    public void Reset()
    {
        lock (SyncRoot)
        {
            var clean = SeedCatalog.Load(seedPath);
            StateMigration.Apply(clean, configuration, development, createStaff: false);
            // Staff identities remain so the authorized operator stays signed in.
            clean.Staff = CreateSnapshot().Staff;
            clean.NextStaffId = state.NextStaffId;
            Commit(clean);
        }
    }

    private void WriteState(BookstoreState candidate) => database.Save(candidate);

    // --- Process-lifetime cleanup ---

    public void Dispose() { database.Dispose(); ownership.Dispose(); }
}

public sealed class StatePersistenceException : Exception
{
    public StatePersistenceException(string message, Exception inner) : base(message, inner) { }
}
