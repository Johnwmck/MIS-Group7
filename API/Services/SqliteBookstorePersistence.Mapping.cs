using Microsoft.Data.Sqlite;
using Team7Books.Api.Models;

namespace Team7Books.Api.Services;

internal sealed partial class SqliteBookstorePersistence
{
    // Ordered schema migrations; each runs inside the startup transaction.
    private static readonly string[] Migrations = [
        """
CREATE TABLE Books (
    Position INTEGER NOT NULL CHECK (Position >= 0),
    Id INTEGER NOT NULL,
    Revision TEXT NOT NULL,
    Isbn TEXT NOT NULL,
    Title TEXT NOT NULL,
    Author TEXT NOT NULL,
    Genre TEXT NOT NULL,
    PriceCents INTEGER NOT NULL CHECK (PriceCents >= 0),
    SalePriceCents INTEGER CHECK (SalePriceCents >= 0),
    MemberPriceCents INTEGER CHECK (MemberPriceCents >= 0),
    PromotionName TEXT,
    MemberEligible INTEGER NOT NULL CHECK (MemberEligible IN (0, 1)),
    MemberOfferApplied INTEGER NOT NULL CHECK (MemberOfferApplied IN (0, 1)),
    Inventory INTEGER NOT NULL,
    Status TEXT NOT NULL,
    Image TEXT NOT NULL,
    Description TEXT,
    AuthorBio TEXT,
    ManualStockOverride INTEGER CHECK (ManualStockOverride IN (0, 1)),
    SeriesName TEXT,
    SeriesOrderExact TEXT,
    PRIMARY KEY (Id),
    CHECK (Id > 0),
    CHECK (Inventory >= 0)
) STRICT;
CREATE TABLE Customers (
    Position INTEGER NOT NULL CHECK (Position >= 0),
    Id INTEGER NOT NULL,
    SessionStamp TEXT NOT NULL,
    FirstName TEXT NOT NULL,
    LastName TEXT NOT NULL,
    Email TEXT NOT NULL,
    Phone TEXT,
    PasswordHash TEXT NOT NULL,
    CreatedAt TEXT NOT NULL,
    NextPaymentMethodId INTEGER NOT NULL,
    PRIMARY KEY (Id),
    UNIQUE (Email)
) STRICT;
CREATE TABLE StaffAccounts (
    Position INTEGER NOT NULL CHECK (Position >= 0),
    Id INTEGER NOT NULL,
    Name TEXT NOT NULL,
    Username TEXT NOT NULL,
    PasswordHash TEXT NOT NULL,
    Role TEXT NOT NULL,
    Active INTEGER NOT NULL CHECK (Active IN (0, 1)),
    SessionStamp TEXT NOT NULL,
    PRIMARY KEY (Id),
    UNIQUE (Username COLLATE NOCASE),
    CHECK (Role IN ('Admin', 'Employee'))
) STRICT;
CREATE TABLE Orders (
    Position INTEGER NOT NULL CHECK (Position >= 0),
    Id INTEGER NOT NULL,
    RequestKey TEXT,
    RequestFingerprint TEXT,
    RewardDiscountCents INTEGER NOT NULL CHECK (RewardDiscountCents >= 0),
    PromotionSavingsCents INTEGER NOT NULL CHECK (PromotionSavingsCents >= 0),
    PointsRedeemed INTEGER NOT NULL,
    PointsEarned INTEGER NOT NULL,
    Date TEXT NOT NULL,
    CustomerName TEXT NOT NULL,
    CustomerEmail TEXT NOT NULL,
    TotalCents INTEGER NOT NULL CHECK (TotalCents >= 0),
    SubtotalCents INTEGER CHECK (SubtotalCents >= 0),
    TaxRateExact TEXT,
    TaxCents INTEGER CHECK (TaxCents >= 0),
    CustomerId INTEGER,
    PaymentMethod TEXT,
    PRIMARY KEY (Id),
    UNIQUE (RequestKey)
) STRICT;
CREATE TABLE OrderItems (
    Position INTEGER NOT NULL CHECK (Position >= 0),
    OrderId INTEGER NOT NULL,
    BookId INTEGER NOT NULL,
    RegularPriceCents INTEGER CHECK (RegularPriceCents >= 0),
    PromotionName TEXT,
    Title TEXT NOT NULL,
    PriceCents INTEGER NOT NULL CHECK (PriceCents >= 0),
    Quantity INTEGER NOT NULL,
    PRIMARY KEY (OrderId, BookId),
    FOREIGN KEY (OrderId) REFERENCES Orders(Id) ON DELETE CASCADE,
    CHECK (Quantity > 0)
) STRICT;
CREATE TABLE Refunds (
    Position INTEGER NOT NULL CHECK (Position >= 0),
    OrderId INTEGER NOT NULL,
    Type TEXT NOT NULL,
    Reason TEXT NOT NULL,
    Comments TEXT,
    Date TEXT NOT NULL,
    SubtotalCents INTEGER NOT NULL CHECK (SubtotalCents >= 0),
    TaxCents INTEGER NOT NULL CHECK (TaxCents >= 0),
    TotalCents INTEGER NOT NULL CHECK (TotalCents >= 0),
    PRIMARY KEY (OrderId),
    FOREIGN KEY (OrderId) REFERENCES Orders(Id) ON DELETE CASCADE
) STRICT;
CREATE TABLE PaymentMethods (
    Position INTEGER NOT NULL CHECK (Position >= 0),
    CustomerId INTEGER NOT NULL,
    Id INTEGER NOT NULL,
    Brand TEXT NOT NULL,
    Last4 TEXT NOT NULL,
    ExpMonth INTEGER NOT NULL,
    ExpYear INTEGER NOT NULL,
    NameOnCard TEXT NOT NULL,
    IsDefault INTEGER NOT NULL CHECK (IsDefault IN (0, 1)),
    PRIMARY KEY (CustomerId, Id),
    FOREIGN KEY (CustomerId) REFERENCES Customers(Id) ON DELETE CASCADE
) STRICT;
CREATE TABLE Promotions (
    Position INTEGER NOT NULL CHECK (Position >= 0),
    Id INTEGER NOT NULL,
    Revision TEXT NOT NULL,
    Name TEXT NOT NULL,
    PercentOffExact TEXT NOT NULL,
    StartsAt TEXT NOT NULL,
    EndsAt TEXT NOT NULL,
    Active INTEGER NOT NULL CHECK (Active IN (0, 1)),
    MembersOnly INTEGER NOT NULL CHECK (MembersOnly IN (0, 1)),
    PRIMARY KEY (Id)
) STRICT;
CREATE TABLE RewardEntries (
    Position INTEGER NOT NULL CHECK (Position >= 0),
    CustomerId INTEGER NOT NULL,
    OrderId INTEGER NOT NULL,
    Kind TEXT NOT NULL,
    Points INTEGER NOT NULL,
    Date TEXT NOT NULL,
    PRIMARY KEY (OrderId, Kind),
    FOREIGN KEY (OrderId) REFERENCES Orders(Id) ON DELETE CASCADE,
    FOREIGN KEY (CustomerId) REFERENCES Customers(Id) ON DELETE CASCADE,
    CHECK (Kind IN ('Earn','Redeem','RefundEarn','RefundRedeem'))
) STRICT;
CREATE TABLE Favorites (
    CustomerId INTEGER NOT NULL REFERENCES Customers(Id) ON DELETE CASCADE,
    BookId INTEGER NOT NULL CHECK (BookId > 0),
    Position INTEGER NOT NULL CHECK (Position >= 0),
    PRIMARY KEY (CustomerId, BookId), UNIQUE (CustomerId, Position)
) STRICT;
CREATE TABLE PromotionBooks (
    PromotionId INTEGER NOT NULL REFERENCES Promotions(Id) ON DELETE CASCADE,
    BookId INTEGER NOT NULL CHECK (BookId > 0),
    Position INTEGER NOT NULL CHECK (Position >= 0),
    PRIMARY KEY (PromotionId, BookId), UNIQUE (PromotionId, Position)
) STRICT;
CREATE TABLE StoreState (
    Id INTEGER PRIMARY KEY CHECK (Id = 1),
    Version INTEGER NOT NULL,
    NextBookId INTEGER NOT NULL, NextOrderId INTEGER NOT NULL,
    NextCustomerId INTEGER NOT NULL, NextPromotionId INTEGER NOT NULL,
    NextStaffId INTEGER NOT NULL
) STRICT;
CREATE TABLE StoreMetadata (
    Id INTEGER PRIMARY KEY CHECK (Id = 1),
    Source TEXT NOT NULL CHECK (Source IN ('seed','legacy-json')),
    InitializedAt TEXT NOT NULL
) STRICT;
CREATE INDEX IX_Orders_CustomerId_Date ON Orders(CustomerId, Date);
CREATE INDEX IX_OrderItems_BookId ON OrderItems(BookId);
CREATE INDEX IX_RewardEntries_CustomerId ON RewardEntries(CustomerId, Date);
CREATE INDEX IX_Books_Isbn ON Books(Isbn);
CREATE INDEX IX_Books_Genre ON Books(Genre);
CREATE UNIQUE INDEX IX_PaymentMethods_Default ON PaymentMethods(CustomerId) WHERE IsDefault = 1;
""",
        // 2: returns removed; cancellations are requested by customers and decided
        // by an Admin. Earlier refunds (returns and cancellations) already restocked
        // books and reversed points, so they carry over as approved cancellations.
        """
CREATE TABLE Cancellations (
    Position INTEGER NOT NULL CHECK (Position >= 0),
    OrderId INTEGER NOT NULL,
    Status TEXT NOT NULL CHECK (Status IN ('Pending', 'Approved', 'Denied')),
    Reason TEXT NOT NULL,
    Comments TEXT,
    RequestedAt TEXT NOT NULL,
    DecidedAt TEXT,
    DecidedBy TEXT,
    PRIMARY KEY (OrderId),
    FOREIGN KEY (OrderId) REFERENCES Orders(Id) ON DELETE CASCADE,
    CHECK ((Status = 'Pending') = (DecidedAt IS NULL))
) STRICT;
INSERT INTO Cancellations (Position, OrderId, Status, Reason, Comments, RequestedAt, DecidedAt, DecidedBy)
    SELECT Position, OrderId, 'Approved', Reason, Comments, Date, Date, NULL FROM Refunds;
DROP TABLE Refunds;
""",
        // 3: customers choose which books (and copies) to cancel. Each request
        // saves its books and the refund and points worked out when it was made.
        // Every earlier cancellation covered the whole order.
        """
ALTER TABLE Cancellations ADD COLUMN RefundSubtotalCents INTEGER NOT NULL DEFAULT 0 CHECK (RefundSubtotalCents >= 0);
ALTER TABLE Cancellations ADD COLUMN RefundTaxCents INTEGER NOT NULL DEFAULT 0 CHECK (RefundTaxCents >= 0);
ALTER TABLE Cancellations ADD COLUMN RefundTotalCents INTEGER NOT NULL DEFAULT 0 CHECK (RefundTotalCents >= 0);
ALTER TABLE Cancellations ADD COLUMN PointsReversed INTEGER NOT NULL DEFAULT 0 CHECK (PointsReversed >= 0);
ALTER TABLE Cancellations ADD COLUMN PointsRestored INTEGER NOT NULL DEFAULT 0 CHECK (PointsRestored >= 0);
UPDATE Cancellations SET
    RefundSubtotalCents = (SELECT coalesce(o.SubtotalCents, o.TotalCents) FROM Orders o WHERE o.Id = Cancellations.OrderId),
    RefundTaxCents = (SELECT coalesce(o.TaxCents, 0) FROM Orders o WHERE o.Id = Cancellations.OrderId),
    RefundTotalCents = (SELECT o.TotalCents FROM Orders o WHERE o.Id = Cancellations.OrderId),
    PointsReversed = (SELECT o.PointsEarned FROM Orders o WHERE o.Id = Cancellations.OrderId),
    PointsRestored = (SELECT o.PointsRedeemed FROM Orders o WHERE o.Id = Cancellations.OrderId);
CREATE TABLE CancellationItems (
    OrderId INTEGER NOT NULL REFERENCES Cancellations(OrderId) ON DELETE CASCADE,
    BookId INTEGER NOT NULL,
    Quantity INTEGER NOT NULL CHECK (Quantity > 0),
    Position INTEGER NOT NULL CHECK (Position >= 0),
    PRIMARY KEY (OrderId, BookId), UNIQUE (OrderId, Position)
) STRICT;
INSERT INTO CancellationItems (OrderId, BookId, Quantity, Position)
    SELECT i.OrderId, i.BookId, i.Quantity, i.Position FROM OrderItems i JOIN Cancellations c ON c.OrderId = i.OrderId;
"""
    ];

