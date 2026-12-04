using System.Text.Json;
using Team7Books.Api.Models;

namespace Team7Books.Api.Services;

// What one tool call produced: text for the model, plus book cards and browser
// actions that are carried through to the final reply.
public sealed class ToolOutcome
{
    public bool NeedsOrderNumber { get; init; }
    public string Content { get; init; } = string.Empty;
    public List<AssistantBookCard> Books { get; init; } = new();
    public AssistantAction? Action { get; init; }
    public List<AssistantAction> Actions { get; init; } = new();
    public List<string> Notes { get; init; } = new();
}

// The assistant's tools over the live store. Catalog and order reads happen
// here under the store lock; cart and navigation tools only validate and
// return an action for the browser, which owns both.
public sealed class AssistantTools
{
    private readonly BookstoreStore store;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    private readonly IHttpContextAccessor context;
    public AssistantChatRequest Request { get; set; } = new();
    public SemanticIntent Intent { get; set; } = new();
    public ConversationState Conversation { get; set; } = new();
    public bool AwaitingClarification { get; private set; }
    private System.Security.Claims.ClaimsPrincipal User => context.HttpContext?.User ?? new();
    public AssistantTools(BookstoreStore store, IHttpContextAccessor context) { this.store = store; this.context = context; }
    private bool Member => CustomerSession.Find(User, store.Customers) is not null;

    // --- Tool definitions in OpenAI-compatible function format ---

    public static readonly List<object> Definitions = new()
    {
        Function("store_information", "Get current promotions, member benefits, rewards rules, store policies and the signed-in customer's points balance.", new { type = "object", properties = new { } }),
        Function("get_series", "Get every catalog entry in a named series, in decimal reading order, including unavailable books. Clarify ambiguous series names.", new { type = "object", properties = new { name = new { type = "string" } }, required = new[] { "name" } }),
        Function("add_series", "Prepare the requested collection for the cart in reading order. Unavailable entries are skipped and reported. Ask whether to add duplicates if any entries are already in the cart.", new { type = "object", properties = new { name = new { type = "string" }, include_duplicates = new { type = "boolean" }, quantity = new { type = "integer", description = "Copies of each entry, default 1." } }, required = new[] { "name" } }),
        Function("search_books",
            "Search the bookstore catalog for in-stock books. Use before recommending any title. Returns at most a few matches with id, price, and availability.",
            new
            {
                type = "object",
                properties = new
                {
                    query = new { type = "string", description = "Words from the title, author, series, or topic. Leave empty to browse a genre." },
                    genre = new { type = "string", description = "Optional genre filter such as Fantasy, Mystery, Romance, Science Fiction, Nonfiction." },
                    exclude_author = new { type = "string", description = "Exclude this author for another-author follow-ups." },
                    exclude_ids = new { type = "array", items = new { type = "integer" }, description = "Exclude previously shown book ids." },
                    max_price = new { type = "number", description = "Optional maximum price in US dollars." },
                    limit = new { type = "integer", description = "How many results to return, 1-6. Default 4." }
                }
            }),
        Function("list_genres",
            "List the genres available in the catalog with how many in-stock books each has.",
            new { type = "object", properties = new { } }),
        Function("get_book_details",
            "Get the full description, author bio, series, price, and stock for one book by its id.",
            new
            {
                type = "object",
                properties = new { book_id = new { type = "integer", description = "The book id from search_books." } },
                required = new[] { "book_id" }
            }),
        Function("lookup_order",
            "Read the signed-in customer's own order by number. Identity comes from the authenticated session, never supplied email or customer ID.",
            new
            {
                type = "object",
                properties = new
                {
                    order_id = new { type = "integer", minimum = 1, maximum = int.MaxValue, description = "The explicit existing order number. Ask which order number when absent. Email is not required or used for access." }
                },
                required = new[] { "order_id" }
            }),
        Function("add_to_cart",
            "Add a book to the customer's shopping cart. Give the book id (from search_books or a 'Books shown' note) or the exact title.",
            new
            {
                type = "object",
                properties = new
                {
                    book_id = new { type = "integer", description = "The book id, if known." },
                    title = new { type = "string", description = "The book's title, used when the id is not known." },
                    quantity = new { type = "integer", description = "Copies to add. Default 1." }
                }
            }),
        Function("navigate",
            "Offer the customer a button to open a page of the store.",
            new
            {
                type = "object",
                properties = new
                {
                    page = new { type = "string", @enum = new[] { "home", "catalog", "cart", "checkout", "favorites", "help", "book" }, description = "Which page to open." },
                    book_id = new { type = "integer", description = "Required when page is \"book\"." }
                },
                required = new[] { "page" }
            })
    };

