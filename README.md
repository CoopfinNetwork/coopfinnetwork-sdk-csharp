# CoopFinNetwork SDK for .NET

.NET 6+, no dependencies (System.Text.Json).

```
dotnet add package CoopFinNetwork
```

```csharp
using CoopFinNetwork;

var cfn = new CoopFinNetworkClient(Environment.GetEnvironmentVariable("CFN_API_KEY")!,
                                   Environment.GetEnvironmentVariable("CFN_SECRET_KEY")!,
                                   environment: "sandbox"); // default; "live" for real payments

var s = await cfn.Checkout.CreateSessionAsync(new {
    order_id = "order-1043", amount = "25.00", description = "Order #1043",
    success_url = "https://shop.example.com/paid", error_url = "https://shop.example.com/failed" });
Console.WriteLine(s["checkout_url"]);
var paid = (bool)(await cfn.Checkout.GetSessionAsync("order-1043"))["paid"]!;
```

Services: `Checkout`, `Cardholders`, `Cards` (brand `"visa"` or `"mastercard"` first), `Esim` (`PlansAsync`, `OrderAsync`, `StatusAsync`, `QrAsync`),
`Airtime` (`OperatorsAsync`, `SendAsync`, `StatusAsync`), `Wallet`, plus `RequestAsync` for any endpoint. Parameters keep the API's own names
(anonymous objects or dictionaries). Orders and top-ups take a `reference`: replaying it never charges twice.
Failures throw `CoopFinNetworkException` (`Status`, `Message`, `Body`); refused keys throw `AuthenticationException`.
Docs: https://docs.coopfinnetwork.com. Tests: `dotnet test tests`.
