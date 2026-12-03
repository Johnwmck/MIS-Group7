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
        SavedStateValidation.Validate(initial);
        StateMigration.Apply(initial, configuration, development);
        CatalogMetadataMigration.Apply(initial, savedJson, seedPath);
        SavedStateValidation.Validate(initial);
        return initial;
    }
}
