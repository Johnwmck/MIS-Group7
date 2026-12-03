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
        // An ownership-checked order result outranks unrelated cards/policy facts,
        // including results from the older model-selected lookup path.
        foreach (var fact in facts.Where(f => f.Name == "lookup_order"))
        {
            using var document = JsonDocument.Parse(fact.Outcome.Content);
            var data = document.RootElement;
            if (data.TryGetProperty("error", out var error)) return error.GetString() ?? "Order not found in your account.";
            return $"Order #{data.GetProperty("orderNumber")}\nRecorded date: {data.GetProperty("placed")}\nTotal: ${data.GetProperty("total").GetDecimal().ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}\nStatus: {data.GetProperty("status")}\nOpen My Account for the saved receipt.";
        }
        var selected = new List<string>();
        foreach (var fact in facts.Where(f => f.Name is "get_book_details" or "store_information"))
        {
            using var document = JsonDocument.Parse(fact.Outcome.Content);
            var data = document.RootElement;
            if (data.TryGetProperty("error", out var error)) { selected.Add(error.GetString() ?? "Please clarify your request."); continue; }
            foreach (var topic in intent.Topics)
            {
                var answer = fact.Name == "get_book_details" ? BookAnswer(topic, data) : PolicyAnswer(topic, data);
                if (answer is not null && !selected.Contains(answer)) selected.Add(answer);
            }
        }
        if (selected.Count > 0) return string.Join("\n\n", selected);
        if (facts.Any(f => f.Name == "get_book_details") && intent.Kind != "recommend")
            return "Would you like the book's description, author biography, price, availability, or series information?";
        if (facts.Any(f => f.Name == "store_information"))
            return "Which would you like to know about: returns, payment, rewards, membership, favorites, or current offers?";
        if (facts.Any(f => f.Name == "get_series") && books.Count > 0)
            return "Here is the catalog's reading order: " + string.Join(" → ", books.Select(b => b.Title)) +
                ". Unavailable entries are included and labeled on their cards. This is reading sequence, not publication order.";
        if (books.Count > 0)
        {
            var filters = new List<string>();
            if (!string.IsNullOrWhiteSpace(intent.Constraints.Genre)) filters.Add(intent.Constraints.Genre);
            if (intent.Constraints.MaxPrice is decimal price) filters.Add(intent.Constraints.MaxPriceExclusive == true ? $"under ${price:0.00}" : $"up to ${price:0.00}");
            if (!string.IsNullOrWhiteSpace(intent.Constraints.Author)) filters.Add("by " + intent.Constraints.Author);
            if (intent.Constraints.ExcludeAuthors.Count > 0) filters.Add("excluding " + string.Join(", ", intent.Constraints.ExcludeAuthors));
            if (intent.Constraints.ExcludeIds.Count > 0) filters.Add("excluding your rejected selections");
            var lead = facts.Any(f => f.Name == "get_book_details") ? "Let's look at " + books[0].Title + ". " :
                filters.Count > 0 ? "These catalog matches satisfy " + string.Join(", ", filters) + ". " : "These are the catalog selections we found. ";
            return lead + "The cards show your current eligible prices and catalog availability. You can choose by title or position.";
        }
        foreach (var fact in facts.AsEnumerable().Reverse())
        {
            using var document = JsonDocument.Parse(fact.Outcome.Content);
            var data = document.RootElement;
            if (data.TryGetProperty("error", out var error)) return error.GetString() ?? "Please clarify your request.";
            if (fact.Name == "list_genres") return "Available genres: " + string.Join(", ", data.GetProperty("genres").EnumerateArray().Select(g => g.GetProperty("genre").GetString())) + ". Which interests you?";
            if (fact.Name == "navigate") return "Use the button below to open " + data.GetProperty("page").GetString() + ".";
        }
        return "I can help find catalog books, explain store policies, or prepare requested cart additions. Which would you like to explore?";
    }
    private static string? BookAnswer(string topic, JsonElement data)
    {
        var title = data.GetProperty("title").GetString();
        string Text(string field) => data.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
        return topic switch {
            "description" => string.IsNullOrWhiteSpace(Text("description")) ? $"The catalog has no description for {title}." : $"{title}: {Text("description")}",
            "author" => string.IsNullOrWhiteSpace(Text("aboutTheAuthor")) ? $"The catalog has no biography for {Text("author")}." : $"{Text("author")}: {Text("aboutTheAuthor")}",
            "price" => $"{title} is ${data.GetProperty("price").GetDecimal().ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)} at your current eligible price.",
            "availability" => $"{title}: {Text("availability")}.",
            "series" => string.IsNullOrWhiteSpace(Text("series")) ? $"No series information is recorded for {title}." :
                $"{title} belongs to {Text("series")}." + (data.TryGetProperty("seriesOrder", out var order) ? $" Its catalog reading sequence is {order}." : " No reading sequence is recorded."),
            _ => null
        };
    }

    private static string? PolicyAnswer(string topic, JsonElement data)
    {
        if (topic == "balance") return data.TryGetProperty("balance", out var balance) && balance.ValueKind == JsonValueKind.Number
            ? $"Your current reward balance is {balance.GetInt64()} points." : "Sign in to see your own reward balance.";
        if (topic == "promotions") {
            var member = data.GetProperty("member").GetBoolean();
            var offers = data.GetProperty("promotions").EnumerateArray()
                .Where(p => member || !p.GetProperty("membersOnly").GetBoolean())
                .Select(p => p.GetProperty("name").GetString() + " — " + p.GetProperty("percentOff").GetDecimal().ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) +
                    "% off eligible books" + (p.GetProperty("membersOnly").GetBoolean() ? " for members" : " for everyone")).ToList();
            return offers.Count == 0 ? "There are no active offers applicable to your current session." : "Current applicable offers: " + string.Join("; ", offers) + ". The best eligible offer applies per book; offers do not stack.";
        }
        var id = topic == "tax_rewards" ? "tax" : topic;
        if (id is not ("returns" or "payment" or "tax" or "membership" or "favorites")) return null;
        return AssistantKnowledge.Faqs.First(f => f.Id == id).Answer;
    }

}