    private void WriteBook(Book v, int position, SqliteTransaction transaction) =>
        Insert("Books", transaction, ["Position", "Id", "Revision", "Isbn", "Title", "Author", "Genre", "PriceCents", "SalePriceCents", "MemberPriceCents", "PromotionName", "MemberEligible", "MemberOfferApplied", "Inventory", "Status", "Image", "Description", "AuthorBio", "ManualStockOverride", "SeriesName", "SeriesOrderExact"],
            position, v.Id, Token(v.Revision), v.Isbn, v.Title, v.Author, v.Genre, Cents(v.Price, "Price"), Cents(v.SalePrice, "SalePrice"), Cents(v.MemberPrice, "MemberPrice"), v.PromotionName, v.MemberEligible, v.MemberOfferApplied, v.Inventory, v.Status, v.Image, v.Description, v.AuthorBio, v.ManualStockOverride, v.SeriesName, Exact(v.SeriesOrder));

    private static Book ReadBook(SqliteDataReader r) => new()
    {
        Id = Int(r, "Id"),
        Revision = GuidValue(r, "Revision"),
        Isbn = Text(r, "Isbn"),
        Title = Text(r, "Title"),
        Author = Text(r, "Author"),
        Genre = Text(r, "Genre"),
        Price = Money(r, "PriceCents"),
        SalePrice = OptionalMoney(r, "SalePriceCents"),
        MemberPrice = OptionalMoney(r, "MemberPriceCents"),
        PromotionName = OptionalText(r, "PromotionName"),
        MemberEligible = Bool(r, "MemberEligible"),
        MemberOfferApplied = Bool(r, "MemberOfferApplied"),
        Inventory = Int(r, "Inventory"),
        Status = Text(r, "Status"),
        Image = Text(r, "Image"),
        Description = OptionalText(r, "Description")!,
        AuthorBio = OptionalText(r, "AuthorBio")!,
        ManualStockOverride = OptionalBool(r, "ManualStockOverride"),
        SeriesName = OptionalText(r, "SeriesName"),
        SeriesOrder = OptionalDecimal(r, "SeriesOrderExact")
    };

