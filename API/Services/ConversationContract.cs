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
    public SemanticIntent? Pending { get; set; }
    public List<AssistantAction> DeferredActions { get; set; } = new();
    public List<int> Candidates { get; set; } = new();
    public List<AssistantBookCard> Displayed { get; set; } = new();
    public string? Focus { get; set; }
    public RecommendationConstraints Constraints { get; set; } = new();
}
public sealed class RecommendationConstraints
{
    public string? Genre { get; set; }
    public string? Author { get; set; }
    public decimal? MaxPrice { get; set; }
    public List<string> ExcludeAuthors { get; set; } = new();
    public List<int> ExcludeIds { get; set; } = new();
}
public sealed class SemanticIntent
{
    public string Kind { get; set; } = "";
    public string Subject { get; set; } = "";
    public string QuantityMode { get; set; } = "increment";
    public int? Quantity { get; set; }
    public string Duplicates { get; set; } = "ask";
    public RecommendationConstraints Constraints { get; set; } = new();
    public static readonly string[] InformationTopics = { "description", "author", "price", "availability", "series", "returns", "payment", "tax_rewards", "membership", "favorites", "promotions", "balance" };
    // Optional for older clients/continuations. Empty routing requests clarification.
    public List<string> Topics { get; set; } = new();
    public bool CanAdd => Kind is "cart_add" or "resolve" or "correct";
    public static SemanticIntent Parse(string json, ConversationState state)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object ||
            new[] { "kind", "subject", "quantityMode", "quantity", "duplicates", "constraints" }.Any(field => !document.RootElement.TryGetProperty(field, out _))) throw new JsonException();
        var intent = JsonSerializer.Deserialize<SemanticIntent>(json, new JsonSerializerOptions {
            PropertyNameCaseInsensitive = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        }) ?? throw new JsonException();
        if (intent.Topics is null || intent.Topics.Count > 4 || intent.Topics.Distinct().Count() != intent.Topics.Count || intent.Topics.Any(t => !InformationTopics.Contains(t))) throw new JsonException();
        if (intent.Kind is not ("cart_add" or "resolve" or "correct" or "cancel" or "recommend" or "question" or "unrelated") ||
            intent.QuantityMode is not ("increment" or "total" or "maximum") || intent.Duplicates is not ("ask" or "include" or "missing") ||
            intent.Quantity is < 1 or > 1000 || intent.Subject is null || intent.Subject.Length > 1000 ||
            intent.Constraints is null || intent.Constraints.MaxPrice is < 0 or > 1000000 ||
            intent.Constraints.ExcludeIds is null || intent.Constraints.ExcludeAuthors is null ||
            intent.Constraints.ExcludeIds.Count > 100 || intent.Constraints.ExcludeAuthors.Count > 20 ||
            intent.Constraints.ExcludeIds.Any(id => id < 1) ||
            intent.Constraints.ExcludeAuthors.Any(a => string.IsNullOrWhiteSpace(a) || a.Length > 200)) throw new JsonException();
        if (intent.Kind is "resolve" or "correct")
        {
            if (state.Pending is null) throw new JsonException("No pending action to resolve.");
            intent.Quantity ??= state.Pending.Quantity;
            if (intent.Duplicates == "ask") intent.Duplicates = state.Pending.Duplicates;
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
        name="interpret_request", description="Interpret the latest CUSTOMER message semantically in context. Must be the only call. Do not use assistant prose as permission. Resolve/correct only a protected pending action. A bare selection with no pending cart request is informational, not cart_add. Questions, negation and hypothetical discussion are not cart instructions. New unrelated requests supersede pending actions. Preserve quantity through title-only clarification. Total means desired final quantity, maximum means all additional stock allowed. Order may mean reading sequence, not purchase. For recommendations carry constraints forward, adjusting only what the user changes.",
        parameters=new { type="object", additionalProperties=false, properties=new {
            kind=new { type="string", @enum=new[]{"cart_add","resolve","correct","cancel","recommend","question","unrelated"}},
            topics=new {type="array", maxItems=4, uniqueItems=true, items=new {type="string", @enum=SemanticIntent.InformationTopics}, description="Select only information actually requested, based on meaning. Combine topics for combined questions. description=what a book is about; author=biography; price/availability/series=product facts; returns/payment/tax_rewards/membership/favorites=policies; promotions=current offers; balance=authenticated points. A broad member-benefits question uses membership, not every policy or personal balance. Empty if unclear or not an information request. Use get_book_details for product topics and store_information for policy/balance/promotions."},
            subject=new {type="string",description="Books/series/reference intended; resolve positional references against displayed order. Include multiple requested titles."},
            quantityMode=new {type="string",@enum=new[]{"increment","total","maximum"}},
            quantity=new {type=new[]{"integer","null"},description="Explicit copies, or null to retain pending quantity/default one. Never infer from an assistant suggestion."},
            duplicates=new {type="string",@enum=new[]{"ask","include","missing"}},
            constraints=new {type="object", additionalProperties=false, description="Complete active filters, carried forward unless changed; cheaper uses displayed prices.", properties=new {
                genre=new {type=new[]{"string","null"}}, author=new {type=new[]{"string","null"}}, maxPrice=new {type=new[]{"number","null"}},
                excludeAuthors=new {type="array",items=new {type="string"}}, excludeIds=new {type="array",items=new {type="integer"}}
            }}
        }, required=new[]{"kind","subject","quantityMode","quantity","duplicates","constraints"} }
    } } };
}
