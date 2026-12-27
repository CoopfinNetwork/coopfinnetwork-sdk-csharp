using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CoopFinNetwork;

/// <summary>Any failed call: an API error, a network error or a timeout. <see cref="Status"/> is 0 for network errors.</summary>
public class CoopFinNetworkException : Exception
{
    public int Status { get; }
    public JsonObject? Body { get; }
    public CoopFinNetworkException(string message, int status = 0, JsonObject? body = null) : base(message) { Status = status; Body = body; }
}

/// <summary>The API key or secret key was refused, or the token could not be renewed.</summary>
public class AuthenticationException : CoopFinNetworkException
{
    public AuthenticationException(string message, int status = 0, JsonObject? body = null) : base(message, status, body) { }
}

/// <summary>
/// CoopFinNetwork SDK for .NET 6+. Sandbox by default (no real money).
/// <code>
/// var cfn = new CoopFinNetworkClient(apiKey, secretKey);                 // or environment: "live"
/// var s = await cfn.Checkout.CreateSessionAsync(new { order_id = "order-1043", amount = "25.00", description = "Order #1043",
///     success_url = "https://shop.example.com/paid", error_url = "https://shop.example.com/failed" });
/// </code>
/// Parameters and fields keep the API's own names (snake_case), so the API documentation applies as is.
/// Parameters can be anonymous objects or dictionaries.
/// </summary>
public sealed class CoopFinNetworkClient
{
    public const string DefaultBaseUrl = "https://api.coopfinnetwork.com";

    /// <summary>Sends a request. Replaceable for tests.</summary>
    public delegate Task<(int Status, byte[] Body, string ContentType)> Transport(string method, string url, IDictionary<string, string> headers, string? body, TimeSpan timeout);

    private readonly string _key, _secret, _base;
    private readonly TimeSpan _timeout;
    private readonly Transport _transport;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private string? _token;
    private DateTime _tokenExpires;

    public string Environment { get; }
    public CheckoutService Checkout { get; }
    public CardPaymentsService CardPayments { get; }
    public MobileMoneyService MobileMoney { get; }
    public CardholdersService Cardholders { get; }
    public CardsService Cards { get; }
    public EsimService Esim { get; }
    public AirtimeService Airtime { get; }
    public WalletService Wallet { get; }

    public CoopFinNetworkClient(string apiKey, string secretKey, string environment = "sandbox", string baseUrl = DefaultBaseUrl,
        TimeSpan? timeout = null, HttpClient? httpClient = null, Transport? transport = null)
    {
        if (string.IsNullOrEmpty(apiKey) || string.IsNullOrEmpty(secretKey)) throw new ArgumentException("apiKey and secretKey are required.");
        if (environment != "sandbox" && environment != "live") throw new ArgumentException("environment must be \"sandbox\" or \"live\".");
        _key = apiKey; _secret = secretKey; Environment = environment;
        _base = baseUrl.TrimEnd('/');
        _timeout = timeout ?? TimeSpan.FromSeconds(30);
        _transport = transport ?? new HttpTransport(httpClient ?? new HttpClient()).Send;
        Checkout = new(this); CardPayments = new(this); MobileMoney = new(this); Cardholders = new(this); Cards = new(this); Esim = new(this); Airtime = new(this); Wallet = new(this);
    }

    private sealed class HttpTransport
    {
        private readonly HttpClient _http;
        public HttpTransport(HttpClient http) { _http = http; }

        public async Task<(int, byte[], string)> Send(string method, string url, IDictionary<string, string> headers, string? body, TimeSpan timeout)
        {
            using var cts = new CancellationTokenSource(timeout);
            using var req = new HttpRequestMessage(new HttpMethod(method), url);
            foreach (var h in headers) if (h.Key != "Content-Type") req.Headers.TryAddWithoutValidation(h.Key, h.Value);
            if (body != null) req.Content = new StringContent(body, Encoding.UTF8, "application/json");
            try
            {
                using var res = await _http.SendAsync(req, cts.Token).ConfigureAwait(false);
                var bytes = await res.Content.ReadAsByteArrayAsync(cts.Token).ConfigureAwait(false);
                return ((int)res.StatusCode, bytes, res.Content.Headers.ContentType?.MediaType ?? "");
            }
            catch (OperationCanceledException) { throw new CoopFinNetworkException("The request timed out."); }
            catch (HttpRequestException e) { throw new CoopFinNetworkException("Network error: " + e.Message); }
        }
    }