    private void WriteCustomer(Customer v, int position, SqliteTransaction transaction) =>
        Insert("Customers", transaction, ["Position", "Id", "SessionStamp", "FirstName", "LastName", "Email", "Phone", "PasswordHash", "CreatedAt", "NextPaymentMethodId"],
            position, v.Id, Token(v.SessionStamp), v.FirstName, v.LastName, v.Email, v.Phone, v.PasswordHash, Timestamp(v.CreatedAt), v.NextPaymentMethodId);

    private static Customer ReadCustomer(SqliteDataReader r) => new()
    {
        Id = Int(r, "Id"),
        SessionStamp = GuidValue(r, "SessionStamp"),
        FirstName = Text(r, "FirstName"),
        LastName = Text(r, "LastName"),
        Email = Text(r, "Email"),
        Phone = OptionalText(r, "Phone"),
        PasswordHash = Text(r, "PasswordHash"),
        CreatedAt = Date(r, "CreatedAt"),
        NextPaymentMethodId = Int(r, "NextPaymentMethodId")
    };

    private void WriteStaffAccount(StaffAccount v, int position, SqliteTransaction transaction) =>
        Insert("StaffAccounts", transaction, ["Position", "Id", "Name", "Username", "PasswordHash", "Role", "Active", "SessionStamp"],
            position, v.Id, v.Name, v.Username, v.PasswordHash, v.Role, v.Active, Token(v.SessionStamp));