    private static object Function(string name, string description, object parameters) =>
        new { type = "function", function = new { name, description, parameters } };

    public static string KnownToolName(string name) => name is "store_information" or "get_series" or "add_series" or "search_books" or "list_genres" or "get_book_details" or "lookup_order" or "add_to_cart" or "navigate" ? name : "unsupported";

    // --- Dispatch ---

    public ToolOutcome Execute(string name, JsonElement arguments)
    {
        try
        {
            if (arguments.ValueKind != JsonValueKind.Object) return new() { Content = Error("I could not safely interpret that request. Please clarify it.") };
            if (name is "add_to_cart" or "add_series" && (!Intent.CanAdd || Intent.QuantityMode == "total"))
                return new() { Content = Error("I can add copies, but cannot set a final total. Use the Cart quantity control for that.") };
            return name switch
            {
                "store_information" => StoreInformation(),
                "get_series" => SeriesTool(arguments, false),
                "add_series" => SeriesTool(arguments, true),
                "search_books" => SearchTool(arguments),
                "list_genres" => ListGenresTool(),
                "get_book_details" => BookDetailsTool(arguments),
                "lookup_order" => LookupOrderTool(arguments),
                "add_to_cart" => AddToCartTool(arguments),
                "navigate" => NavigateTool(arguments),
                _ => new ToolOutcome { Content = Error("That action is not supported. I can help find books, prepare cart additions, or explain store benefits.") }
            };
        }
        catch (Exception error) when (error is JsonException or FormatException or InvalidOperationException)
        {
            return new ToolOutcome { Content = Error("I could not safely interpret those details. Please clarify the book and whole-number quantity.") };
        }
    }

    private static string Error(string message) => JsonSerializer.Serialize(new { error = message }, JsonOptions);

    // --- Tool implementations ---

    private ToolOutcome SearchTool(JsonElement args)
    {
        var query = GetString(args, "query");
        var genre = Intent.Constraints.Genre ?? (Intent.ClearConstraints.Contains("genre") ? null : GetString(args, "genre"));
        var maxPrice = Intent.Constraints.MaxPrice ?? (Intent.ClearConstraints.Contains("maxPrice") ? null : GetDecimal(args, "max_price"));
        var limit = Math.Clamp(Intent.Count ?? GetInt(args, "limit") ?? 4, 1, 6);

        var excluded = Intent.Kind == "recommend" ? null : GetString(args, "exclude_author");
        var ids = args.TryGetProperty("exclude_ids", out var list) && list.ValueKind == JsonValueKind.Array ?
            list.EnumerateArray().Select(v => v.GetInt32()).ToHashSet() : new HashSet<int>();
        ids.UnionWith(Intent.Constraints.ExcludeIds);
        var books = SearchBooks(query, genre, maxPrice, 1000)
            .Where(b => Intent.Constraints.MaxPriceExclusive != true || maxPrice is null || EffectivePrice(b) < maxPrice)
            .Where(b => (string.IsNullOrWhiteSpace(Intent.Constraints.Author) || b.Author.Contains(Intent.Constraints.Author, StringComparison.OrdinalIgnoreCase)) && !Intent.Constraints.ExcludeAuthors.Any(a => b.Author.Contains(a, StringComparison.OrdinalIgnoreCase)))
            .Where(b => (string.IsNullOrWhiteSpace(excluded) || !b.Author.Contains(excluded, StringComparison.OrdinalIgnoreCase)) && !ids.Contains(b.Id)).Take(limit).ToList();
        if (books.Count == 0)
            return new ToolOutcome { Content = JsonSerializer.Serialize(new { results = Array.Empty<object>(), note = "No in-stock books satisfy these constraints. Ask which constraint the customer wishes to relax." }, JsonOptions) };

        var cards = books.Select(ToCard).ToList();
        var results = books.Select(book => new
        {
            id = book.Id,
            title = book.Title,
            author = book.Author,
            genre = book.Genre,
            price = EffectivePrice(book),
            onSale = book.SalePrice is not null,
            availability = DescribeAvailability(book),
            series = book.SeriesName,
            summary = Truncate(book.Description, 160)
        });
        return new ToolOutcome { Content = JsonSerializer.Serialize(new { results }, JsonOptions), Books = cards };
    }

