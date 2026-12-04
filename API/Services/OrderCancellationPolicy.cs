using Team7Books.Api.Models;

namespace Team7Books.Api.Services;

// Rules for customers asking to cancel some or all of the books in their own
// orders, and for Admins deciding. Returns are not offered. Client/scripts/
// account.js shows the same reasons, window, and refund preview; keep them in step.
public static class OrderCancellationPolicy
{
    public const int WindowDays = 7;
    public const int MaxReasonLength = 100;
    public const int MaxCommentsLength = 500;
    public const string Pending = "Pending";
    public const string Approved = "Approved";
    public const string Denied = "Denied";
    public const string OtherReason = "Other";

    public static readonly IReadOnlyList<string> Reasons = new[]
    {
        "Ordered by mistake", "No longer needed", "Found a better price",
        "Shipping takes too long", OtherReason
    };

    // What an accepted cancellation gives back.
    public record Refund(decimal Subtotal, decimal Tax, decimal Total, int PointsReversed, int PointsRestored);

    // The last moment the customer can ask to cancel the order.
    public static DateTimeOffset GetDeadline(Order order) => order.Date.AddDays(WindowDays);

    public static bool IsStatus(string? status) => status is Pending or Approved or Denied;

    public static string? NormalizeComments(string? comments) =>
        string.IsNullOrWhiteSpace(comments) ? null : comments.Trim();

    // Checks the customer's form: a listed reason, and comments for "Other".
    public static string GetRequestError(string? reason, string? comments)
    {
        if (reason is null || !Reasons.Contains(reason)) return "Choose a reason from the list.";

        var trimmed = NormalizeComments(comments);
        if (reason == OtherReason && trimmed is null) return "Describe your reason when you choose Other.";
        return trimmed is not null && trimmed.Length > MaxCommentsLength
            ? $"Keep comments to {MaxCommentsLength} characters or fewer."
            : "";
    }

    // Checks the chosen books: null means the whole order; otherwise each book
    // from the order at most once, with 1 up to the copies bought.
    public static string GetItemsError(Order order, IReadOnlyList<CancelItemRequest>? items)
    {
        if (items is null) return "";
        if (items.Count == 0) return "Choose at least one book to cancel.";
        if (items.Select(item => item.BookId).Distinct().Count() != items.Count) return "List each book only once.";
        foreach (var item in items)
        {
            var line = order.Items.FirstOrDefault(line => line.BookId == item.BookId);
            if (line is null) return "Choose books from this order only.";
            if (item.Quantity < 1 || item.Quantity > line.Quantity)
                return $"Choose between 1 and {line.Quantity} copies of {line.Title}.";
        }
        return "";
    }

    // The chosen books in the order's item order; every book in full when none are given.
    public static List<CancelledItem> SelectItems(Order order, IReadOnlyList<CancelItemRequest>? items) =>
        order.Items
            .Select(line => new CancelledItem
            {
                BookId = line.BookId,
                Quantity = items is null ? line.Quantity : items.FirstOrDefault(item => item.BookId == line.BookId)?.Quantity ?? 0
            })
            .Where(item => item.Quantity > 0)
            .ToList();

    public static bool IsWholeOrder(Order order, IReadOnlyList<CancelledItem> items) =>
        order.Items.All(line => items.Any(item => item.BookId == line.BookId && item.Quantity == line.Quantity));

    // A whole order refunds exactly what was charged and reverses all of its
    // points. Otherwise the customer pays for what they keep: the kept books are
    // priced at the same unit prices, the redeemed reward discount applies to
    // them first (up to their value), and tax is recalculated. The refund is the
    // difference, so it is never negative. Earned points shrink to match the kept
    // subtotal, and whole $5 reward blocks no longer used come back as points.
    public static Refund CalculateRefund(Order order, IReadOnlyList<CancelledItem> items)
    {
        var subtotal = order.Subtotal ?? order.Total;
        var tax = order.Tax ?? 0;
        if (IsWholeOrder(order, items))
            return new(subtotal, tax, order.Total, order.PointsEarned, order.PointsRedeemed);

        var keptMerchandise = order.Items.Sum(line =>
            line.Price * (line.Quantity - items.Where(item => item.BookId == line.BookId).Sum(item => item.Quantity)));
        var keptDiscount = Math.Min(order.RewardDiscount, keptMerchandise);
        var keptSubtotal = PricingService.Money(keptMerchandise - keptDiscount);
        var keptTax = PricingService.Money(keptSubtotal * (order.TaxRate ?? 0));
        var keptEarned = order.PointsEarned == 0 ? 0 : (int)Math.Min(order.PointsEarned, decimal.Floor(keptSubtotal));
        var restored = (int)Math.Min(order.PointsRedeemed, decimal.Floor((order.RewardDiscount - keptDiscount) / 5) * 100);
        return new(subtotal - keptSubtotal, tax - keptTax, order.Total - (keptSubtotal + keptTax),
            order.PointsEarned - keptEarned, restored);
    }

    public static OrderCancellation CreateRequest(CancelOrderRequest request, IReadOnlyList<CancelledItem> items,
        Refund refund, DateTimeOffset now) => new()
    {
        Status = Pending,
        Reason = request.Reason!,
        Comments = NormalizeComments(request.Comments),
        RequestedAt = now,
        Items = items,
        RefundSubtotal = refund.Subtotal,
        RefundTax = refund.Tax,
        RefundTotal = refund.Total,
        PointsReversed = refund.PointsReversed,
        PointsRestored = refund.PointsRestored
    };

    // A cancellation of every book, as recorded before customers chose books.
    public static OrderCancellation CreateWholeOrder(Order order, string status, string reason, string? comments,
        DateTimeOffset requestedAt, DateTimeOffset? decidedAt)
    {
        var items = SelectItems(order, null);
        var refund = CalculateRefund(order, items);
        return new()
        {
            Status = status,
            Reason = reason,
            Comments = NormalizeComments(comments),
            RequestedAt = requestedAt,
            DecidedAt = decidedAt,
            Items = items,
            RefundSubtotal = refund.Subtotal,
            RefundTax = refund.Tax,
            RefundTotal = refund.Total,
            PointsReversed = refund.PointsReversed,
            PointsRestored = refund.PointsRestored
        };
    }

    // The same request with the Admin's decision added.
    public static OrderCancellation Decide(OrderCancellation request, string status, string decidedBy, DateTimeOffset now) => new()
    {
        Status = status,
        Reason = request.Reason,
        Comments = request.Comments,
        RequestedAt = request.RequestedAt,
        DecidedAt = now,
        DecidedBy = decidedBy,
        Items = request.Items,
        RefundSubtotal = request.RefundSubtotal,
        RefundTax = request.RefundTax,
        RefundTotal = request.RefundTotal,
        PointsReversed = request.PointsReversed,
        PointsRestored = request.PointsRestored
    };
}