    private static StaffAccount ReadStaffAccount(SqliteDataReader r) => new()
    {
        Id = Int(r, "Id"),
        Name = Text(r, "Name"),
        Username = Text(r, "Username"),
        PasswordHash = Text(r, "PasswordHash"),
        Role = Text(r, "Role"),
        Active = Bool(r, "Active"),
        SessionStamp = GuidValue(r, "SessionStamp")
    };

    private void WriteOrder(Order v, int position, SqliteTransaction transaction) =>
        Insert("Orders", transaction, ["Position", "Id", "RequestKey", "RequestFingerprint", "RewardDiscountCents", "PromotionSavingsCents", "PointsRedeemed", "PointsEarned", "Date", "CustomerName", "CustomerEmail", "TotalCents", "SubtotalCents", "TaxRateExact", "TaxCents", "CustomerId", "PaymentMethod"],
            position, v.Id, Token(v.RequestKey), v.RequestFingerprint, Cents(v.RewardDiscount, "RewardDiscount"), Cents(v.PromotionSavings, "PromotionSavings"), v.PointsRedeemed, v.PointsEarned, Timestamp(v.Date), v.CustomerName, v.CustomerEmail, Cents(v.Total, "Total"), Cents(v.Subtotal, "Subtotal"), Exact(v.TaxRate), Cents(v.Tax, "Tax"), v.CustomerId, v.PaymentMethod);