    private ToolOutcome ListGenresTool()
    {
        List<object> genres;
        lock (store.SyncRoot)
        {
            genres = store.Books
                .Where(IsPurchasable)
                .GroupBy(book => book.Genre)
                .OrderByDescending(group => group.Count())
                .Select(group => (object)new { genre = group.Key, inStockBooks = group.Count() })
                .ToList();
        }
        return new ToolOutcome { Content = JsonSerializer.Serialize(new { genres }, JsonOptions) };
    }

    private ToolOutcome BookDetailsTool(JsonElement args)
    {
        var id = Intent.BookId ?? GetInt(args, "book_id") ?? Conversation.SelectedBookId;
        var book = id is null ? null : FindBook(id.Value);
        if (book is null) return new ToolOutcome { Content = Error("No book with that id is in the catalog.") };

        var details = new
        {
            id = book.Id,
            title = book.Title,
            author = book.Author,
            genre = book.Genre,
            isbn = book.Isbn,
            price = EffectivePrice(book),
            regularPrice = book.Price,
            onSale = book.SalePrice is not null,
            availability = DescribeAvailability(book),
            series = book.SeriesName,
            seriesOrder = book.SeriesOrder,
            description = Truncate(book.Description, 600),
            aboutTheAuthor = Truncate(book.AuthorBio, 300)
        };
        return new ToolOutcome { Content = JsonSerializer.Serialize(details, JsonOptions), Books = new() { ToCard(book) } };
    }

    private ToolOutcome LookupOrderTool(JsonElement args)
    {
        var id = GetInt(args, "order_id");
        Order? order;
        lock (store.SyncRoot)
        {
            var customer = CustomerSession.Find(User, store.Customers);
            if (customer is null) return new() { Content = Error("Sign in to read your own order history. Guest orders cannot be looked up by email.") };
            if (id is null or < 1) return new() { NeedsOrderNumber = true, Content = Error("Which order number would you like me to check? You can find it in My Account.") };
            order = store.Orders.Find(o => o.Id == id && o.CustomerId == customer.Id);
        }
        if (order is null) return new() { Content = Error("Order not found in your account.") };

        return new ToolOutcome {
            Content = JsonSerializer.Serialize(DescribeOrder(order), JsonOptions),
            Actions = [new AssistantAction { Type = "navigate", Url = "account.html", Label = "My Account" }]
        };
    }

