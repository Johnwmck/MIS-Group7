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
    private readonly string statePath;
    private readonly string seedPath;
    private readonly FileStream ownership;
    private readonly SqliteBookstorePersistence database;
    private readonly FileStream legacyOwnership;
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
        statePath = Path.GetFullPath(configuration["Bookstore:StatePath"] ??
            Path.Combine(environment.ContentRootPath, "App_Data", "bookstore-state.json"));
        seedPath = Path.GetFullPath(configuration["Bookstore:SeedPath"] ??
            Path.Combine(AppContext.BaseDirectory, "SeedData", "Team7_SeedBooks.csv"));
        var databasePath = Path.GetFullPath(configuration["Bookstore:DatabasePath"] ??
            (configuration["Bookstore:StatePath"] is not null ? Path.ChangeExtension(statePath, ".db") :
                Path.Combine(environment.ContentRootPath, "App_Data", "bookstore.db")));
        if (string.Equals(statePath, databasePath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Bookstore DatabasePath and legacy StatePath must be different files.");
        Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(statePath)!);
        ownership = new FileStream(databasePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            // Also exclude older JSON-based API processes during and after import.
            legacyOwnership = new FileStream(statePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            database = new SqliteBookstorePersistence(databasePath);
            state = database.Initialize(InitialState, File.Exists(statePath) ? "legacy-json" : "seed");
        }
        catch (Exception error)
        {
            database?.Dispose(); legacyOwnership?.Dispose(); ownership.Dispose();
            if (error is SqliteException)
                throw new InvalidDataException("Unable to initialize/load the bookstore SQLite schema. The source was not reset. Preserve the files and check the schema, permissions and available disk space.", error);
            throw;
        }
    }

    private BookstoreState InitialState()
    {
        BookstoreState initial;
        if (File.Exists(statePath))
        {
            var savedJson = File.ReadAllText(statePath);
            using (var document = JsonDocument.Parse(savedJson))
            {
                ExactDecimal.ValidateLegacy(document.RootElement);
                if (document.RootElement.TryGetProperty("version", out var version) && version.GetInt32() == 2)
                    foreach (var name in new[] { "customers", "promotions", "rewards", "staff", "nextCustomerId", "nextPromotionId", "nextStaffId" })
                        if (!document.RootElement.TryGetProperty(name, out _)) throw new InvalidDataException("Saved bookstore state is missing a version 2 field. It was not reset.");
            }
            initial = JsonSerializer.Deserialize<BookstoreState>(savedJson, json)
                ?? throw new InvalidDataException("Saved bookstore state is empty.");
            SavedStateValidation.Validate(initial);
            StateMigration.Apply(initial, configuration, development);
            CatalogMetadataMigration.Apply(initial, savedJson, seedPath);
        }
        else
        {
            initial = SeedCatalog.Load(seedPath);
            StateMigration.Apply(initial, configuration, development);
        }
        SavedStateValidation.Validate(initial);
        return initial;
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

    public void Dispose() { database.Dispose(); legacyOwnership.Dispose(); ownership.Dispose(); }
}

public sealed class StatePersistenceException : Exception
{
    public StatePersistenceException(string message, Exception inner) : base(message, inner) { }
}