    private static Order ReadOrder(SqliteDataReader r) => new()
    {
        Id = Int(r, "Id"),
        RequestKey = OptionalGuid(r, "RequestKey"),
        RequestFingerprint = OptionalText(r, "RequestFingerprint"),
        RewardDiscount = Money(r, "RewardDiscountCents"),
        PromotionSavings = Money(r, "PromotionSavingsCents"),
        PointsRedeemed = Int(r, "PointsRedeemed"),
        PointsEarned = Int(r, "PointsEarned"),
        Date = Date(r, "Date"),
        CustomerName = Text(r, "CustomerName"),
        CustomerEmail = Text(r, "CustomerEmail"),
        Total = Money(r, "TotalCents"),
        Subtotal = OptionalMoney(r, "SubtotalCents"),
        TaxRate = OptionalDecimal(r, "TaxRateExact"),
        Tax = OptionalMoney(r, "TaxCents"),
        CustomerId = OptionalInt(r, "CustomerId"),
        PaymentMethod = OptionalText(r, "PaymentMethod")
    };

    private void WriteOrderItem(OrderItem v, int position, SqliteTransaction transaction, int orderId) =>
        Insert("OrderItems", transaction, ["Position", "OrderId", "BookId", "RegularPriceCents", "PromotionName", "Title", "PriceCents", "Quantity"],
            position, orderId, v.BookId, Cents(v.RegularPrice, "RegularPrice"), v.PromotionName, v.Title, Cents(v.Price, "Price"), v.Quantity);