    private ToolOutcome AddToCartTool(JsonElement args)
    {
        var id = Intent.BookId ?? GetInt(args, "book_id");
        if (Conversation.RecommendationUnresolved && id.HasValue && !(Intent.ListBack.HasValue && Intent.Position.HasValue && !Intent.PositionUnavailable))
            return new() { Content = Error("The last refinement didn’t produce a new list. Please name the book you want or ask for a new list before choosing by position.") };
        var title = GetString(args, "title");
        var quantity = Intent.Quantity ?? 1;
        var book = id is null ? null : FindBook(id.Value);

        // Small models often lose ids between turns; a title is enough when it is unambiguous.
        if (book is null && !string.IsNullOrWhiteSpace(title))
        {
            var matches = ResolveTitle(title);
            var exact = matches.Where(match => NormalizeTitle(match.Title) == NormalizeTitle(title)).ToList();
            if (exact.Count == 1) book = exact[0];
            else if (matches.Count == 1) book = matches[0];

            else if (matches.Count > 0)
            {
                AwaitingClarification = true; Conversation.Candidates = matches.Select(b => b.Id).ToList();
                return new ToolOutcome
                {
                    Books = matches.Select(ToCard).ToList(),
                    Content = JsonSerializer.Serialize(new
                    {
                        error = "Several books match that title. Which exact title would you like?",
                        candidates = matches.Select(match => new { id = match.Id, title = match.Title, author = match.Author })
                    }, JsonOptions)
                };
            }
        }
        if (book is null)
            return new ToolOutcome { Content = Error("I could not identify that catalog title. Please provide the title, author, or edition.") };

        if (args.TryGetProperty("quantity", out var q) && GetInt(args, "quantity") is null)
            return new() { Content = Error("Quantity must be a whole number.") };
        if (Intent.Kind is ("resolve" or "correct") && Conversation.Candidates.Count > 0 &&
            !Conversation.Candidates.Contains(book.Id) && !ExplicitlyNamed(book.Title))
            return new() { Content = Error("Choose one of the displayed editions, or name the exact catalog title you want.") };
        if (id.HasValue && !string.IsNullOrWhiteSpace(title) && !string.IsNullOrWhiteSpace(Intent.Subject) &&
            ResolveTitle(title) is [var exactTitle] && exactTitle.Id != book.Id)
            return new() { Content = Error("Those references point to different books. Please choose one exact title.") };
        var inCart = Request.Cart.FirstOrDefault(i => i.BookId == book.Id)?.Quantity ?? 0;
        if (Intent.QuantityMode == "maximum") quantity = Math.Min(1000, book.Inventory) - inCart;
        var error = quantity < 1 || quantity > 1000 ? "Quantity must be 1–1000." : GetAddToCartError(book, quantity + inCart);
        if (error != "") return new ToolOutcome { Content = Error(error) };

        return new ToolOutcome
        {
            Content = JsonSerializer.Serialize(new
            {
                prepared = true,
                title = book.Title,
                quantity,
                unitPrice = EffectivePrice(book),
                note = "Prepared only. The browser will validate inventory and confirm whether this was added."
            }, JsonOptions),
            Books = new() { ToCard(book) },
            Action = new AssistantAction { Type = "addToCart", BookId = book.Id, Quantity = quantity, QuantityMode = Intent.QuantityMode, Title = book.Title }
        };
    }

    private ToolOutcome NavigateTool(JsonElement args)
    {
        var page = GetString(args, "page") ?? "";
        var bookId = GetInt(args, "book_id");
        var target = ResolvePage(page, bookId);
        if (target is null) return new ToolOutcome { Content = Error("That page does not exist. Choose home, catalog, cart, checkout, favorites, help, or book with a book_id.") };

        return new ToolOutcome
        {
            Content = JsonSerializer.Serialize(new { offered = true, page = target.Value.Label, note = "A button to open the page is shown to the customer. Tell them to use it." }, JsonOptions),
            Action = new AssistantAction { Type = "navigate", Url = target.Value.Url, Label = target.Value.Label, BookId = bookId }
        };
    }

    private ToolOutcome StoreInformation()
    {
        lock (store.SyncRoot)
        {
            var now = DateTimeOffset.UtcNow;
            var c = CustomerSession.Find(User, store.Customers);
            return new() { Content = JsonSerializer.Serialize(new { member = c is not null,
                balance = c is null ? (long?)null : PricingService.Balance(store.Rewards, c.Id),
                rules = PricingService.RewardsRule, policies = AssistantKnowledge.Faqs,
                promotions = store.Promotions.Where(p => p.Active && now >= p.StartsAt && now < p.EndsAt).Select(p => new { p.Name, p.PercentOff, p.MembersOnly, p.StartsAt, p.EndsAt,
                    eligibleBooks = p.BookIds.Count, sampleBooks = store.Books.Where(b => p.BookIds.Contains(b.Id)).Take(6).Select(b => new { b.Id, b.Title }) }) }, JsonOptions) };
        }
    }

