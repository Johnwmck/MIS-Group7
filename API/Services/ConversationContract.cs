using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.DataProtection;
using Team7Books.Api.Models;
namespace Team7Books.Api.Services;

// The model interprets language; this contract limits what that interpretation can authorize.
// The protected continuation is bound to the authenticated session and expires. Transcript
// prose (including previous assistant claims) never creates a pending cart request.
public sealed class ConversationState
{
    public string Owner { get; set; } = "";
    public DateTimeOffset Expires { get; set; }
    public string? LastDisplayedSeriesName { get; set; }
    public bool CartInstructionsJustShown { get; set; }
    // Defaults keep protected continuations issued before order lookup compatible.
    public bool AwaitingOrderNumber { get; set; }
    public string? PendingSeriesName { get; set; }
    public SemanticIntent? Pending { get; set; }
    public List<AssistantAction> DeferredActions { get; set; } = new();
    public List<int> Candidates { get; set; } = new();
    public List<AssistantBookCard> Displayed { get; set; } = new();
    public List<List<AssistantBookCard>> EarlierLists { get; set; } = new();
    public bool RecommendationUnresolved { get; set; }
    public AssistantBookCard? FirstRecommendation { get; set; }
    public int? RecommendationCount { get; set; }
    public int? SelectedBookId { get; set; }
    public string? Focus { get; set; }
    public RecommendationConstraints Constraints { get; set; } = new();

