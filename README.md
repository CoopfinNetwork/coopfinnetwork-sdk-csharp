# CoopFinNetwork SDK for .NET

.NET 6+, no dependencies (System.Text.Json).

```
git clone https://github.com/CoopfinNetwork/coopfinnetwork-sdk-csharp
dotnet add reference coopfinnetwork-sdk-csharp/CoopFinNetwork.csproj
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

## Card payments

Visa and Mastercard from your customers: they go straight to the card page. Live needs the Card payments service;
in the sandbox you simulate success or failure. Minimum 5 USD.

```csharp
var p = await cfn.CardPayments.CreateAsync(new { reference_id = "order-1044", amount = "25.00", description = "Order #1044",
    success_url = "https://shop.example.com/paid", error_url = "https://shop.example.com/failed" });
// send the customer to p["payment_url"], then:
var s = await cfn.CardPayments.GetAsync("order-1044");
await cfn.Checkout.CancelSubscriptionAsync("plan-7");
```

## MonCash and NatCash (0.3.0)

Haiti, amounts in HTG. **Live only** (`environment` must be live), and each service must be approved on your account.

Use `client.MobileMoney` (CreatePaymentAsync, GetPaymentAsync, SendTransferAsync, GetTransferAsync).

A transfer that answers `pending` is not a failure: never resend it under another reference.