    private ToolOutcome SeriesTool(JsonElement args, bool add)
    {
        var name = add && Intent.Kind == "resolve" && Conversation.Pending is not null
            ? Conversation.PendingSeriesName ?? GetString(args, "name")
            : GetString(args, "name");
        List<Book> books;
        lock (store.SyncRoot)
        {
            var availableNames = store.Books.Select(b => b.SeriesName).OfType<string>()
                .Where(n => !string.IsNullOrWhiteSpace(n)).Distinct().ToList();
            var key = NormalizeTitle(name ?? "");
            var names = availableNames.Where(n => NormalizeTitle(n) == key).ToList();
            if (names.Count == 0 && key.Length >= 4)
                names = availableNames.Where(n => NormalizeTitle(n).Contains(key) || key.Contains(NormalizeTitle(n))).ToList();
            if (names.Count == 0)
            {
                var subject = NormalizeTitle(Intent.Subject);
                names = availableNames.Where(n => NormalizeTitle(n).Length >= 4 && subject.Contains(NormalizeTitle(n))).ToList();
            }
            if (names.Count != 1) return new() { Content = JsonSerializer.Serialize(new { error = "Clarify the series name.", candidates = names }, JsonOptions) };
            Conversation.Focus = names[0];
            books = store.Books.Where(b => b.SeriesName == names[0]).OrderBy(b => b.SeriesOrder ?? decimal.MaxValue).ThenBy(b => b.Id).Select(Copy).ToList();
        }
        var cards = books.Select(ToCard).ToList();
        // Reading a series is independent of the browser cart and requested quantities.
        if (!add)
        {
            Conversation.LastDisplayedSeriesName = Conversation.Focus;
            return new() { Books = cards, Content = JsonSerializer.Serialize(new {
            entries = books.Select(b => new { b.Id, b.Title, b.SeriesOrder, price = EffectivePrice(b), availability = DescribeAvailability(b) }),
            note = "Catalog reading order uses numeric seriesOrder; publication order is not available."
            }, JsonOptions) };
        }
        var duplicates = books.Where(b => Request.Cart.Any(i => i.BookId == b.Id)).ToList();
        // Duplicate policy comes from the validated interpretation of this customer turn.
        bool? include = Intent.Duplicates == "include" ? true : Intent.Duplicates == "missing" ? false : null;
        if (add && duplicates.Count > 0 && include is null)
        {
            AwaitingClarification = true;
            Conversation.PendingSeriesName = Conversation.Focus;
            return new() { Books = cards, Content = JsonSerializer.Serialize(new { error = "Some of these books are already in your cart. Would you like extra copies, or only the missing entries?", alreadyInCart = duplicates.Select(b => b.Title) }, JsonOptions) };
        }
        var quantity = Intent.Quantity ?? 1;
        if (quantity < 1 || quantity > 1000 || (args.TryGetProperty("quantity", out _) && GetInt(args, "quantity") is null)) return new() { Content = Error("Use a whole-number quantity of 1–1000.") };
        var actions = new List<AssistantAction>();
        var skipped = new List<string>();
        foreach (var b in books)
        {
            var old = Request.Cart.FirstOrDefault(i => i.BookId == b.Id)?.Quantity ?? 0;
            if (add && old > 0 && include == false) { skipped.Add(b.Title + ": already in cart"); continue; }
            var copies = Intent.QuantityMode == "maximum" ? Math.Min(1000, b.Inventory) - old : quantity;
            var error = copies < 1 ? "No additional copies are available." : GetAddToCartError(b, old + copies);
            if (error != "") { skipped.Add(b.Title + ": " + error); continue; }
            if (add) actions.Add(new() { Type = "addToCart", BookId = b.Id, Quantity = copies, QuantityMode = Intent.QuantityMode, Title = b.Title });
        }
        return new() { Books = cards, Actions = actions, Notes = skipped, Content = JsonSerializer.Serialize(new {
            entries = books.Select(b => new { b.Id, b.Title, b.SeriesOrder, price = EffectivePrice(b), availability = DescribeAvailability(b) }),
            skipped, prepared = actions.Count, note = "Catalog reading order uses numeric seriesOrder. Publication order is not available. Only catalog entries are included. Browser confirmation is required for additions." }, JsonOptions) };
    }

    private bool ExplicitlyNamed(string title)
    {
        var name = NormalizeTitle(title);
        return name.Length >= 8 &&
            NormalizeTitle(Request.Messages.LastOrDefault()?.Content ?? "").Contains(name, StringComparison.Ordinal);
    }

