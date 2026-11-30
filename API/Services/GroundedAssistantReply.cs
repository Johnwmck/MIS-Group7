using System.Text.Json;
using Team7Books.Api.Models;
namespace Team7Books.Api.Services;

// Free model prose is not an authority for prices, balances, stock or successful writes.
// Semantic interpretation and tool selection remain model-driven; customer-facing facts
// are rendered from the exact application results also used by the cards and cart.
public static class GroundedAssistantReply
{
    public static string Render(SemanticIntent intent, List<AssistantBookCard> books,
        List<(string Name, ToolOutcome Outcome)> facts)
    {
        if (facts.Any(f => f.Name == "get_series") && books.Count > 0)
            return "Here is the catalog's reading order: " + string.Join(" → ", books.Select(b => b.Title)) +
                ". Unavailable entries are included and labeled on their cards. This is reading sequence, not publication order. Adding to your cart does not reserve stock.";
        if (books.Count > 0)
        {
            var filters = new List<string>();
            if (!string.IsNullOrWhiteSpace(intent.Constraints.Genre)) filters.Add(intent.Constraints.Genre);
            if (intent.Constraints.MaxPrice is decimal price) filters.Add($"up to ${price:0.00}");
            if (!string.IsNullOrWhiteSpace(intent.Constraints.Author)) filters.Add("by " + intent.Constraints.Author);
            if (intent.Constraints.ExcludeAuthors.Count > 0) filters.Add("excluding " + string.Join(", ", intent.Constraints.ExcludeAuthors));
            if (intent.Constraints.ExcludeIds.Count > 0) filters.Add("excluding your rejected selections");
            var lead = facts.Any(f => f.Name == "get_book_details") ? "Let's look at " + books[0].Title + ". " :
                filters.Count > 0 ? "These catalog matches satisfy " + string.Join(", ", filters) + ". " : "These are the catalog selections we found. ";
            return lead + "The cards show your current eligible prices and catalog availability. You can choose by title or position. No stock is reserved.";
        }
        foreach (var fact in facts.AsEnumerable().Reverse())
        {
            using var document = JsonDocument.Parse(fact.Outcome.Content);
            var data = document.RootElement;
            if (data.TryGetProperty("error", out var error)) return error.GetString() ?? "Please clarify your request.";
            if (fact.Name == "store_information") {
                var text = string.Join("\n", AssistantKnowledge.Faqs.Select(f => f.Answer));
                if (data.TryGetProperty("balance", out var balance) && balance.ValueKind == JsonValueKind.Number)
                    text = "Your current reward balance is " + balance.GetInt32() + " points.\n" + text;
                var offers = data.GetProperty("promotions").EnumerateArray().Select(p =>
                    p.GetProperty("name").GetString() + " — " + p.GetProperty("percentOff").GetDecimal().ToString("0.##") +
                    "% off eligible books" + (p.GetProperty("membersOnly").GetBoolean() ? " for members" : " for everyone"));
                return "Current offers: " + (offers.Any() ? string.Join("; ", offers) : "none active") + ".\n" + text;
            }
            if (fact.Name == "lookup_order") return $"Order #{data.GetProperty("orderNumber")} was placed {data.GetProperty("placed")} for ${data.GetProperty("total").GetDecimal():0.00}. {data.GetProperty("status")} Open My Account for the saved receipt.";
            if (fact.Name == "list_genres") return "Available genres: " + string.Join(", ", data.GetProperty("genres").EnumerateArray().Select(g => g.GetProperty("genre").GetString())) + ". Which interests you?";
            if (fact.Name == "navigate") return "Use the button below to open " + data.GetProperty("page").GetString() + ".";
        }
        return "I can help find catalog books, explain store policies, or prepare requested cart additions. Which would you like to explore? No cart changes were made.";
    }
}
