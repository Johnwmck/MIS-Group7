using System.Globalization;
using System.Text.Json;

namespace Team7Books.Api.Services;

// Decimal.Parse can round an over-precise input to 28/29 significant digits.
// Compare normalized decimal digits as well, so persistence never hides that loss.
internal static class ExactDecimal
{
    private static readonly HashSet<string> Fields = new(StringComparer.OrdinalIgnoreCase) {
        "price", "salePrice", "memberPrice", "regularPrice", "seriesOrder", "percentOff",
        "rewardDiscount", "promotionSavings", "subtotal", "taxRate", "tax", "total"
    };

    public static decimal Parse(string text, string field)
    {
        const string message = " exceeds exact .NET decimal precision/range. No data was rounded or saved.";
        try
        {
            if (!decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ||
                Normalize(text) != Normalize(value.ToString(CultureInfo.InvariantCulture)))
                throw new InvalidDataException($"Decimal field {field}" + message);
            return value;
        }
        catch (Exception error) when (error is FormatException or OverflowException)
        { throw new InvalidDataException($"Decimal field {field}" + message, error); }
    }

    public static void ValidateLegacy(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray()) ValidateLegacy(item);
        else if (element.ValueKind == JsonValueKind.Object)
            foreach (var property in element.EnumerateObject())
            {
                if (Fields.Contains(property.Name) && property.Value.ValueKind == JsonValueKind.Number)
                    Parse(property.Value.GetRawText(), property.Name);
                else ValidateLegacy(property.Value);
            }
    }

    private static (bool Negative, string Digits, int Exponent) Normalize(string text)
    {
        var negative = text.StartsWith('-');
        text = text.TrimStart('-', '+');
        var exponentIndex = text.IndexOfAny(['e', 'E']);
        var exponent = exponentIndex < 0 ? 0 : int.Parse(text[(exponentIndex + 1)..], CultureInfo.InvariantCulture);
        var mantissa = exponentIndex < 0 ? text : text[..exponentIndex];
        var point = mantissa.IndexOf('.');
        if (point >= 0) exponent = checked(exponent - (mantissa.Length - point - 1));
        var digits = mantissa.Replace(".", "").TrimStart('0');
        if (digits.Length == 0) return (false, "0", 0);
        var trimmed = digits.TrimEnd('0');
        return (negative, trimmed, checked(exponent + digits.Length - trimmed.Length));
    }
}