    /// <summary>The API may print PHP warnings before the JSON: decode from the first brace.</summary>
    private static JsonObject? Decode(byte[] raw)
    {
        var text = Encoding.UTF8.GetString(raw);
        var i = text.IndexOf('{');
        if (i < 0) return null;
        try { return JsonNode.Parse(text[i..]) as JsonObject; } catch (JsonException) { return null; }
    }

    private static string? Str(JsonObject? o, string k) => o != null && o[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static string Message(JsonObject? d, int status)
    {
        var m = Str(d, "message");
        if (!string.IsNullOrEmpty(m)) return m;
        if (d?["messages"] is JsonArray a && a.Count > 0) return string.Join(" ", a.Select(x => x?.ToString()));
        return $"Request failed (HTTP {status}).";
    }

    private async Task<string> AuthenticateAsync(bool force)
    {
        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!force && _token != null && DateTime.UtcNow < _tokenExpires) return _token;
            var payload = JsonSerializer.Serialize(new { api_key = _key, secret_key = _secret });
            var (status, raw, _) = await _transport("POST", $"{_base}/v1/{Environment}/token",
                new Dictionary<string, string> { ["Content-Type"] = "application/json", ["Accept"] = "application/json" }, payload, _timeout).ConfigureAwait(false);
            var d = Decode(raw);
            var t = Str(d, "token");
            if (string.IsNullOrEmpty(t))
                throw new AuthenticationException(Str(d, "message") ?? $"Authentication failed: check your API key and secret key, and that they belong to the {Environment} environment.", status, d);
            var ttl = 86400.0;
            if (d?["expires_in"] is JsonValue e && e.TryGetValue<double>(out var ex) && ex > 0) ttl = ex;
            _token = t;
            _tokenExpires = DateTime.UtcNow.AddSeconds(Math.Max(60, ttl - 300));
            return t;
        }
        finally { _lock.Release(); }
    }

    private static string Query(IEnumerable<(string, string?)>? q)
    {
        if (q == null) return "";
        var parts = q.Where(p => !string.IsNullOrEmpty(p.Item2)).Select(p => Uri.EscapeDataString(p.Item1) + "=" + Uri.EscapeDataString(p.Item2!).Replace("%20", "+"));
        var s = string.Join("&", parts);
        return s.Length == 0 ? "" : "?" + s;
    }

    internal async Task<(int Status, byte[] Body, string ContentType)> CallAsync(string method, string path, IEnumerable<(string, string?)>? query, object? body, bool binary, TimeSpan? timeout = null)
    {
        var url = $"{_base}/v1/{Environment}{path}{Query(query)}";
        var json = body == null ? null : JsonSerializer.Serialize(body);
        (int Status, byte[] Body, string ContentType) r = (0, Array.Empty<byte>(), "");
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var token = await AuthenticateAsync(attempt == 1).ConfigureAwait(false);
            r = await _transport(method.ToUpperInvariant(), url,
                new Dictionary<string, string> { ["Authorization"] = "Bearer " + token, ["Content-Type"] = "application/json", ["Accept"] = "application/json" }, json, timeout ?? _timeout).ConfigureAwait(false);
            if (r.Status != 401) break; // an expired token: renew it once and retry
        }
        if (binary && r.Status is >= 200 and < 300 && r.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)) return r;
        var d = Decode(r.Body);
        if (r.Status is < 200 or >= 300 || d == null || Str(d, "status") == "error")
        {
            var m = Message(d, r.Status);
            throw r.Status == 401 ? new AuthenticationException(m, r.Status, d) : new CoopFinNetworkException(m, r.Status, d);
        }
        return r;
    }

    /// <summary>Calls any endpoint. <paramref name="path"/> is relative to /v1/{environment}, e.g. "/wallet/get_balance".</summary>
    public async Task<JsonObject> RequestAsync(string method, string path, IEnumerable<(string, string?)>? query = null, object? body = null)
        => Decode((await CallAsync(method, path, query, body, false).ConfigureAwait(false)).Body)!;

    internal static IEnumerable<(string, string?)> Q(params (string, string?)[] kv) => kv;

    // ------------------------------------------------------------------------------------------------ services

    public sealed class CheckoutService
    {
        private readonly CoopFinNetworkClient _c;
        internal CheckoutService(CoopFinNetworkClient c) { _c = c; }
        /// <summary>Creates a hosted checkout session: send your customer to checkout_url. Same order_id and amount returns the same session.</summary>
        public Task<JsonObject> CreateSessionAsync(object parameters) => _c.RequestAsync("POST", "/payment/checkout/create_session", null, parameters);
        /// <summary>Reads a session and its payments by your order_id. "paid" is true once a payment succeeded.</summary>
        public Task<JsonObject> GetSessionAsync(string orderId) => _c.RequestAsync("GET", "/payment/checkout/get_session", Q(("order_id", orderId)));
        /// <summary>Cancels the subscription of an order (live only). By default it runs until the end of the paid period; pass false to stop now (no refund).</summary>
        public Task<JsonObject> CancelSubscriptionAsync(string orderId, bool atPeriodEnd = true) => _c.RequestAsync("POST", "/payment/checkout/cancel_subscription", null, new { order_id = orderId, at_period_end = atPeriodEnd });
    }

    /// <summary>Visa and Mastercard payments from your customers (not the cards you issue). Live needs the Card payments service.</summary>
    public sealed class CardPaymentsService
    {
        private readonly CoopFinNetworkClient _c;
        internal CardPaymentsService(CoopFinNetworkClient c) { _c = c; }
        /// <summary>Card payment: send your customer to the returned payment_url (card page only). Amount in USD, your own unique reference_id. Add interval "month" or "year" (with email, live only) for a subscription.</summary>
        public Task<JsonObject> CreateAsync(object parameters) => _c.RequestAsync("POST", "/payment/card/create_payment", null, parameters);
        /// <summary>Reads a card payment by your reference_id: payment_status is pending, success or failed; paid is true once it succeeded.</summary>
        public Task<JsonObject> GetAsync(string referenceId) => _c.RequestAsync("GET", "/payment/card/get_payment", Q(("reference_id", referenceId)));
    }

    /// <summary>MonCash and NatCash (Haiti, amounts in HTG). Live only: there is no sandbox. Each method needs its service approved on your account.</summary>
    public sealed class MobileMoneyService
    {
        private readonly CoopFinNetworkClient _c;
        internal MobileMoneyService(CoopFinNetworkClient c) { _c = c; }
        /// <summary>Collects a payment: send your customer to the returned redirect_url. method is "moncash" or "natcash".</summary>
        public Task<JsonObject> CreatePaymentAsync(string method, object parameters) => _c.RequestAsync("POST", $"/payment/{Check(method)}/create_payment", null, parameters);
        /// <summary>Reads a payment by your reference_id.</summary>
        public Task<JsonObject> GetPaymentAsync(string method, string referenceId) => _c.RequestAsync("GET", $"/payment/{Check(method)}/get_payment", Q(("reference_id", referenceId)));
        /// <summary>Sends money to a Haitian number: method, reference_id (unique), phone, firstname, lastname, amount (HTG). A "pending" answer is not a failure: never resend it under another reference, read it with getTransfer.</summary>
        public Task<JsonObject> SendTransferAsync(object parameters) => _c.RequestAsync("POST", "/payment/transfer/send_transfer", null, parameters);
        /// <summary>Reads a transfer by your reference_id.</summary>
        public Task<JsonObject> GetTransferAsync(string referenceId) => _c.RequestAsync("GET", "/payment/transfer/get_transfer", Q(("reference_id", referenceId)));
        private static string Check(string method) => method is "moncash" or "natcash" ? method : throw new ArgumentException("method must be moncash or natcash.");
    }

    public sealed class CardholdersService
    {
        private readonly CoopFinNetworkClient _c;
        internal CardholdersService(CoopFinNetworkClient c) { _c = c; }
        /// <summary>Registers a cardholder (KYC data and image URLs). Required before issuing a card.</summary>
        public Task<JsonObject> CreateAsync(object parameters) => _c.RequestAsync("POST", "/cardholder/create_cardholder", null, parameters);
        public Task<JsonObject> GetAsync(string cardholderId) => _c.RequestAsync("GET", "/cardholder/get_cardholder", Q(("cardholder_id", cardholderId)));
    }

    /// <summary>Virtual cards. The first argument is the brand: "visa" or "mastercard".</summary>
    public sealed class CardsService
    {
        private readonly CoopFinNetworkClient _c;
        internal CardsService(CoopFinNetworkClient c) { _c = c; }

        private static string Brand(string b)
        {
            var v = (b ?? "").ToLowerInvariant();
            if (v != "visa" && v != "mastercard") throw new ArgumentException("brand must be \"visa\" or \"mastercard\".");
            return v;
        }

        /// <summary>Issues a virtual card: cardholder_id, reference (optional). Visa returns the card details once, here only.</summary>
        public Task<JsonObject> CreateAsync(string brand, object parameters) => _c.RequestAsync("POST", $"/{Brand(brand)}/create_virtualcard", null, parameters);
        /// <summary>Card details and balance. <paramref name="full"/> adds the number and CVV (read at the issuer, never stored by us).</summary>
        public Task<JsonObject> GetAsync(string brand, string cardId, bool full = false) => _c.RequestAsync("GET", $"/{Brand(brand)}/get_virtualcard", Q(("card_id", cardId), ("full", full ? "1" : null)));
        /// <summary>Funds a card from your wallet: card_id, amount, reference (optional). A Visa top-up may answer "pending".</summary>
        public Task<JsonObject> FundAsync(string brand, object parameters)
        {
            var b = Brand(brand);
            return _c.RequestAsync("POST", $"/{b}/{(b == "visa" ? "fund_card" : "fund_virtualcard")}", null, parameters);
        }
        /// <summary>Status of a Visa top-up, by request id or reference.</summary>
        public Task<JsonObject> FundStatusAsync(string? requestId = null, string? reference = null) => _c.RequestAsync("GET", "/visa/get_fund", Q(("request_id", requestId), ("reference", reference)));
        public Task<JsonObject> TransactionsAsync(string brand, string cardId, int? page = null) => _c.RequestAsync("GET", $"/{Brand(brand)}/get_virtualcard_transactions", Q(("card_id", cardId), ("page", page?.ToString())));
        /// <summary>Mastercard company limits (and the card's usage when a card id is given).</summary>
        public Task<JsonObject> LimitsAsync(string? cardId = null) => _c.RequestAsync("GET", "/mastercard/get_limits", Q(("card_id", cardId)));
    }

    public sealed class EsimService
    {
        private readonly CoopFinNetworkClient _c;
        internal EsimService(CoopFinNetworkClient c) { _c = c; }
        /// <summary>Without country: the covered countries. With it: the plans that cover it, with prices.</summary>
        public Task<JsonObject> PlansAsync(string? country = null) => _c.RequestAsync("GET", "/esim/plans", Q(("country", country)));
        /// <summary>Orders an eSIM. Pass a unique "reference" (idempotency). Optional "customer_email" receives the install code.</summary>
        public Task<JsonObject> OrderAsync(object parameters) => _c.RequestAsync("POST", "/esim/order", null, parameters);
        /// <summary>One order (by ref) with its install code and remaining data, or your latest orders without a ref.</summary>
        public Task<JsonObject> StatusAsync(string? reference = null) => _c.RequestAsync("GET", "/esim/status", Q(("ref", reference)));
        /// <summary>The install QR code of a ready eSIM, as PNG bytes.</summary>
        public async Task<byte[]> QrAsync(string reference) => (await _c.CallAsync("GET", "/esim/qr", Q(("ref", reference)), null, true).ConfigureAwait(false)).Body;
    }

    public sealed class AirtimeService
    {
        private readonly CoopFinNetworkClient _c;
        internal AirtimeService(CoopFinNetworkClient c) { _c = c; }
        public Task<JsonObject> OperatorsAsync(string country, string? phone = null) => _c.RequestAsync("GET", "/airtime/operators", Q(("country", country), ("phone", phone)));
        /// <summary>Sends a top-up. Pass a unique "reference" (idempotency).</summary>
        public Task<JsonObject> SendAsync(object parameters) => _c.RequestAsync("POST", "/airtime/send", null, parameters);
        public Task<JsonObject> StatusAsync(string? reference = null) => _c.RequestAsync("GET", "/airtime/status", Q(("ref", reference)));
    }

    public sealed class WalletService
    {
        private readonly CoopFinNetworkClient _c;
        internal WalletService(CoopFinNetworkClient c) { _c = c; }
        public Task<JsonObject> BalanceAsync() => _c.RequestAsync("GET", "/wallet/get_balance");
    }
}