    public static string NormalizeTitle(string value) => new(value.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
    private List<Book> ResolveTitle(string title)
    {
        var key = NormalizeTitle(title);
        if (key.Length < 2) return new();
        lock (store.SyncRoot) {
            var exact = store.Books.Where(b => NormalizeTitle(b.Title) == key).ToList();
            if (exact.Count > 0) return exact.Select(Copy).ToList();
            // Product resolution uses titles only, never topic/description hits.
            var ranked = store.Books.Select(b => (Book:b, Name:NormalizeTitle(b.Title))).ToList();
            var words = System.Text.RegularExpressions.Regex.Matches(title.ToLowerInvariant(), @"[\p{L}\p{N}]+")
                .Select(m => m.Value).Where(w => w is not ("the" or "a" or "an")).ToList();
            var prefix = ranked.Where(b => b.Name.Contains(key) || (words.Count > 0 && words.All(w => b.Name.Contains(w)))).Select(b => b.Book).Take(6).ToList();
            if (prefix.Count > 0) return prefix.Select(Copy).ToList();
            return ranked.Where(b => EditDistance(key, b.Name) <= Math.Max(1, key.Length / 12)).Take(6).Select(b => Copy(b.Book)).ToList();
        }
    }
    private static int EditDistance(string a, string b) {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i=1; i<=a.Length; i++) { var previous=row[0]; row[0]=i;
            for (var j=1; j<=b.Length; j++) { var old=row[j]; row[j]=Math.Min(Math.Min(row[j]+1,row[j-1]+1),previous+(a[i-1]==b[j-1]?0:1)); previous=old; }
        } return row[b.Length];
    }

    // --- Shared catalog/order helpers ---

    public static bool IsPurchasable(Book book) =>
        book.Status == "Active" && book.ManualStockOverride != true && book.Inventory > 0;

    public static decimal EffectivePrice(Book book) => book.SalePrice ?? book.Price;

    public static string DescribeAvailability(Book book)
    {
        if (book.Status != "Active") return "Unavailable";
        if (book.ManualStockOverride == true || book.Inventory <= 0) return "Out of stock";
        if (book.Inventory <= 5) return "Only " + book.Inventory + " left";
        return "In stock";
    }

    public static AssistantBookCard ToCard(Book book) =>
        new(book.Id, book.Title, book.Author, book.Genre, book.Price, book.SalePrice, DescribeAvailability(book), book.Image, book.MemberPrice, book.MemberEligible, book.MemberOfferApplied, book.SeriesOrder);

    public static string GetAddToCartError(Book book, int quantity)
    {
        if (!IsPurchasable(book)) return $"{book.Title} is currently unavailable.";
        if (quantity < 1) return "The quantity must be at least 1.";
        if (quantity > 1000) return "The cart limit is 1000 copies per book.";
        if (quantity > book.Inventory) return $"Only {book.Inventory} copies of {book.Title} are in stock.";
        return "";
    }

    public Book? FindBook(int id)
    {
        lock (store.SyncRoot)
        {
            var book = store.Books.Find(book => book.Id == id);
            return book is null ? null : Copy(book);
        }
    }

    public static object DescribeOrder(Order order) => new
    {
        orderNumber = order.Id,
        placed = order.Date.ToString("MMMM d, yyyy", System.Globalization.CultureInfo.InvariantCulture),
        // No fabricated fulfillment state.
        status = DescribeOrderStatus(order),
        customerName = order.CustomerName,
        items = order.Items.Select(item => new { item.Title, item.Quantity, item.Price }),
        subtotal = order.Subtotal ?? order.Total,
        tax = order.Tax ?? 0,
        total = order.Total
    };