    private static OrderItem ReadOrderItem(SqliteDataReader r) => new()
    {
        BookId = Int(r, "BookId"),
        RegularPrice = OptionalMoney(r, "RegularPriceCents"),
        PromotionName = OptionalText(r, "PromotionName"),
        Title = Text(r, "Title"),
        Price = Money(r, "PriceCents"),
        Quantity = Int(r, "Quantity")
    };

    private void WriteOrderCancellation(OrderCancellation v, int position, SqliteTransaction transaction, int orderId)
    {
        Insert("Cancellations", transaction, ["Position", "OrderId", "Status", "Reason", "Comments", "RequestedAt", "DecidedAt", "DecidedBy",
                "RefundSubtotalCents", "RefundTaxCents", "RefundTotalCents", "PointsReversed", "PointsRestored"],
            position, orderId, v.Status, v.Reason, v.Comments, Timestamp(v.RequestedAt), Timestamp(v.DecidedAt), v.DecidedBy,
            Cents(v.RefundSubtotal, "RefundSubtotal"), Cents(v.RefundTax, "RefundTax"), Cents(v.RefundTotal, "RefundTotal"),
            v.PointsReversed, v.PointsRestored);
        for (var j = 0; j < v.Items.Count; j++)
            Insert("CancellationItems", transaction, ["OrderId", "BookId", "Quantity", "Position"], orderId, v.Items[j].BookId, v.Items[j].Quantity, j);
    }

    private static OrderCancellation ReadOrderCancellation(SqliteDataReader r, IReadOnlyList<CancelledItem> items) => new()
    {
        Status = Text(r, "Status"),
        Reason = Text(r, "Reason"),
        Comments = OptionalText(r, "Comments"),
        RequestedAt = Date(r, "RequestedAt"),
        DecidedAt = OptionalText(r, "DecidedAt") is null ? null : Date(r, "DecidedAt"),
        DecidedBy = OptionalText(r, "DecidedBy"),
        Items = items,
        RefundSubtotal = Money(r, "RefundSubtotalCents"),
        RefundTax = Money(r, "RefundTaxCents"),
        RefundTotal = Money(r, "RefundTotalCents"),
        PointsReversed = Int(r, "PointsReversed"),
        PointsRestored = Int(r, "PointsRestored")
    };

    private void WritePaymentMethod(PaymentMethod v, int position, SqliteTransaction transaction, int customerId) =>
        Insert("PaymentMethods", transaction, ["Position", "CustomerId", "Id", "Brand", "Last4", "ExpMonth", "ExpYear", "NameOnCard", "IsDefault"],
            position, customerId, v.Id, v.Brand, v.Last4, v.ExpMonth, v.ExpYear, v.NameOnCard, v.IsDefault);

    private static PaymentMethod ReadPaymentMethod(SqliteDataReader r) => new()
    {
        Id = Int(r, "Id"),
        Brand = Text(r, "Brand"),
        Last4 = Text(r, "Last4"),
        ExpMonth = Int(r, "ExpMonth"),
        ExpYear = Int(r, "ExpYear"),
        NameOnCard = Text(r, "NameOnCard"),
        IsDefault = Bool(r, "IsDefault")
    };

    private void WritePromotion(Promotion v, int position, SqliteTransaction transaction) =>
        Insert("Promotions", transaction, ["Position", "Id", "Revision", "Name", "PercentOffExact", "StartsAt", "EndsAt", "Active", "MembersOnly"],
            position, v.Id, Token(v.Revision), v.Name, Exact(v.PercentOff), Timestamp(v.StartsAt), Timestamp(v.EndsAt), v.Active, v.MembersOnly);

