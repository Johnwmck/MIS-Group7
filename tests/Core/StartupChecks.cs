using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Team7Books.Api.Models;
using Team7Books.Api.Services;

static class StartupChecks
{
    public static void Run(string root, string temporary, Action<bool, string> check)
    {
        var seed = Path.Combine(root, "Seed Data", "Team7_SeedBooks.csv");
        var expected = SeedCatalog.Load(seed);
        (TestEnvironment Env, IConfiguration Config, string Directory) Fixture(string name)
        {
            var api = Path.Combine(temporary, "startup", name, "API");
            var directory = Path.Combine(api, "App_Data"); Directory.CreateDirectory(directory);
            return (new TestEnvironment { ContentRootPath = api },
                new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
                    ["Bookstore:SeedPath"] = seed,
                    ["Bookstore:StatePath"] = "invalid\0deprecated-path",
                    ["Bookstore:LegacySourcePath"] = "invalid\0unused-import-source"
                }).Build(), directory);
        }
        BookstoreStore Open((TestEnvironment Env, IConfiguration Config, string Directory) fixture) => new(fixture.Env, fixture.Config);
        bool Seeded(BookstoreStore store) => store.Books.Count == 573 && store.Staff.Count == 2 && store.Promotions.Count == 2 && store.Orders.Count == 0 && store.Customers.Count == 0 && store.Rewards.Count == 0 &&
            store.Books.Select(b => (b.Id, b.Isbn, b.Inventory, b.Description, b.AuthorBio, b.SeriesName, b.SeriesOrder)).SequenceEqual(
                expected.Books.Select(b => (b.Id, b.Isbn, b.Inventory, b.Description, b.AuthorBio, b.SeriesName, b.SeriesOrder)));
        var fresh = Fixture("fresh");
        using (var store = Open(fresh)) check(Seeded(store), "default SQLite path seeds all 573 exact catalog records without JSON or migration options");
        check(File.Exists(Path.Combine(fresh.Directory, "bookstore.db")), "deprecated JSON settings never select the normal database or block startup");

        foreach (var malformed in new[] { false, true })
        {
            var fixture = Fixture(malformed ? "malformed" : "valid");
            var source = Path.Combine(fixture.Directory, "bookstore-state.json");
            var old = SeedCatalog.Load(seed); old.Books[0].Inventory = 999;
            File.WriteAllText(source, malformed ? "{malformed demo JSON" : JsonSerializer.Serialize(old, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            var bytes = File.ReadAllBytes(source);
            using (var store = Open(fixture)) check(Seeded(store), (malformed ? "malformed" : "valid edited") + " legacy JSON never imports or blocks automatic seeded startup");
            check(!File.Exists(source) && bytes.SequenceEqual(File.ReadAllBytes(Path.Combine(fixture.Directory, "legacy", "bookstore-state.json"))),
                "automatic archive preserves " + (malformed ? "malformed" : "valid") + " JSON byte-for-byte");
        }

        var pristine = Fixture("pristine");
        File.WriteAllBytes(Path.Combine(pristine.Directory, "bookstore.db"), []);
        File.WriteAllText(Path.Combine(pristine.Directory, "bookstore-state.json"), "{old failed startup");
        using (var store = Open(pristine)) check(Seeded(store), "pristine SQLite left by failed startup initializes despite malformed legacy JSON");

        var existing = Fixture("existing");
        using (var store = Open(existing))
        { lock (store.SyncRoot) { var candidate = store.CreateSnapshot(); candidate.Books[0].Inventory = 123; store.Commit(candidate); } }
        File.WriteAllText(Path.Combine(existing.Directory, "bookstore-state.json"), "{ignore this JSON");
        using (var store = Open(existing)) check(store.Books[0].Inventory == 123, "initialized SQLite data survives startup alongside malformed legacy JSON");
        check(File.Exists(Path.Combine(existing.Directory, "legacy", "bookstore-state.json")), "legacy JSON is also archived beside an already initialized database");

        var collision = Fixture("collision");
        var archive = Path.Combine(collision.Directory, "legacy"); Directory.CreateDirectory(archive);
        var original = Path.Combine(archive, "bookstore-state.json"); File.WriteAllText(original, "previous archive");
        var newSource = Path.Combine(collision.Directory, "bookstore-state.json"); File.WriteAllText(newSource, "new archive");
        using (var store = Open(collision)) check(Seeded(store), "archive filename collision never blocks startup");
        check(File.ReadAllText(original) == "previous archive" && Directory.GetFiles(archive, "*.json").Length == 2 &&
            Directory.GetFiles(archive, "*.json").Any(p => File.ReadAllText(p) == "new archive"), "colliding archives receive unused names and existing files are never overwritten");

        foreach (var locked in new[] { true, false })
        {
            var failure = Fixture(locked ? "locked" : "archive-file");
            var source = Path.Combine(failure.Directory, "bookstore-state.json"); File.WriteAllText(source, "untouched demo state");
            if (!locked) File.WriteAllText(Path.Combine(failure.Directory, "legacy"), "archive directory is blocked by a file");
            using var ownership = locked ? new FileStream(source + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None) : null;
            var stderr = Console.Error; using var warning = new StringWriter();
            try
            {
                Console.SetError(warning);
                using var store = Open(failure);
                check(Seeded(store), "archival " + (locked ? "lock" : "directory") + " failure never prevents SQLite initialization");
                lock (store.SyncRoot) { var candidate = store.CreateSnapshot(); candidate.Books[0].Inventory = 88; store.Commit(candidate); }
            }
            finally { Console.SetError(stderr); }
            check(warning.ToString().Contains("SQLite remains active") && File.ReadAllText(source) == "untouched demo state",
                "failed archive leaves JSON untouched and reports a concise warning");
            try { Console.SetError(warning); using var store = Open(failure); check(store.Books[0].Inventory == 88, "SQLite mutations persist across restart even while archival keeps failing"); }
            finally { Console.SetError(stderr); }
        }
    }
}
