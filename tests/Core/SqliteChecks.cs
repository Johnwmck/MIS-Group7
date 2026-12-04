using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Team7Books.Api.Models;
using Team7Books.Api.Services;

static class SqliteChecks
{
    private static readonly JsonSerializerOptions json = new(JsonSerializerDefaults.Web);

    public static void Run(string root, string temporary, Action<bool, string> check)
    {
        var seed = Path.Combine(root, "Seed Data", "Team7_SeedBooks.csv");
        var env = new TestEnvironment { ContentRootPath = Path.Combine(root, "API") };
        var directory = Path.Combine(temporary, "sqlite"); Directory.CreateDirectory(directory);
        IConfiguration Config(string name, bool import = false) => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["Bookstore:DatabasePath"] = Path.Combine(directory, name + ".db"),
            ["Bookstore:ImportLegacy"] = import.ToString(),
            ["Bookstore:LegacySourcePath"] = Path.Combine(directory, name + ".json"),
            ["Bookstore:SeedPath"] = seed
        }).Build();
        BookstoreStore Open(string name, bool import = false) => new(env, Config(name, import));
        string Db(string name) => Path.Combine(directory, name + ".db");
        string Legacy(string name) => Path.Combine(directory, name + ".json");
        void Sql(string name, string sql) { using var c = Connect(Db(name)); using var command = c.CreateCommand(); command.CommandText = sql; command.ExecuteNonQuery(); }
        long Scalar(string name, string sql) { using var c = Connect(Db(name)); using var command = c.CreateCommand(); command.CommandText = sql; return Convert.ToInt64(command.ExecuteScalar()); }
        bool Equal(BookstoreState a, BookstoreState b) => JsonElement.DeepEquals(JsonSerializer.SerializeToElement(a), JsonSerializer.SerializeToElement(b));
        void Reject(string name, Action action)
        {
            try { action(); throw new Exception("Invalid data accepted: " + name); }
            catch (Exception e) when (e is InvalidDataException or JsonException or SqliteException or IOException) { check(true, name); }
        }

        using (var store = Open("fresh"))
        {
            check(store.Books.Count == 573 && store.Staff.Count == 2 && store.Promotions.Count == 2, "fresh SQLite startup seeds catalog, staff and offers");
            check(Scalar("fresh", "PRAGMA user_version") == 3 && Scalar("fresh", "SELECT count(*) FROM StoreMetadata") == 1, "schema and initialization versions are durable");
            check(Scalar("fresh", "SELECT count(*) FROM sqlite_master WHERE type='table'") == 14, "runtime uses fourteen relational tables");
            Reject("second store cannot own the same database", () => { using var second = Open("fresh"); });
            // A real constraint/trigger failure after deletes and preceding inserts.
            var before = store.CreateSnapshot();
            Sql("fresh", "CREATE TRIGGER RejectBook BEFORE INSERT ON Books WHEN NEW.Id = 2 BEGIN SELECT RAISE(ABORT, 'test write failure'); END;");
            try
            {
                lock (store.SyncRoot) { var candidate = store.CreateSnapshot(); candidate.Books[0].Inventory = 42; candidate.NextOrderId += 10; store.Commit(candidate); }
                throw new Exception("SQLite save unexpectedly succeeded");
            }
            catch (StatePersistenceException) { check(Equal(before, store.CreateSnapshot()), "failed SQLite transaction leaves all live state and counters unchanged"); }
            check(Scalar("fresh", "SELECT Inventory FROM Books WHERE Id=1") == before.Books[0].Inventory &&
                Scalar("fresh", "SELECT NextOrderId FROM StoreState") == before.NextOrderId && Scalar("fresh", "SELECT count(*) FROM Books") == 573,
                "failed SQLite replacement rolls back preceding deletes and inserts");
            Sql("fresh", "DROP TRIGGER RejectBook;");
            lock (store.SyncRoot) { var candidate = store.CreateSnapshot(); candidate.Books[0].Inventory = 42; store.Commit(candidate); }
            check(store.Books[0].Inventory == 42, "store remains usable after rollback");
            Reject("fractional cents rejected without rounding", () => { lock (store.SyncRoot) { var s = store.CreateSnapshot(); s.Books[0].SalePrice = .001m; store.Commit(s); } });
            Reject("out-of-range cents rejected without overflow", () => { lock (store.SyncRoot) { var s = store.CreateSnapshot(); s.Books[0].Price = decimal.MaxValue; store.Commit(s); } });
        }
        using (var store = Open("fresh")) check(store.Books[0].Inventory == 42, "committed SQLite catalog survives restart");
        check(!File.Exists(Legacy("fresh")) && !File.Exists(Path.Combine(directory, "bookstore-state.json")),
            "normal SQLite mutations and restart create no parallel JSON store");
        Reject("explicit import with a missing source never seeds", () => { using var store = Open("missing-source", true); });
        check(Scalar("missing-source", "PRAGMA user_version") == 0, "missing import source leaves SQLite uninitialized");

        var legacy = SeedCatalog.Load(seed);
        var first = legacy.Books[0]; first.Description = "Custom preserved description"; first.Inventory = 42;
        first.Isbn = "0439023483"; first.SeriesName = "Precise sequence"; first.SeriesOrder = .1234567890123456789012345678m;
        var now = DateTimeOffset.UtcNow;
        legacy.Orders.Add(new Order { Id = 1, Date = now.AddYears(-1), CustomerName = "Historical Guest", CustomerEmail = "old@example.com",
            Items = new[] { new OrderItem { BookId = first.Id, Title = "Original paid title", Price = 3.25m, Quantity = 2 } }, Total = 6.50m });
        legacy.NextOrderId = 20; legacy.NextBookId = 9999;
        File.WriteAllText(Legacy("v1"), JsonSerializer.Serialize(legacy, json));
        var originalBytes = File.ReadAllBytes(Legacy("v1"));
        using (var store = Open("ignored-source")) check(store.Books.Count == 573 && store.Orders.Count == 0,
            "legacy source selection alone never opts in or blocks seeded startup");
        BookstoreState upgraded;
        using (var store = Open("v1", true))
        {
            upgraded = store.CreateSnapshot();
            check(store.Books[0].Description == first.Description && store.Books[0].Inventory == 42 && store.Books[0].Isbn == first.Isbn && store.Books[0].SeriesOrder == first.SeriesOrder,
                "legacy migration preserves edits, leading-zero ISBN and full decimal series precision");
            check(store.Orders[0].Total == 6.50m && store.Orders[0].Tax is null && store.Orders[0].Items[0].Price == 3.25m && store.Orders[0].PointsEarned == 0,
                "untaxed historical receipts retain amounts and null tax fields without retroactive rewards");
            check(store.Staff.Count == 2 && store.Promotions.Count == 2 && store.NextBookId == 9999 && store.NextOrderId == 20, "version one migration preserves counters above deleted IDs");
        }
        check(originalBytes.SequenceEqual(File.ReadAllBytes(Legacy("v1"))), "original legacy JSON remains byte-for-byte unchanged");
        var databaseBytes = File.ReadAllBytes(Db("v1"));
        Reject("explicit import into initialized database is rejected", () => { using var store = Open("v1", true); });
        check(databaseBytes.SequenceEqual(File.ReadAllBytes(Db("v1"))), "rejected re-import leaves database byte-for-byte intact");
        File.WriteAllText(Legacy("v1"), "{invalid newer JSON");
        using (var store = Open("v1")) check(Equal(upgraded, store.CreateSnapshot()), "initialized database ignores later legacy changes and imports only once");

        var archive = Path.Combine(directory, "legacy");
        Directory.CreateDirectory(archive);
        var archived = Path.Combine(archive, "bookstore-state-archived.json");
        File.WriteAllBytes(archived, originalBytes);
        using (var store = Open("archive-missing")) check(store.Books.Count == 573, "archived JSON never prevents automatic seed initialization");
        using (var store = Open("v1")) check(Equal(upgraded, store.CreateSnapshot()), "initialized SQLite starts with archived JSON present");
        File.WriteAllText(archived, "{archived data was edited");
        using (var store = Open("v1")) check(Equal(upgraded, store.CreateSnapshot()), "later archive edits cannot affect initialized SQLite");
        File.Delete(archived);
        var standardLegacy = Path.Combine(directory, "bookstore-state.json");
        File.WriteAllBytes(standardLegacy, originalBytes);
        using (var store = Open("old-default")) check(store.Books.Count == 573 && store.Orders.Count == 0, "old default JSON is archived while SQLite initializes from seeds");
        check(!File.Exists(standardLegacy) && originalBytes.SequenceEqual(File.ReadAllBytes(Path.Combine(archive, "bookstore-state.json"))), "automatic archival preserves original bytes");

        var oldSeed = SeedCatalog.Load(seed);
        var oldShape = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(oldSeed, json))!.AsObject();
        foreach (var field in new[] { "customers", "promotions", "rewards", "staff", "nextCustomerId", "nextPromotionId", "nextStaffId" }) oldShape.Remove(field);
        foreach (var node in oldShape["books"]!.AsArray()) { node!.AsObject().Remove("authorBio"); node.AsObject().Remove("revision"); }
        File.WriteAllText(Legacy("old-shape"), oldShape.ToJsonString());
        using (var store = Open("old-shape", true))
            check(store.Books.Count == 573 && store.Books[0].AuthorBio == oldSeed.Books[0].AuthorBio && store.Books.All(b => b.Revision != Guid.Empty) && store.Staff.Count == 2,
                "old JSON with absent membership, biography and revision fields receives compatible migrations");

        // Rich v2 fixture exercises every persisted scalar and ordered child list.
        var rich = upgraded;
        rich.Books[1].Isbn = "080442957X";
        rich.Books[1].Description = null!; rich.Books[1].AuthorBio = null!;
        rich.Customers.Add(new Customer { Id = 7, FirstName = "Demo", LastName = "Reader", Email = "demo@example.com", Phone = null,
            CreatedAt = now, PasswordHash = "opaque-test-hash", NextPaymentMethodId = 42, FavoriteBookIds = [9998, 2, 1],
            PaymentMethods = [new PaymentMethod { Id = 4, Brand = "Visa", Last4 = "0042", ExpMonth = 12, ExpYear = 2035, NameOnCard = "Demo Reader", IsDefault = true }] });
        rich.NextCustomerId = 100; rich.NextStaffId = 100; rich.NextPromotionId = 100;
        rich.Promotions[0].BookIds = [9998, 1]; rich.Promotions[0].PercentOff = 12.34m;
        rich.Promotions[0].StartsAt = now.ToOffset(TimeSpan.FromHours(5.5)).AddTicks(-1); rich.Promotions[0].EndsAt = now.ToOffset(TimeSpan.FromHours(5.5)).AddTicks(1);
        rich.Orders.Add(new Order { Id = 2, CustomerId = 7, Date = now, CustomerName = "Demo Reader", CustomerEmail = "demo@example.com",
            RequestKey = Guid.NewGuid(), RequestFingerprint = "exact-fingerprint", PaymentMethod = "Visa ending in 0042",
            Items = [new OrderItem { BookId = 9998, Title = "Deleted catalog title", Price = 15.25m, RegularPrice = 20m, PromotionName = "Historical offer", Quantity = 2 }],
            RewardDiscount = 5m, PromotionSavings = 9.50m, PointsRedeemed = 100, PointsEarned = 25, Subtotal = 25.50m, Tax = 2.55m, TaxRate = .10m, Total = 28.05m,
            Cancellation = new OrderCancellation { Status = "Approved", Reason = "No longer needed", Comments = "Changed my mind",
                RequestedAt = now.AddTicks(1), DecidedAt = now.AddTicks(2), DecidedBy = "Demo Administrator",
                Items = [new CancelledItem { BookId = 9998, Quantity = 2 }],
                RefundSubtotal = 25.50m, RefundTax = 2.55m, RefundTotal = 28.05m, PointsReversed = 25, PointsRestored = 100 } });
        rich.Rewards = [new(7, 2, "Earn", 25, now), new(7, 2, "Redeem", -100, now), new(7, 2, "RefundEarn", -25, now.AddTicks(1)), new(7, 2, "RefundRedeem", 100, now.AddTicks(1))];
        SavedStateValidation.Validate(rich);
        File.WriteAllText(Legacy("v2"), JsonSerializer.Serialize(rich, json));
        using (var store = Open("v2", true)) check(Equal(rich, store.CreateSnapshot()), "complete v2 import verifies all values, hashes, stamps, snapshots, cancellations, rewards, revisions, counters and ordered links");
        using (var store = Open("v2")) check(Equal(rich, store.CreateSnapshot()), "complete relational state round-trips after restart");
        check(Scalar("v2", "SELECT TotalCents FROM Orders WHERE Id=2") == 2805 && Scalar("v2", "SELECT count(*) FROM Favorites") == 3, "SQL stores exact cents and preserves dangling favorite IDs");
        Reject("foreign keys enforce child order ownership", () => Sql("v2", "INSERT INTO OrderItems(Position,OrderId,BookId,Title,PriceCents,Quantity) VALUES(0,999,1,'orphan',100,1);"));
        Reject("SQL prevents duplicate reward kind per order", () => Sql("v2", "INSERT INTO RewardEntries SELECT * FROM RewardEntries LIMIT 1;"));
        Reject("SQL prevents duplicate checkout keys", () => Sql("v2", "UPDATE Orders SET RequestKey=(SELECT RequestKey FROM Orders WHERE Id=2) WHERE Id=1;"));

        // Backup after closing the API is a single-file copy in rollback-journal mode.
        File.Copy(Db("v2"), Db("restored"));
        using (var store = Open("restored")) check(Equal(rich, store.CreateSnapshot()), "stopped-store single-file backup restores every value without legacy JSON");
        using (var store = Open("restored"))
        {
            var staff = JsonSerializer.Serialize(store.Staff);
            store.Reset();
            check(store.Books.Count == 573 && store.Customers.Count == 0 && store.Orders.Count == 0 && store.Rewards.Count == 0 &&
                JsonSerializer.Serialize(store.Staff) == staff, "SQLite reset restores seeds and preserves staff identity and sessions");
            lock (store.SyncRoot) { store.Commit(new BookstoreState { Version = 2, NextBookId = 8000, NextOrderId = 9 }); }
        }
        using (var store = Open("restored")) check(store.Books.Count == 0 && store.Staff.Count == 0 && store.Promotions.Count == 0 && store.NextBookId == 8000,
            "initialized empty database remains empty on restart");

        File.WriteAllText(Legacy("invalid"), "{broken");
        Reject("explicit import rejects invalid legacy JSON instead of reseeding", () => { using var store = Open("invalid", true); });
        check(File.ReadAllText(Legacy("invalid")) == "{broken" && Scalar("invalid", "SELECT count(*) FROM sqlite_master WHERE type='table'") == 0,
            "failed import leaves pristine database and unchanged JSON");
        var invalidShape = JsonSerializer.Serialize(rich, json).Replace("\"nextCustomerId\":100,", "");
        File.WriteAllText(Legacy("shape"), invalidShape);
        Reject("version two JSON missing required compatibility fields fails", () => { using var store = Open("shape", true); });
        var badMoney = JsonSerializer.Deserialize<BookstoreState>(JsonSerializer.Serialize(rich, json), json)!;
        badMoney.Orders[0] = new Order { Id = 1, Date = now, CustomerName = "Test Reader", CustomerEmail = "test@example.com",
            Items = [new OrderItem { BookId = 1, Title = "Test title", Price = 1m, RegularPrice = 1.001m, Quantity = 1 }], Total = 1m };
        File.WriteAllText(Legacy("partial"), JsonSerializer.Serialize(badMoney, json));
        var badMoneyBytes = File.ReadAllBytes(Legacy("partial"));
        Reject("invalid fractional snapshot cents abort an in-progress import", () => { using var store = Open("partial", true); });
        check(Scalar("partial", "SELECT count(*) FROM sqlite_master WHERE type='table'") == 0 && badMoneyBytes.SequenceEqual(File.ReadAllBytes(Legacy("partial"))),
            "partially inserted import rolls back its schema, data and marker while preserving JSON");
        File.WriteAllText(Legacy("partial"), JsonSerializer.Serialize(rich, json));
        using (var store = Open("partial", true)) check(Equal(rich, store.CreateSnapshot()), "corrected source can retry a rolled-back partial import");
        File.WriteAllText(Legacy("precision"), JsonSerializer.Serialize(rich, json).Replace("\"price\":3.25", "\"price\":3.250000000000000000000000000000001"));
        Reject("over-precise legacy numbers cannot round into valid cents", () => { using var store = Open("precision", true); });
        File.Copy(Db("v2"), Db("decimal-precision"));
        Sql("decimal-precision", "UPDATE Books SET SeriesOrderExact='0.123456789012345678901234567800001' WHERE Id=1;");
        Reject("over-precise SQL decimal text is rejected instead of rounded", () => { using var store = Open("decimal-precision"); });
        // Simulate interrupted schema/import DDL: SQLite rolls all work back.
        using (var c = Connect(Db("interrupted")))
        { using var tx = c.BeginTransaction(); using var command = c.CreateCommand(); command.Transaction = tx; command.CommandText = "CREATE TABLE Partial(Id INTEGER); INSERT INTO Partial VALUES(1); PRAGMA user_version=1;"; command.ExecuteNonQuery(); }
        using (var store = Open("interrupted")) check(store.Books.Count == 573, "interrupted initialization rolls back and safely retries");
        File.Copy(Db("v2"), Db("marker")); Sql("marker", "DELETE FROM StoreMetadata;");
        Reject("missing initialization marker is detected", () => { using var store = Open("marker"); });
        File.Copy(Db("v2"), Db("future")); Sql("future", "PRAGMA user_version=999;");
        var futureBytes = File.ReadAllBytes(Db("future"));
        Reject("future database schema is rejected", () => { using var store = Open("future"); });
        check(futureBytes.SequenceEqual(File.ReadAllBytes(Db("future"))), "unsupported database remains byte-for-byte unchanged");
        File.WriteAllText(Db("corrupt"), "This is not SQLite");
        Reject("corrupt SQLite fails clearly", () => { using var store = Open("corrupt"); });
        check(File.ReadAllText(Db("corrupt")) == "This is not SQLite", "corrupt database is not replaced");
        Sql("unknown", "CREATE TABLE Unrelated(Value TEXT);");
        Reject("unrecognized SQLite schema is not overwritten", () => { using var store = Open("unknown"); });

        // Exercise the user's actual snapshot only through a temporary copy.
        var local = Path.Combine(root, "API", "App_Data", "bookstore-state.json");
        if (File.Exists(local))
        {
            var bytes = File.ReadAllBytes(local); var hash = SHA256.HashData(bytes);
            File.WriteAllBytes(Legacy("local-copy"), bytes);
            var expected = JsonSerializer.Deserialize<BookstoreState>(bytes, json)!;
            SavedStateValidation.Validate(expected); StateMigration.Apply(expected, Config("local-copy"), true);
            CatalogMetadataMigration.Apply(expected, System.Text.Encoding.UTF8.GetString(bytes), seed);
            using (var store = Open("local-copy", true)) check(Equal(expected, store.CreateSnapshot()), "copy of existing user snapshot retains every migrated record and value");
            using (var store = Open("local-copy")) check(Equal(expected, store.CreateSnapshot()), "user snapshot copy survives SQLite restart with full fidelity");
            check(hash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(local))), "original user JSON hash is unchanged after copy-only migration test");
        }
    }

    private static SqliteConnection Connect(string path)
    {
        var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, ForeignKeys = true }.ToString());
        c.Open(); return c;
    }
}