    private static Promotion ReadPromotion(SqliteDataReader r) => new()
    {
        Id = Int(r, "Id"),
        Revision = GuidValue(r, "Revision"),
        Name = Text(r, "Name"),
        PercentOff = Decimal(r, "PercentOffExact"),
        StartsAt = Date(r, "StartsAt"),
        EndsAt = Date(r, "EndsAt"),
        Active = Bool(r, "Active"),
        MembersOnly = Bool(r, "MembersOnly")
    };

    private void WriteRewardEntry(RewardEntry v, int position, SqliteTransaction transaction) =>
        Insert("RewardEntries", transaction, ["Position", "CustomerId", "OrderId", "Kind", "Points", "Date"],
            position, v.CustomerId, v.OrderId, v.Kind, v.Points, Timestamp(v.Date));

    private static RewardEntry ReadRewardEntry(SqliteDataReader r) => new(Int(r, "CustomerId"), Int(r, "OrderId"), Text(r, "Kind"), Int(r, "Points"), Date(r, "Date"));

    private void Write(BookstoreState state, SqliteTransaction transaction)
    {
        // Children first; historical book/customer identifiers intentionally have
        // no catalog/account FK where the legacy contract permits missing rows.
        Execute("DELETE FROM RewardEntries; DELETE FROM CancellationItems; DELETE FROM Cancellations; DELETE FROM OrderItems; DELETE FROM Orders; " +
            "DELETE FROM Favorites; DELETE FROM PaymentMethods; DELETE FROM Customers; DELETE FROM PromotionBooks; " +
            "DELETE FROM Promotions; DELETE FROM StaffAccounts; DELETE FROM Books; DELETE FROM StoreState;", transaction);
        Insert("StoreState", transaction, ["Id", "Version", "NextBookId", "NextOrderId", "NextCustomerId", "NextPromotionId", "NextStaffId"],
            1, state.Version, state.NextBookId, state.NextOrderId, state.NextCustomerId, state.NextPromotionId, state.NextStaffId);
        for (var i = 0; i < state.Books.Count; i++) WriteBook(state.Books[i], i, transaction);
        for (var i = 0; i < state.Staff.Count; i++) WriteStaffAccount(state.Staff[i], i, transaction);
        for (var i = 0; i < state.Customers.Count; i++)
        {
            var customer = state.Customers[i];
            WriteCustomer(customer, i, transaction);
            for (var j = 0; j < customer.PaymentMethods.Count; j++) WritePaymentMethod(customer.PaymentMethods[j], j, transaction, customer.Id);
            for (var j = 0; j < customer.FavoriteBookIds.Count; j++)
                Insert("Favorites", transaction, ["CustomerId", "BookId", "Position"], customer.Id, customer.FavoriteBookIds[j], j);
        }
        for (var i = 0; i < state.Orders.Count; i++)
        {
            var order = state.Orders[i];
            WriteOrder(order, i, transaction);
            for (var j = 0; j < order.Items.Count; j++) WriteOrderItem(order.Items[j], j, transaction, order.Id);
            if (order.Cancellation is not null) WriteOrderCancellation(order.Cancellation, i, transaction, order.Id);
        }
        for (var i = 0; i < state.Promotions.Count; i++)
        {
            var promotion = state.Promotions[i];
            WritePromotion(promotion, i, transaction);
            for (var j = 0; j < promotion.BookIds.Count; j++)
                Insert("PromotionBooks", transaction, ["PromotionId", "BookId", "Position"], promotion.Id, promotion.BookIds[j], j);
        }
        for (var i = 0; i < state.Rewards.Count; i++) WriteRewardEntry(state.Rewards[i], i, transaction);
    }