    public static string DescribeOrderStatus(Order order)
    {
        static string Day(DateTimeOffset date) => date.ToString("MMMM d, yyyy", System.Globalization.CultureInfo.InvariantCulture);
        static string Dollars(decimal amount) => "$" + amount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        if (order.Cancellation is not { } cancellation) return "Completed demo purchase; no shipping or payment processing.";

        var whole = OrderCancellationPolicy.IsWholeOrder(order, cancellation.Items);
        var books = string.Join(", ", cancellation.Items.Select(item =>
            $"{item.Quantity} × {order.Items.FirstOrDefault(line => line.BookId == item.BookId)?.Title ?? "book"}"));
        return cancellation switch
        {
            { Status: OrderCancellationPolicy.Approved, DecidedAt: { } decided } => whole
                ? $"Cancelled on {Day(decided)}; {Dollars(cancellation.RefundTotal)} recorded as a demo refund."
                : $"Partially cancelled on {Day(decided)} ({books}); {Dollars(cancellation.RefundTotal)} recorded as a demo refund. The other books remain a completed demo purchase.",
            { Status: OrderCancellationPolicy.Pending } =>
                $"Completed demo purchase; cancellation of {(whole ? "the whole order" : books)} requested on {Day(cancellation.RequestedAt)} and waiting for administrator review.",
            { Status: OrderCancellationPolicy.Denied, DecidedAt: { } decided } =>
                $"Completed demo purchase; the cancellation request was denied on {Day(decided)}.",
            _ => "Completed demo purchase; no shipping or payment processing."
        };
    }

