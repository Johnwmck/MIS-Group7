using System.Text.Json;
using Team7Books.Api.Services;

static class OrderIntentChecks
{
    public static void Run(Action<bool, string> check)
    {
        var pendingCart = new ConversationState { Pending = new SemanticIntent { Kind = "cart_add", Quantity = 9 },
            Displayed = [new(42, "Catalog title", "Author", "Fantasy", 10m, null, "In stock", "cover")] };
        var order = SemanticIntent.Parse("""{"kind":"resolve","orderId":12,"bookId":42,"position":1,"quantity":9} """, pendingCart);
        check(order.Kind == "order_lookup" && order.OrderId == 12 && !order.CanAdd && order.BookId is null && order.Position is null && order.Quantity is null,
            "order identifiers never inherit a cart selection or quantity");
        check(SemanticIntent.Parse("""{"kind":"question","topics":["order_status"]}""", new()).Kind == "order_lookup",
            "order-status topic routes to dedicated lookup without an order number");
        foreach (var value in new[] { "0", "-1", "1.5", "2147483648", "\"12\"" })
        {
            try { SemanticIntent.Parse("{\"kind\":\"order_lookup\",\"orderId\":" + value + "}", new()); throw new Exception("Invalid order ID accepted"); }
            catch (JsonException) { check(true, "order ID rejects invalid integer value " + value); }
        }
        var old = JsonSerializer.Deserialize<ConversationState>("""{"Focus":"catalog","Pending":null}""")!;
        check(!old.AwaitingOrderNumber && !SemanticIntent.Parse("""{"kind":"question","topics":["series"]}""", old).CanAdd,
            "older continuation state stays compatible and series order remains read-only");
        var outcome = new ToolOutcome { Content = """{"orderNumber":12,"placed":"December 3, 2026","total":12.50,"status":"Completed demo purchase; no shipping or payment processing."}""" };
        var rendered = GroundedAssistantReply.Render(new() { Kind = "question", Topics = ["payment"] }, pendingCart.Displayed,
            [("store_information", new() { Content = "{}" }), ("lookup_order", outcome)]);
        check(rendered.Contains("Order #12") && rendered.Contains("$12.50") && rendered.Contains("Completed demo purchase") && !rendered.Contains("16-digit"),
            "verified order result takes precedence over cards and payment policies");
    }
}