    private BookstoreState Read(SqliteTransaction transaction)
    {
        BookstoreState state;
        using (var command = Command("SELECT * FROM StoreState WHERE Id = 1;", transaction))
        using (var reader = command.ExecuteReader())
        {
            if (!reader.Read()) throw new InvalidDataException("Bookstore database state/counters are missing.");
            state = new BookstoreState {
                Version = Int(reader, "Version"), NextBookId = Int(reader, "NextBookId"), NextOrderId = Int(reader, "NextOrderId"),
                NextCustomerId = Int(reader, "NextCustomerId"), NextPromotionId = Int(reader, "NextPromotionId"), NextStaffId = Int(reader, "NextStaffId")
            };
        }
        state.Books = Rows("Books", transaction, ReadBook);
        state.Staff = Rows("StaffAccounts", transaction, ReadStaffAccount);
        state.Customers = Rows("Customers", transaction, ReadCustomer);
        var items = Rows("OrderItems", transaction, r => (OrderId: Int(r, "OrderId"), Item: ReadOrderItem(r))).ToLookup(x => x.OrderId, x => x.Item);
        var cancelledItems = Rows("CancellationItems", transaction, r => (OrderId: Int(r, "OrderId"), Item: new CancelledItem { BookId = Int(r, "BookId"), Quantity = Int(r, "Quantity") }))
            .ToLookup(x => x.OrderId, x => x.Item);
        var cancellations = Rows("Cancellations", transaction, r => (OrderId: Int(r, "OrderId"), Cancellation: ReadOrderCancellation(r, cancelledItems[Int(r, "OrderId")].ToArray())))
            .ToDictionary(x => x.OrderId, x => x.Cancellation);
        state.Orders = Rows("Orders", transaction, r => {
            var order = ReadOrder(r);
            // Items are init-only, so use an explicit copy with the loaded children.
            return CopyOrderWithChildren(order, items[order.Id].ToArray(), cancellations.GetValueOrDefault(order.Id));
        });
        var cards = Rows("PaymentMethods", transaction, r => (CustomerId: Int(r, "CustomerId"), Card: ReadPaymentMethod(r))).ToLookup(x => x.CustomerId, x => x.Card);
        var favorites = Rows("Favorites", transaction, r => (CustomerId: Int(r, "CustomerId"), BookId: Int(r, "BookId"))).ToLookup(x => x.CustomerId, x => x.BookId);
        foreach (var customer in state.Customers) { customer.PaymentMethods = cards[customer.Id].ToList(); customer.FavoriteBookIds = favorites[customer.Id].ToList(); }
        state.Promotions = Rows("Promotions", transaction, ReadPromotion);
        var associations = Rows("PromotionBooks", transaction, r => (PromotionId: Int(r, "PromotionId"), BookId: Int(r, "BookId"))).ToLookup(x => x.PromotionId, x => x.BookId);
        foreach (var promotion in state.Promotions) promotion.BookIds = associations[promotion.Id].ToList();
        state.Rewards = Rows("RewardEntries", transaction, ReadRewardEntry);
        using (var command = Command("PRAGMA foreign_key_check;", transaction))
        using (var reader = command.ExecuteReader())
            if (reader.Read()) throw new InvalidDataException("Bookstore database contains broken relationships. It was not replaced.");
        return state;
    }

    private static Order CopyOrderWithChildren(Order v, IReadOnlyList<OrderItem> items, OrderCancellation? cancellation) => new()
    {
        Id = v.Id,
        RequestKey = v.RequestKey,
        RequestFingerprint = v.RequestFingerprint,
        RewardDiscount = v.RewardDiscount,
        PromotionSavings = v.PromotionSavings,
        PointsRedeemed = v.PointsRedeemed,
        PointsEarned = v.PointsEarned,
        Date = v.Date,
        CustomerName = v.CustomerName,
        CustomerEmail = v.CustomerEmail,
        Total = v.Total,
        Subtotal = v.Subtotal,
        TaxRate = v.TaxRate,
        Tax = v.Tax,
        CustomerId = v.CustomerId,
        PaymentMethod = v.PaymentMethod,
        Items = items, Cancellation = cancellation
    };
}
