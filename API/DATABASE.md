# SQLite storage

`Microsoft.Data.Sqlite` 10.0.12 supplies the embedded cross-platform engine. The
application keeps the existing single-process store interface and detached snapshots;
SQLite is the durable authority. A complete snapshot is replaced in one transaction,
with foreign keys enabled on every application connection and full synchronous
commits. JSON is used for legacy import and in-memory copying, never as a SQL payload.
This deliberately favors simple correctness over incremental-write performance for
the local coursework dataset. Other processes must not write while the API runs.

Schema migrations are ordered in `SqliteBookstorePersistence.Mapping.cs` and run in
the startup transaction. `PRAGMA user_version` identifies the SQL schema, separately
from the imported model's `StoreState.Version`; `application_id` identifies this app.
`StoreMetadata` records successful initialization, its source and time. Schema,
imported rows, fidelity verification and initialization marker commit together.
Legacy migration requires both `Bookstore:ImportLegacy=true` and an explicit
`Bookstore:LegacySourcePath`. The compatibility reader is isolated in
`LegacyBookstoreImport.cs`. Normal startup seeds missing/pristine SQLite regardless
of legacy JSON, and always preserves initialized SQLite data. After successful load
or initialization, the old `bookstore-state.json` beside the selected database is
archived into `legacy/` without reading its contents or overwriting existing files.
Archival failure leaves JSON untouched, logs a warning and never blocks SQLite.
Deprecated JSON path settings and existing archives do not gate normal startup.
See the README for the optional explicit import command.

An empty/pristine version-zero file can retry initialization; a populated unknown
schema or a versioned database missing its marker is rejected.

| Table | Records and relationships |
| --- | --- |
| `Books` | Catalog identity, revision, exact ISBN, descriptive metadata, price and inventory. ISBN is indexed, not unique: legacy validation permits multiple editions with the same ISBN. |
| `Customers` | Unique normalized email, password hash, session stamp, profile and next card ID. |
| `StaffAccounts` | Unique username (ASCII case-insensitive SQL constraint; application validation also checks Unicode), hash, role, active flag and session stamp. |
| `Orders` | Unique nullable checkout request key, fingerprint, owner ID, date, receipt totals, rewards and saved payment label. |
| `OrderItems` | `(OrderId, BookId)` key, ordered title/price/promotion snapshots. Foreign key to order. |
| `Cancellations` | At most one customer cancellation request per order: `Status` (`Pending`, `Approved` or `Denied`), reason, comments, requested time, the deciding Admin and time (null while pending), and the refund (`RefundSubtotalCents`, `RefundTaxCents`, `RefundTotalCents`) and points (`PointsReversed`, `PointsRestored`) worked out when it was requested. Only `Approved` rows restock and adjust points. Foreign key to order. Schema version 2 replaced the earlier `Refunds` table (its rows became approved whole-order cancellations); version 3 added partial cancellations. |
| `CancellationItems` | Ordered `(OrderId, BookId)` books and copies in a cancellation; every book in full means the whole order. Foreign key to cancellation. |
| `PaymentMethods` | `(CustomerId, Id)` key, ordered demo card summaries; one default per customer. Foreign key to customer. No full card numbers. |
| `Favorites` | Ordered `(CustomerId, BookId)` associations, owned by customer. |
| `Promotions` | Revision, exact percentage, inclusive start/exclusive end, eligibility and active flags. |
| `PromotionBooks` | Ordered `(PromotionId, BookId)` associations, owned by promotion. |
| `RewardEntries` | Unique `(OrderId, Kind)`, customer/order foreign keys, signed points and date. Purchase/reversal kinds remain separate. |
| `StoreState` | Singleton model version and all five next-ID counters; counters are never reconstructed from maximum IDs. |
| `StoreMetadata` | Singleton initialization marker and import source/time. |

Parent deletion cascades to owned child records. Order item book IDs intentionally
have no catalog foreign key: deleted books remain on receipts and cancellations skip their
restocking under the existing policy. Favorites also retain deleted IDs internally;
responses hide them and adding a favorite can prune them. Catalog deletion removes
promotion links in the application and deactivates empty promotions. Imported dangling
promotion links are retained for compatibility. Therefore neither association has a
catalog foreign key. Historical order customer IDs also remain unconstrained because
legacy validation allows missing accounts; reward entries require actual accounts.

All money columns end in `Cents` and contain nonnegative 64-bit integers. Fractional
cents and out-of-range values are rejected, never rounded into valid data. Nullable
historical subtotal/tax fields remain null. Rates, percentages and series ordering
use invariant decimal text (`Exact` suffix), preserving .NET decimal precision without
binary floating point. Use decimal-aware tools for exact calculations on these text
columns. Timestamps use round-trip ISO 8601 with seven fractional second digits and
their offsets. ISBNs, hashes, UUIDs and fingerprints stay text. `Position` preserves
original collection ordering. Existing validation still checks cross-row business
rules before every commit and after loading.

## Read-only demonstrations

Optional tools include DB Browser for SQLite, SQLiteStudio, or a SQLite extension
for your editor. Install one only if desired; it is not needed to run the app.
Open `API/App_Data/bookstore.db` read-only. With the optional SQLite CLI:

```sh
sqlite3 -readonly API/App_Data/bookstore.db
```

These queries do not expose hashes or session identifiers:

```sql
-- Catalog: text ISBN retains leading zeros and X check digits.
SELECT Id, Isbn, Title, Author, PriceCents, Inventory, SeriesName, SeriesOrderExact
FROM Books ORDER BY Id LIMIT 15;

-- A human-readable dollar display; cents remain the authoritative stored amount.
SELECT Id, Title, printf('%d.%02d', PriceCents / 100, PriceCents % 100) AS Price
FROM Books ORDER BY Id LIMIT 15;

-- Historical receipt items survive catalog deletion. Null customer ID means guest.
SELECT o.Id AS OrderId, o.Date, o.CustomerId, i.BookId, i.Title,
       i.Quantity, i.PriceCents AS PaidUnitCents, i.PromotionName,
       o.SubtotalCents, o.TaxCents, o.TotalCents, c.Status AS CancellationStatus
FROM Orders o JOIN OrderItems i ON i.OrderId = o.Id
LEFT JOIN Cancellations c ON c.OrderId = o.Id
ORDER BY o.Id, i.Position;

-- Each customer's cancellation tally (accepted cancellations only).
SELECT o.CustomerId, count(*) AS CancelledOrders
FROM Orders o JOIN Cancellations c ON c.OrderId = o.Id
WHERE c.Status = 'Approved' AND o.CustomerId IS NOT NULL
GROUP BY o.CustomerId;

-- Rewards: signed entries include redemption and reversal history.
SELECT CustomerId, OrderId, Kind, Points, Date
FROM RewardEntries ORDER BY CustomerId, Position;
SELECT CustomerId, SUM(Points) AS Balance
FROM RewardEntries GROUP BY CustomerId;

PRAGMA user_version;
PRAGMA foreign_key_check;
SELECT Source, InitializedAt FROM StoreMetadata;
```

Keep copies private. Stop the API for backup/restore and follow the process in the
root README; copying an active database file alone is not a complete backup strategy.
