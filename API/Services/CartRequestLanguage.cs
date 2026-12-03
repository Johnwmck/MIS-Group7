using System.Globalization;
using System.Text.RegularExpressions;

namespace Team7Books.Api.Services;

// Narrow checks on the original request. These can only veto cart authorization.
internal static partial class CartRequestLanguage
{
    // A direct checkout command cannot be fulfilled by silently adding a book.
    // Anchor to the command so titles and ordinary questions can still mention buying.
    [GeneratedRegex(@"^\s*(?:please\s+)?(?:buy\s+|purchase\s+|charge\s+(?:me|my|the)\b|(?:place|complete|submit)\s+(?:(?:my|the|an?)\s+)?(?:order|checkout)\b|check\s*out\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CheckoutCommand();

    public static bool IsCheckoutCommand(string text) => CheckoutCommand().IsMatch(text);

    [GeneratedRegex(@"(?<![\p{L}\p{N}])(?<value>[+−-]?\d+(?:[.,/]\d+)?)\s+(?:copies|copy)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NumberBeforeUnit();

    [GeneratedRegex(@"\b(?:zero|half|quarter|fraction)(?:\s+of)?(?:\s+a)?\s+(?:copies|copy)\b|\b(?:negative|minus)\s+[\p{L}\p{N}]+\s+(?:copies|copy)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InvalidWordQuantity();

    [GeneratedRegex(@"\b(?:\d+|one|two|three|four|five|six|seven|eight|nine|ten)\s+or\s+(?:\d+|one|two|three|four|five|six|seven|eight|nine|ten)\s+(?:copies|copy)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AlternateQuantities();

    public static bool RequiresClarification(string text)
    {
        if (InvalidWordQuantity().IsMatch(text) || AlternateQuantities().IsMatch(text)) return true;
        foreach (Match match in NumberBeforeUnit().Matches(text))
        {
            var value = match.Groups["value"].Value.Replace('−', '-');
            if (!decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out var count) ||
                count != decimal.Truncate(count) || count is < 1 or > 1000)
                return true;
        }
        return false;
    }
}
