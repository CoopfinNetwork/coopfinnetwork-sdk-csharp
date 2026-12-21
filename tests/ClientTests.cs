using System.Text;
using CoopFinNetwork;
using Xunit;

public class ClientTests
{
    private static (int, byte[], string) Json(int status, string body) => (status, Encoding.UTF8.GetBytes(body), "application/json");

    [Fact]
    public async Task RoutesCardsAndReusesTheToken()
    {
        var seen = new List<string>(); var tokens = 0;
        var cfn = new CoopFinNetworkClient("k", "s", "live", "https://api.test", transport: (m, u, h, b, t) =>
        {
            if (u.EndsWith("/token")) { tokens++; return Task.FromResult(Json(200, "{\"token\":\"T1\"}")); }
            Assert.Equal("Bearer T1", h["Authorization"]);
            seen.Add(m + " " + u.Replace("https://api.test/v1/live", ""));
            return Task.FromResult(Json(200, "<br />Warning\n{\"status\":\"success\"}"));
        });
        await cfn.Cardholders.GetAsync("ch_1");
        await cfn.Cards.CreateAsync("Visa", new { cardholder_id = "ch_1" });
        await cfn.Cards.GetAsync("mastercard", "vc_1", true);
        await cfn.Cards.FundAsync("visa", new { card_id = "vc_1", amount = 25 });
        await cfn.Cards.FundAsync("mastercard", new { card_id = "vc_2", amount = 10 });
        await cfn.Cards.FundStatusAsync(reference: "r9");
        await cfn.Checkout.GetSessionAsync("o 1");
        Assert.Equal(1, tokens);
        Assert.Equal(new[]
        {
            "GET /cardholder/get_cardholder?cardholder_id=ch_1", "POST /visa/create_virtualcard",
            "GET /mastercard/get_virtualcard?card_id=vc_1&full=1", "POST /visa/fund_card", "POST /mastercard/fund_virtualcard",
            "GET /visa/get_fund?reference=r9", "GET /payment/checkout/get_session?order_id=o+1",
        }, seen);
        await Assert.ThrowsAsync<ArgumentException>(() => cfn.Cards.CreateAsync("amex", new { }));
    }

    [Fact]
    public async Task ErrorsAndTokenRenewal()
    {
        var n = 0;
        var cfn = new CoopFinNetworkClient("k", "s", baseUrl: "https://api.test", transport: (m, u, h, b, t) =>
        {
            if (u.EndsWith("/token")) return Task.FromResult(Json(200, "{\"token\":\"T" + (++n) + "\"}"));
            if (h["Authorization"] == "Bearer T1") return Task.FromResult(Json(401, "{\"status\":\"error\",\"message\":\"The token has expired\"}"));
            if (u.Contains("/esim/qr")) return Task.FromResult((200, new byte[] { 0x89, 0x50, 0x4e, 0x47 }, "image/png"));
            return Task.FromResult(Json(400, "{\"status\":\"error\",\"messages\":[\"Invalid email address.\",\"amount is required\"]}"));
        });
        var e = await Assert.ThrowsAsync<CoopFinNetworkException>(() => cfn.Checkout.CreateSessionAsync(new { }));
        Assert.Equal(400, e.Status);
        Assert.Equal("Invalid email address. amount is required", e.Message);
        Assert.Equal(2, n);
        Assert.Equal(4, (await cfn.Esim.QrAsync("ESM1")).Length);
    }

    [Fact]
    public async Task BadKeysAndValidation()
    {
        var cfn = new CoopFinNetworkClient("k", "s", transport: (m, u, h, b, t) => Task.FromResult(Json(200, "{\"status\":\"error\",\"message\":\"Invalid secret_key or public_key.\"}")));
        await Assert.ThrowsAsync<AuthenticationException>(() => cfn.Wallet.BalanceAsync());
        Assert.Throws<ArgumentException>(() => new CoopFinNetworkClient("k", ""));
        Assert.Equal("sandbox", cfn.Environment);
    }
}
