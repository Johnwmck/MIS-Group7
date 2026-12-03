using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Team7Books.Api.Models;
using Team7Books.Api.Services;

var passed = 0;
void Check(bool condition, string message) { if (!condition) throw new Exception(message); Console.WriteLine("PASS " + message); passed++; }
var now = DateTimeOffset.UtcNow;
var b = new Book { Id = 1, Price = 10.05m };
var publicOffer = new Promotion { Id = 1, Name = "Public", BookIds = new() { 1 }, PercentOff = 10, StartsAt = now.AddDays(-1), EndsAt = now.AddDays(1) };
var memberOffer = new Promotion { Id = 2, Name = "Member", BookIds = new() { 1 }, PercentOff = 20, MembersOnly = true, StartsAt = now.AddDays(-1), EndsAt = now.AddDays(1) };
var offers = new[] { publicOffer, memberOffer };
Check(PricingService.Price(b, PricingService.Best(b, offers, false, now)) == 9.05m, "public cent rounding away from zero");
Check(PricingService.Price(b, PricingService.Best(b, offers, true, now)) == 8.04m, "best member offer does not stack");
Check(PricingService.Best(b, offers, true, publicOffer.EndsAt) is null, "exclusive promotion end");
Check(PricingService.Best(b, offers, true, publicOffer.StartsAt) == memberOffer, "inclusive promotion start");
Check(PricingService.Balance([new RewardEntry(1, 1, "Earn", int.MaxValue, now),
    new RewardEntry(1, 2, "Earn", 20, now)], 1) == (long)int.MaxValue + 20 &&
    PricingService.MaxRedemption((long)int.MaxValue + 20, 5m) == 100, "large rewards balances aggregate without overflowing");
Check(PricingService.MaxRedemption(199, 4.99m) == 0 && PricingService.MaxRedemption(199, 5) == 100 && PricingService.MaxRedemption(-20, 100) == 0, "rewards bounded to balance and merchandise in full blocks");
Check(PricingService.Money((10.05m - 5m) * .10m) == .51m, "tax after redemption rounds once");
string Event(object delta, string? finish = null) => "data: " + JsonSerializer.Serialize(new { choices = new[] { new { index = 0, delta, finish_reason = finish } } }) + "\n\n";
var stream = Event(new { content = "Hello " }) + Event(new { content = "reader" }) + Event(new { }, "stop") + "data: [DONE]\n\n";
var text = await MisModelClient.ReadStreamAsync(new StringReader(stream), default);
Check(text.Content == "Hello reader", "streamed text assembles");
stream = Event(new { tool_calls = new[] { new { index = 0, id = "call_1", function = new { name = "add_to_cart", arguments = "{\"book" } } } }) +
    Event(new { tool_calls = new[] { new { index = 0, function = new { arguments = "_id\":9,\"quantity\":2}" } } } }) + Event(new { }, "tool_calls") + "data: [DONE]\n\n";
var tool = await MisModelClient.ReadStreamAsync(new StringReader(stream), default);
Check(tool.ToolCalls![0].Function.Arguments == "{\"book_id\":9,\"quantity\":2}", "fragmented tool arguments assemble only after completion");
foreach (var invalid in new[] { stream.Replace("data: [DONE]\n\n", ""), stream.Replace("tool_calls\"}", "length\"}"),
    Event(new { tool_calls = new[] { new { index = 0, id = "bad", function = new { name = "add_to_cart", arguments = "{broken" } } } }) + Event(new { }, "tool_calls") + "data: [DONE]\n\n" })
{
    try { await MisModelClient.ReadStreamAsync(new StringReader(invalid), default); throw new Exception("Accepted incomplete stream"); }
    catch (JsonException) { Check(true, "truncated, length-limited or malformed stream rejected"); }
}
var root = Path.GetFullPath(args.Length > 0 ? args[0] : Directory.GetCurrentDirectory());
var temporary = Path.Combine(Path.GetTempPath(), "team7-core-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(temporary);
try
{
    SqliteChecks.Run(root, temporary, Check);
    StartupChecks.Run(root, temporary, Check);
    OrderIntentChecks.Run(Check);
    var dotenv = Path.Combine(temporary, ".env"); File.WriteAllText(dotenv, "MIS_LLM_KeY='placeholder'\nMIS_LLM_MODEL=test\n");
    Check(LocalEnvironment.Read(temporary)["MIS_LLM_KEY"] == "placeholder", "handout key spelling and quoted dotenv values supported");
    LocalKeySetup.SaveKey(temporary, "test-key-for-local-checks");
    var defaults = LocalEnvironment.Read(temporary);
    Check(defaults["MIS_LLM_KEY"] == "test-key-for-local-checks" && defaults["MIS_LLM_MODEL"] == "test", "secure key setup preserves other dotenv settings and replaces handout alias");
    if (!OperatingSystem.IsWindows()) Check(File.GetUnixFileMode(dotenv) == (UnixFileMode.UserRead | UnixFileMode.UserWrite), "saved dotenv permits only owner read/write");
    var originalKey = Environment.GetEnvironmentVariable("MIS_LLM_KEY");
    try
    {
        Environment.SetEnvironmentVariable("MIS_LLM_KEY", "environment-test-key");
        var layered = new ConfigurationBuilder().AddInMemoryCollection(defaults).AddEnvironmentVariables().Build();
        Check(layered["MIS_LLM_KEY"] == "environment-test-key", "real environment takes precedence over dotenv");
    }
    finally { Environment.SetEnvironmentVariable("MIS_LLM_KEY", originalKey); }
    var pendingConversation = new ConversationState { Pending = new SemanticIntent { Kind = "cart_add", Quantity = 2 } };
    Check(SemanticIntent.Parse(JsonSerializer.Serialize(new { kind="resolve", subject="selected edition", quantityMode="increment", quantity=(int?)null, duplicates="ask", constraints=new {} }), pendingConversation).Quantity == 2, "structured clarification preserves pending quantity");
    Check(!SemanticIntent.Parse("{\"kind\":\"resolve\"}", new()).CanAdd, "unbound selection remains informational");
    Check(SemanticIntent.Parse("{\"kind\":\"cart_add\",\"quantity\":2}", new()).QuantityMode == "increment", "minimal two-copy interpretation defaults to an increment");
    // Reduced from the live collection response that incorrectly proposed maximum stock.
    Check(SemanticIntent.Parse("{\"kind\":\"cart_add\",\"quantityMode\":\"maximum\",\"quantity\":1}", new()).QuantityMode == "increment", "live collection intent cannot turn one copy into maximum stock");
    Check(SemanticIntent.Parse("{\"kind\":\"cart_total\",\"quantity\":2}", new()).QuantityMode == "total", "explicit final total remains distinct from increment");
    var prior = new ConversationState { RecommendationCount = 3, Constraints = new() { Genre = "Fantasy" } };
    var cheaper = SemanticIntent.Parse("{\"kind\":\"recommend\",\"constraints\":{\"maxPrice\":10,\"genre\":null}}", prior);
    Check(cheaper.Count == 3 && cheaper.Constraints.Genre == "Fantasy" && cheaper.Constraints.ExcludeAuthors.Count == 0, "budget patch preserves count and genre without excluding authors");

}
finally { Directory.Delete(temporary, true); }
Console.WriteLine($"{passed} core checks passed.");

sealed class TestEnvironment : IWebHostEnvironment
{
    public string EnvironmentName { get; set; } = "Development";
    public string ApplicationName { get; set; } = "Checks";
    public string WebRootPath { get; set; } = "";
    public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    public string ContentRootPath { get; set; } = "";
    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
}