    // Case-insensitive word matching with a simple score: title and author hits
    // outrank genre, series, and description hits.
    public List<Book> SearchBooks(string? query, string? genre, decimal? maxPrice, int limit)
    {
        var genreFilter = NormalizeGenre((genre ?? "").Trim());

        List<Book> candidates;
        lock (store.SyncRoot)
        {
            candidates = store.Books.Where(IsPurchasable).Select(Copy).ToList();
        }

        // Resolve the requested genre against the catalog's real genres. An exact name wins
        // ("Science Fiction" must not also pull in "Fiction"); a partial name like "Fiction"
        // keeps every genre containing it; a genre we don't have ("Dystopian") becomes search words.
        var catalogGenres = candidates.Select(book => book.Genre).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var allowedGenres = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (genreFilter != "")
        {
            var exact = catalogGenres.FirstOrDefault(name => name.Equals(genreFilter, StringComparison.OrdinalIgnoreCase));
            if (exact is not null) allowedGenres.Add(exact);
            else allowedGenres.UnionWith(catalogGenres.Where(name => name.Contains(genreFilter, StringComparison.OrdinalIgnoreCase)));
            if (allowedGenres.Count == 0)
            {
                query = $"{query} {genreFilter.Replace('-', ' ')}".Trim();
                genreFilter = "";
            }
        }

        // "best sci-fi books" should browse Science Fiction, not keyword-match "sci" and "fi"
        // against every description. Pull a genre named in the query out into the filter.
        if (genreFilter == "" && !string.IsNullOrWhiteSpace(query))
        {
            var detected = DetectGenre(query, candidates.Select(book => book.Genre).Distinct());
            if (detected is not null)
            {
                genreFilter = detected.Value.Genre;
                allowedGenres.Add(detected.Value.Genre);
                query = query.Remove(detected.Value.Index, detected.Value.Length);
            }
        }
        var words = Tokenize(query);

        var scored = new List<(Book book, int score)>();
        foreach (var book in candidates)
        {
            if (maxPrice is not null && EffectivePrice(book) > maxPrice.Value) continue;
            if (allowedGenres.Count > 0 && !allowedGenres.Contains(book.Genre)) continue;

            var score = 0;
            if (words.Count == 0)
            {
                score = 1;
            }
            else
            {
                foreach (var word in words)
                {
                    if (book.Title.Contains(word, StringComparison.OrdinalIgnoreCase)) score += 5;
                    if (book.Author.Contains(word, StringComparison.OrdinalIgnoreCase)) score += 4;
                    if ((book.SeriesName ?? "").Contains(word, StringComparison.OrdinalIgnoreCase)) score += 3;
                    if (book.Genre.Contains(word, StringComparison.OrdinalIgnoreCase)) score += 2;
                    if (book.Description.Contains(word, StringComparison.OrdinalIgnoreCase)) score += 1;
                }
                if (score == 0) continue;
                // Whole-phrase title match beats scattered word hits.
                if (book.Title.Contains(query!.Trim(), StringComparison.OrdinalIgnoreCase)) score += 6;
            }
            scored.Add((book, score));
        }

        return scored
            .OrderByDescending(entry => entry.score)
            .ThenBy(entry => entry.book.Title)
            .Take(limit)
            .Select(entry => entry.book)
            .ToList();
    }

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "the", "and", "or", "of", "for", "to", "in", "on", "by", "with", "about", "book", "books",
        "novel", "novels", "some", "any", "good", "great", "best", "me", "i", "want", "like", "find", "search",
        "recommend", "recommendation", "recommendations", "suggest", "looking", "please", "can", "you", "do",
        "have", "is", "are", "there", "my", "your", "under", "less", "than", "cheap", "something", "new", "read",
        "all", "top", "popular", "similar", "what", "else", "would", "next", "enjoy", "everyone", "should", "must"
    };

    // Everyday names for catalog genres; the catalog's own genre names are matched too.
    private static readonly Dictionary<string, string> GenreAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["sci-fi"] = "Science Fiction", ["scifi"] = "Science Fiction", ["sci fi"] = "Science Fiction",
        ["ya"] = "Young Adult", ["teen"] = "Young Adult",
        ["kids"] = "Children's", ["children"] = "Children's", ["childrens"] = "Children's",
        ["biography"] = "Memoir & Biography", ["memoir"] = "Memoir & Biography", ["biographies"] = "Memoir & Biography",
        ["classic"] = "Classics", ["mysteries"] = "Mystery", ["thrillers"] = "Thriller",
        ["self-help"] = "Psychology & Self-Help", ["self help"] = "Psychology & Self-Help",
        ["funny"] = "Humor", ["scary"] = "Horror"
    };

    private static string NormalizeGenre(string genre) =>
        GenreAliases.TryGetValue(genre, out var mapped) ? mapped : genre;

    // Finds a genre (or alias) written as whole words in the query; longest match wins.
    private static (string Genre, int Index, int Length)? DetectGenre(string query, IEnumerable<string> genres)
    {
        var names = genres.Select(genre => (Phrase: genre, Genre: genre))
            .Concat(GenreAliases.Select(alias => (Phrase: alias.Key, Genre: alias.Value)))
            .OrderByDescending(entry => entry.Phrase.Length);
        foreach (var (phrase, genre) in names)
        {
            var match = System.Text.RegularExpressions.Regex.Match(query, @"(?<![\w-])" + System.Text.RegularExpressions.Regex.Escape(phrase) + @"(?![\w-])", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (match.Success) return (genre, match.Index, match.Length);
        }
        return null;
    }

    public static List<string> Tokenize(string? text) =>
        (text ?? "")
            .Split(new[] { ' ', ',', '.', '?', '!', '"', '\'', ':', ';', '(', ')' }, StringSplitOptions.RemoveEmptyEntries)
            .Where(word => word.Length > 1 && !StopWords.Contains(word))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    public (string Url, string Label)? ResolvePage(string page, int? bookId)
    {
        switch (page.Trim().ToLowerInvariant())
        {
            case "account": return ("account.html", "My Account");
            case "home": case "index": return ("index.html", "Home");
            case "catalog": case "browse": case "shop": return ("catalog.html", "Catalog");
            case "cart": return ("cart.html", "Cart");
            case "checkout": return ("cart.html", "Cart & Checkout");  // checkout needs a reviewed cart first
            case "favorites": case "favourites": return ("favorites.html", "Favorites");
            case "help": case "faq": case "support": return ("help.html", "Help & Support");
            case "book":
                var book = bookId is null ? null : FindBook(bookId.Value);
                return book is null ? null : ("book.html?id=" + book.Id, book.Title);
            default: return null;
        }
    }

    private Book Copy(Book book) => PricingService.View(book, store.Promotions, Member, DateTimeOffset.UtcNow);

    private static string Truncate(string text, int max)
    {
        text = (text ?? "").Trim();
        return text.Length <= max ? text : text[..max].TrimEnd() + "…";
    }

    // --- Lenient argument readers: small models send numbers as strings and vice versa ---

    private static string? GetString(JsonElement args, string name)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var value)) return null;
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.Null => null,
            _ => value.GetRawText()
        };
    }

    private static int? GetInt(JsonElement args, string name)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)) return number;


        return null;
    }

    private static decimal? GetDecimal(JsonElement args, string name)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number)) return number;
        if (value.ValueKind == JsonValueKind.String && decimal.TryParse(value.GetString()?.TrimStart('$'), out var parsed)) return parsed;
        return null;
    }
}
