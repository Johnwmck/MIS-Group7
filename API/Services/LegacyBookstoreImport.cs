using System.Text.Json;
using Team7Books.Api.Models;

namespace Team7Books.Api.Services;

// Read-only compatibility boundary. The SQLite initializer owns the destination transaction.
internal static class LegacyBookstoreImport
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static BookstoreState Read(string sourcePath, string seedPath, IConfiguration configuration, bool development)
    {
        if (!File.Exists(sourcePath))
            throw new InvalidDataException("The explicitly selected legacy JSON file does not exist.");
        using var ownership = new FileStream(sourcePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var savedJson = File.ReadAllText(sourcePath);
        using (var document = JsonDocument.Parse(savedJson))
        {
            ExactDecimal.ValidateLegacy(document.RootElement);
            if (document.RootElement.TryGetProperty("version", out var version) && version.GetInt32() == 2)
                foreach (var name in new[] { "customers", "promotions", "rewards", "staff", "nextCustomerId", "nextPromotionId", "nextStaffId" })
                    if (!document.RootElement.TryGetProperty(name, out _)) throw new InvalidDataException("Saved bookstore state is missing a version 2 field. It was not reset.");
        }
        var initial = JsonSerializer.Deserialize<BookstoreState>(savedJson, JsonOptions)
            ?? throw new InvalidDataException("Saved bookstore state is empty.");
        ApplyLegacyRefunds(initial, savedJson);
        SavedStateValidation.Validate(initial);
        StateMigration.Apply(initial, configuration, development);
        CatalogMetadataMigration.Apply(initial, savedJson, seedPath);
        SavedStateValidation.Validate(initial);
        return initial;
    }

    // Files saved before cancellations needed Admin review hold a "refund" on
    // returned or cancelled orders. Those already restocked the books and
    // reversed points, so they load as approved cancellations.
    private static void ApplyLegacyRefunds(BookstoreState state, string savedJson)
    {
        using var document = JsonDocument.Parse(savedJson);
        if (!document.RootElement.TryGetProperty("orders", out var orders) || orders.ValueKind != JsonValueKind.Array) return;
        foreach (var saved in orders.EnumerateArray())
        {
            if (!saved.TryGetProperty("refund", out var refund) || refund.ValueKind != JsonValueKind.Object) continue;
            var id = saved.GetProperty("id").GetInt32();
            var order = state.Orders.Find(order => order.Id == id)
                ?? throw new InvalidDataException("Saved refund has no matching order. It was not reset.");
            var date = refund.GetProperty("date").GetDateTimeOffset();
            var comments = refund.TryGetProperty("comments", out var text) && text.ValueKind == JsonValueKind.String ? text.GetString() : null;
            // Refunds always covered every book in the order.
            order.Cancellation = OrderCancellationPolicy.CreateWholeOrder(order, OrderCancellationPolicy.Approved,
                refund.GetProperty("reason").GetString() ?? "", comments, date, date);
        }
    }
}
