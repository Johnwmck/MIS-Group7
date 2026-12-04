namespace Team7Books.Api.Models;

// A customer's request to cancel some or all of the books in an order, and the
// Admin's decision. The original sale stays in order history unchanged; this
// record is added beside it. Only an Approved cancellation restocks the books,
// reverses points, and counts toward the customer's cancellation tally.
public class OrderCancellation
{
    // "Pending" until an Admin decides, then "Approved" or "Denied".
    public string Status { get; init; } = string.Empty;
    // One of OrderCancellationPolicy.Reasons when the customer asks.
    public string Reason { get; init; } = string.Empty;
    // Required when the reason is "Other"; otherwise optional.
    public string? Comments { get; init; }
    public DateTimeOffset RequestedAt { get; init; }
    // When and by which Admin the request was decided; null while Pending.
    public DateTimeOffset? DecidedAt { get; init; }
    public string? DecidedBy { get; init; }

    // The books and copies to cancel, in the order's item order. Every book in
    // full means the whole order.
    public IReadOnlyList<CancelledItem> Items { get; init; } = Array.Empty<CancelledItem>();
    // What acceptance refunds, worked out when the customer asks
    // (OrderCancellationPolicy.CalculateRefund).
    public decimal RefundSubtotal { get; init; }
    public decimal RefundTax { get; init; }
    public decimal RefundTotal { get; init; }
    // Earned points taken back, and redeemed points given back, on acceptance.
    public int PointsReversed { get; init; }
    public int PointsRestored { get; init; }
}

// Copies of one book in the order to cancel.
public class CancelledItem
{
    public int BookId { get; init; }
    public int Quantity { get; init; }
}