    public void ClearPendingCart()
    {
        Pending = null;
        PendingSeriesName = null;
        Candidates.Clear();
        DeferredActions.Clear();
    }
}
public sealed class RecommendationConstraints
{
    public string? Genre { get; set; }
    public string? Author { get; set; }
    public decimal? MaxPrice { get; set; }
    public bool? MaxPriceExclusive { get; set; }
    public List<string> ExcludeAuthors { get; set; } = new();
    public List<int> ExcludeIds { get; set; } = new();
}
public sealed class SemanticIntent
{
    public bool ExcludeFirstRecommendedAuthor { get; set; }
    public int? Count { get; set; }
    public int? ListBack { get; set; }
    [JsonIgnore] public int ReferenceListSize { get; private set; }
    [JsonIgnore] public bool PositionUnavailable { get; private set; }
    public List<string> ClearConstraints { get; set; } = new();
    public int? Position { get; set; }
    public int? BookId { get; set; }
    public int? OrderId { get; set; }
    public string Kind { get; set; } = "";
    public string Subject { get; set; } = "";
    public string QuantityMode { get; set; } = "increment";
    public int? Quantity { get; set; }
    public string Duplicates { get; set; } = "ask";
    public RecommendationConstraints Constraints { get; set; } = new();
    public static readonly string[] InformationTopics = { "description", "author", "price", "availability", "series", "cart_help", "returns", "payment", "tax_rewards", "membership", "favorites", "promotions", "balance", "order_status" };
    // Optional for older clients/continuations. Empty routing requests clarification.
    public List<string> Topics { get; set; } = new();
    public bool CanAdd => Topics.Count == 0 && Kind is ("cart_add" or "cart_maximum" or "cart_total" or "resolve" or "correct");
    public static SemanticIntent Parse(string json, ConversationState state)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object ||
            !document.RootElement.TryGetProperty("kind", out _)) throw new JsonException();
        var intent = JsonSerializer.Deserialize<SemanticIntent>(json, new JsonSerializerOptions {
            PropertyNameCaseInsensitive = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        }) ?? throw new JsonException();
        if (intent.Topics is null || intent.Topics.Count > 4 || intent.Topics.Distinct().Count() != intent.Topics.Count || intent.Topics.Any(t => !InformationTopics.Contains(t))) throw new JsonException();
        if (intent.Kind is not ("cart_add" or "cart_maximum" or "cart_total" or "resolve" or "correct" or "cancel" or "recommend" or "question" or "unrelated" or "acknowledge" or "clarify_quantity" or "unsupported_checkout" or "order_lookup") ||
            intent.QuantityMode is not ("increment" or "total" or "maximum") || intent.Duplicates is not ("ask" or "include" or "missing") ||
            intent.ListBack is < 1 or > 2 || intent.ClearConstraints is null ||
            intent.ClearConstraints.Count > 3 || intent.ClearConstraints.Any(c => c is not ("genre" or "author" or "maxPrice")) ||
            intent.Count is < 1 or > 6 || intent.Position is < 1 or > 100 || intent.BookId is < 1 || intent.OrderId is < 1 || intent.Subject is null || intent.Subject.Length > 1000 ||
            intent.Constraints is null || intent.Constraints.MaxPrice is < 0 or > 1000000 ||
            intent.Constraints.ExcludeIds is null || intent.Constraints.ExcludeAuthors is null ||
            intent.Constraints.ExcludeIds.Count > 100 || intent.Constraints.ExcludeAuthors.Count > 20 ||
            intent.Constraints.ExcludeIds.Any(id => id < 1) ||
            intent.Constraints.ExcludeAuthors.Any(a => string.IsNullOrWhiteSpace(a) || a.Length > 200)) throw new JsonException();
        // An existing-order read must never inherit a cart quantity or selection.
        if (intent.Kind == "order_lookup" || intent.Topics.Contains("order_status") || intent.OrderId.HasValue)
        {
            intent.Kind = "order_lookup";
            intent.Topics = ["order_status"];
            intent.BookId = null;
            intent.Position = null;
            intent.ListBack = null;
            intent.Quantity = null;
            intent.QuantityMode = "increment";
            return intent;
        }
        if (intent.Kind is ("cart_add" or "cart_total" or "cart_maximum" or "resolve" or "correct") &&
            intent.Quantity is < 1 or > 1000)
        {
            intent.Kind = "clarify_quantity";
            intent.Quantity = null;
        }
        // A maximum is a distinct request. A stray mode on a normal add cannot
        // turn one copy into every copy on the shelf.
        if (intent.Kind == "cart_add" && intent.QuantityMode == "maximum") intent.QuantityMode = "increment";
        if (intent.Kind == "cart_maximum") intent.QuantityMode = "maximum";
        if (intent.Kind == "cart_total") intent.QuantityMode = "total";
        if (intent.Kind is "resolve" or "correct")
        {
            if (state.Pending is null)
            {
                intent.Kind = intent.Kind == "correct" && state.FirstRecommendation is not null &&
                    (intent.Count is not null || document.RootElement.TryGetProperty("constraints", out var changes) && changes.EnumerateObject().Any())
                    ? "recommend" : "question";
            }
            else
            {
                intent.Quantity ??= state.Pending.Quantity;
                if (intent.Kind == "resolve") intent.QuantityMode = state.Pending.QuantityMode;
                if (intent.Position.HasValue) intent.ListBack ??= state.Pending.ListBack;
                if (intent.Duplicates == "ask") intent.Duplicates = state.Pending.Duplicates;
            }
        }
        if (intent.Position is int position)
        {
            var list = intent.ListBack is int back
                ? state.EarlierLists.ElementAtOrDefault(back - 1) ?? []
                : state.Displayed;
            intent.ReferenceListSize = list.Count;
            intent.PositionUnavailable = position > list.Count;
            intent.BookId = intent.PositionUnavailable ? null : list[position - 1].Id;
        }
        if (intent.Kind == "recommend") {
            var patch = document.RootElement.TryGetProperty("constraints", out var constraints) ? constraints : default;
            bool Has(string name) => patch.ValueKind == JsonValueKind.Object && patch.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null;
            if (!Has("genre")) intent.Constraints.Genre = state.Constraints.Genre;
            if (!Has("author")) intent.Constraints.Author = state.Constraints.Author;
            if (!Has("maxPrice"))
            {
                intent.Constraints.MaxPrice = state.Constraints.MaxPrice;
                if (!Has("maxPriceExclusive")) intent.Constraints.MaxPriceExclusive = state.Constraints.MaxPriceExclusive;
            }
            if (intent.ClearConstraints.Contains("genre")) intent.Constraints.Genre = null;
            if (intent.ClearConstraints.Contains("author")) intent.Constraints.Author = null;
            if (intent.ClearConstraints.Contains("maxPrice")) intent.Constraints.MaxPrice = null;
            if (!Has("excludeAuthors")) intent.Constraints.ExcludeAuthors = state.Constraints.ExcludeAuthors;
            if (!Has("excludeIds")) intent.Constraints.ExcludeIds = state.Constraints.ExcludeIds;
            if (intent.ExcludeFirstRecommendedAuthor && state.FirstRecommendation is { } first &&
                !intent.Constraints.ExcludeAuthors.Contains(first.Author, StringComparer.OrdinalIgnoreCase))
                intent.Constraints.ExcludeAuthors = [.. intent.Constraints.ExcludeAuthors, first.Author];
            // MIS sometimes uses the cart quantity slot for the initial result count.
            // Once a count is established, a budget or author change cannot reset it.
            intent.Count ??= state.RecommendationCount ?? (intent.Quantity is >= 1 and <= 6 ? intent.Quantity : null);
        }
        intent.Quantity ??= 1;
        return intent;
    }
}
public sealed class ConversationContract(IDataProtectionProvider protection, IHttpContextAccessor accessor)
{
    private readonly IDataProtector protector = protection.CreateProtector("Team7Books.Assistant.Continuation.v1");
    private string Owner => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("|",
        accessor.HttpContext!.User.Claims.OrderBy(c => c.Type).Select(c => c.Type + "=" + c.Value)))));
    public ConversationState Read(string? token)
    {
        if (string.IsNullOrEmpty(token)) return new() { Owner = Owner };
        try {
            var state = JsonSerializer.Deserialize<ConversationState>(protector.Unprotect(token));
            if (state is null || state.Owner != Owner || state.Expires < DateTimeOffset.UtcNow) throw new JsonException();
            return state;
        } catch (Exception e) when (e is CryptographicException or JsonException) {
            throw new ModelFailure("conversation_expired", "This conversation context expired. Clear the conversation and request the books again.", 409);
        }
    }
    public string Write(ConversationState state) { state.Owner = Owner; state.Expires = DateTimeOffset.UtcNow.AddHours(2); return protector.Protect(JsonSerializer.Serialize(state)); }
    public static readonly List<object> Definition = new() { new { type="function", function=new {
        name="interpret_request", description="Interpret the latest CUSTOMER message semantically in context. Reading an EXISTING purchase (status of my order, show my order, order number and email) uses kind order_lookup and topic order_status, NOT payment policy or checkout. Use orderId only for the explicitly supplied positive order number, otherwise null and ask for it. If protected AwaitingOrderNumber is true, Order 12, number 12, #12, or a bare 12 resolves that read-only clarification with orderId=12, never bookId, position or quantity. Email is unnecessary and never proves ownership. A request to place/buy/pay for a new order uses unsupported_checkout, not order_lookup. Put this series in order uses question with series, not order_lookup. Must be the only call. Do not use assistant prose as permission. Resolve/correct only a protected pending action. A bare selection with no pending cart request is informational. An ordinal correction after an out-of-range add is resolve or correct, with the corrected position. Use acknowledge only for a standalone thanks or vague agreement. Interpret the entire message, giving explicit instructions priority over polite opening or closing words. Resolve only a concrete answer to that clarification. Questions and hypothetical discussion are not cart instructions. Hypothetical and how-to cart questions use question with cart_help. Give the intended book or collection in subject. Use series as a second topic only for a collection. A request to leave the cart alone or stop uses cancel, even when there is no pending action. Showing a series uses question with series. New unrelated requests supersede pending actions. Preserve quantity through title-only clarification. Use cart_add only when the customer explicitly asks to put something in the cart, including a collection or a request with no count. Requests to execute a purchase, payment or checkout use unsupported_checkout. A purchase request cannot authorize a substitute cart addition, even if it names a book. A question about checkout remains read-only. Use clarify_quantity for fractional, negative, zero, huge, missing when required, or mutually contradictory quantities. Do not choose between alternatives. Use cart_total only when the customer explicitly asks to set the final cart count. Use cart_maximum only for an explicit request for all additional stock. Order may mean reading sequence, not purchase. For recommendations carry constraints forward, adjusting only what the user changes.",
        parameters=new { type="object", additionalProperties=false, properties=new {
            kind=new { type="string", @enum=new[]{"cart_add","cart_maximum","cart_total","resolve","correct","cancel","recommend","question","unrelated","acknowledge","clarify_quantity","unsupported_checkout","order_lookup"}},
            excludeFirstRecommendedAuthor=new {type="boolean", description="True when requesting a different author from the first recommendation in this conversation."},
            count=new {type="integer", minimum=1, maximum=6, description="Requested recommendation count; omit if unchanged."},
            clearConstraints=new {type="array", maxItems=3, items=new {type="string", @enum=new[]{"genre","author","maxPrice"}}, description="Explicitly removed filters only. If any genre is fine, clear genre. If replacing a budget with a new budget, set maxPrice and do not clear it."},
            listBack=new {type="integer",minimum=1,maximum=2,description="Use only for an explicitly identified earlier list, 1 for the list before the latest, 2 for the one before that."},
            position=new {type="integer", minimum=1, description="One-based position in the latest displayed list when the customer refers to a result by position."},
            bookId=new {type="integer", minimum=1, description="Known selected catalog ID; omit if unknown."},
            orderId=new {type=new[]{"integer","null"}, minimum=1, maximum=int.MaxValue, description="Explicit existing order number in the customer's latest message, never a book ID, email, position or quantity. Omit/null when not supplied; never guess from earlier orders. When AwaitingOrderNumber is true, Order 12, #12, or a bare 12 answers that read-only clarification."},
            topics=new {type="array", maxItems=4, uniqueItems=true, items=new {type="string", @enum=SemanticIntent.InformationTopics}, description="Select only information actually requested, based on meaning. Combine topics for combined questions. description=what a book is about; author=biography; price/availability/series=product facts; cart_help=instructions or hypothetical questions about using the cart; returns/payment/tax_rewards/membership/favorites=policies; promotions=current offers; balance=authenticated points; order_status=read an existing purchase via order_lookup, never payment policy. A broad member-benefits question uses membership, not every policy or personal balance. Empty if unclear or not an information request. Use get_book_details for product topics and store_information for policy/balance/promotions."},
            subject=new {type="string",description="Books/series/reference intended; resolve positional references against displayed order. Include multiple requested titles."},
            quantity=new {type=new[]{"integer","null"},description="Explicit copies, or null to retain pending quantity/default one. Never infer from an assistant suggestion."},
            duplicates=new {type="string",@enum=new[]{"ask","include","missing"}},
            constraints=new {type="object", additionalProperties=false, description="Only changed filters. Omit unchanged fields. Null leaves a filter unchanged. Cheaper changes budget, not authors. Different author excludes only the referenced author.", properties=new {
                genre=new {type=new[]{"string","null"}}, author=new {type=new[]{"string","null"}}, maxPrice=new {type=new[]{"number","null"}},
                maxPriceExclusive=new {type="boolean",description="True for strictly under or below a price, false for up to, at most, or less than or equal. Omit if unchanged."},
                excludeAuthors=new {type="array",items=new {type="string"}}, excludeIds=new {type="array",items=new {type="integer"}}
            }}
        }, required=new[]{"kind"} }
    } } };
}
