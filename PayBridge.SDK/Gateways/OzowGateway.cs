using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using PayBridge.SDK.Application.Dtos;
using PayBridge.SDK.Application.Dtos.Request;
using PayBridge.SDK.Constants;
using PayBridge.SDK.Dtos.Request;
using PayBridge.SDK.Dtos.Response;
using PayBridge.SDK.Enums;
using PayBridge.SDK.Exceptions;
using PayBridge.SDK.Interfaces;

namespace PayBridge.SDK;

/// <summary>
/// Ozow One API hosted checkout gateway. Ozow's hosted payment flow supports ZAR.
/// </summary>
public sealed class OzowGateway : IPaymentGateway
{
    private const string LiveBaseUrl = "https://one.ozow.com/v1";
    private const string SandboxBaseUrl = "https://stagingone.ozow.com/v1";
    private readonly PaymentGatewayConfig _config;
    private readonly HttpClient _httpClient;
    private readonly ILogger<OzowGateway> _logger;
    private readonly SemaphoreSlim _tokenLock = new(1, 1);
    private string? _paymentToken;
    private DateTimeOffset _paymentTokenExpiresAt;
    private string? _refundToken;
    private DateTimeOffset _refundTokenExpiresAt;

    public OzowGateway(
        PaymentGatewayConfig config,
        IHttpClientFactory httpClientFactory,
        ILogger<OzowGateway> logger)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _httpClient = (httpClientFactory ?? throw new ArgumentNullException(nameof(httpClientFactory)))
            .CreateClient(nameof(OzowGateway));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public PaymentGatewayType GatewayType => PaymentGatewayType.Ozow;

    private string BaseUrl => _config.Ozow.IsSandbox ? SandboxBaseUrl : LiveBaseUrl;

    public async Task<PaymentResponse> CreatePaymentAsync(PaymentRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!string.Equals(request.Currency, "ZAR", StringComparison.OrdinalIgnoreCase))
        {
            return new PaymentResponse
            {
                Success = false,
                Status = PaymentStatus.Failed,
                Message = "Ozow One API hosted checkout only supports ZAR."
            };
        }

        if (request.Amount <= 0 || string.IsNullOrWhiteSpace(request.RedirectUrl))
        {
            return new PaymentResponse
            {
                Success = false,
                Status = PaymentStatus.Failed,
                Message = "A positive payment amount and return URL are required."
            };
        }

        var merchantReference = $"{GatewayReferencePrefixes.Ozow}{DateTimeOffset.UtcNow:yyyyMMdd}{Guid.NewGuid():N}";
        var payload = new
        {
            siteCode = _config.Ozow.SiteCode,
            amount = new { currency = "ZAR", value = request.Amount },
            merchantReference,
            beneficiaryReference = merchantReference[^20..],
            expireAt = DateTimeOffset.UtcNow.AddMinutes(30).ToString("O", CultureInfo.InvariantCulture),
            returnUrl = request.RedirectUrl
        };

        try
        {
            using var message = await CreateAuthorizedRequestAsync(
                HttpMethod.Post,
                "payments",
                "payments",
                JsonSerializer.Serialize(payload));
            message.Headers.TryAddWithoutValidation(
                "Idempotency-Key",
                string.IsNullOrWhiteSpace(request.IdempotencyKey) ? merchantReference : request.IdempotencyKey);
            using var response = await _httpClient.SendAsync(message);
            var body = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Ozow payment request failed with HTTP {StatusCode}", response.StatusCode);
                return new PaymentResponse
                {
                    Success = false,
                    TransactionReference = merchantReference,
                    Status = PaymentStatus.Failed,
                    Message = $"Ozow payment initiation failed: {response.StatusCode}"
                };
            }

            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            var id = GetString(root, "id");
            var checkoutUrl = GetString(root, "redirectUrl");
            if (string.IsNullOrWhiteSpace(id) || !Uri.TryCreate(checkoutUrl, UriKind.Absolute, out _))
            {
                return new PaymentResponse
                {
                    Success = false,
                    TransactionReference = merchantReference,
                    Status = PaymentStatus.Failed,
                    Message = "Ozow returned an incomplete payment response."
                };
            }

            return new PaymentResponse
            {
                Success = true,
                TransactionReference = merchantReference,
                CheckoutUrl = checkoutUrl!,
                Status = PaymentStatus.Pending,
                Message = "Ozow hosted checkout created. Verify the payment or process its signed webhook before fulfilling the order.",
                GatewayResponse = new Dictionary<string, string>
                {
                    ["paymentId"] = id,
                    ["status"] = GetString(root, "status") ?? "Created"
                }
            };
        }
        catch (Exception ex) when (ex is not PaymentGatewayException)
        {
            _logger.LogError(ex, "Error creating Ozow payment request");
            throw new PaymentGatewayException("Failed to initiate Ozow payment", ex);
        }
    }

    public async Task<VerificationResponse> VerifyPaymentAsync(string transactionReference)
    {
        if (!TryGetReferenceDate(transactionReference, out var date))
        {
            return FailedVerification(transactionReference, "The Ozow merchant reference is invalid or does not contain a creation date.");
        }

        try
        {
            var transaction = await FindTransactionAsync(transactionReference, date, "payments");
            if (transaction is null)
            {
                return new VerificationResponse
                {
                    TransactionReference = transactionReference,
                    Status = PaymentStatus.Pending,
                    Message = "Ozow has not returned a transaction for this payment yet."
                };
            }

            return ToVerification(transactionReference, transaction.Value);
        }
        catch (Exception ex) when (ex is not PaymentGatewayException)
        {
            _logger.LogError(ex, "Error verifying Ozow payment {Reference}", transactionReference);
            throw new PaymentGatewayException("Failed to verify Ozow payment", ex);
        }
    }

    public async Task<RefundResponse> RefundPaymentAsync(RefundRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Amount <= 0 || !TryGetReferenceDate(request.TransactionReference, out var date))
        {
            return new RefundResponse
            {
                TransactionReference = request.TransactionReference,
                Amount = request.Amount,
                Status = PaymentStatus.Failed,
                Message = "A positive refund amount and a valid Ozow merchant reference are required."
            };
        }

        try
        {
            var transaction = await FindTransactionAsync(request.TransactionReference, date, "payments");
            if (transaction is null || !string.Equals(GetString(transaction.Value, "status"), "Successful", StringComparison.OrdinalIgnoreCase))
            {
                return new RefundResponse
                {
                    TransactionReference = request.TransactionReference,
                    Amount = request.Amount,
                    Status = PaymentStatus.Failed,
                    Message = "Ozow only accepts refunds for successful transactions."
                };
            }

            var transactionId = GetString(transaction.Value, "id");
            var currency = GetString(transaction.Value, "amount", "currency") ?? "ZAR";
            var payload = new[]
            {
                new
                {
                    transactionId,
                    amount = new { currency, value = request.Amount },
                    reason = string.IsNullOrWhiteSpace(request.Reason) ? "Customer request" : request.Reason,
                    realTimePayment = false
                }
            };

            using var message = await CreateAuthorizedRequestAsync(
                HttpMethod.Post,
                "refunds",
                "refunds",
                JsonSerializer.Serialize(payload));
            message.Headers.TryAddWithoutValidation(
                "Idempotency-Key",
                // A fixed default key would make Ozow treat a second partial refund as a
                // duplicate of the first. Without a caller key, each call is a new refund.
                string.IsNullOrWhiteSpace(request.IdempotencyKey)
                    ? $"{request.TransactionReference}-refund-{Guid.NewGuid():N}"
                    : request.IdempotencyKey);

            using var response = await _httpClient.SendAsync(message);
            var body = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Ozow refund request failed with HTTP {StatusCode}", response.StatusCode);
                return new RefundResponse
                {
                    TransactionReference = request.TransactionReference,
                    Amount = request.Amount,
                    Status = PaymentStatus.Failed,
                    Message = $"Ozow refund request failed: {response.StatusCode}"
                };
            }

            using var document = JsonDocument.Parse(body);
            var refund = document.RootElement.ValueKind == JsonValueKind.Array && document.RootElement.GetArrayLength() > 0
                ? document.RootElement[0]
                : document.RootElement;
            var refundStatus = GetString(refund, "status");
            var status = MapRefundStatus(refundStatus);
            DateTime.TryParse(GetString(refund, "completed") ?? GetString(refund, "requested"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var refundDate);
            return new RefundResponse
            {
                Success = status is PaymentStatus.Pending or PaymentStatus.Refunded,
                RefundReference = GetString(refund, "id") ?? string.Empty,
                TransactionReference = request.TransactionReference,
                Amount = request.Amount,
                Status = status,
                RefundDate = refundDate,
                Message = $"Ozow refund status: {refundStatus ?? "unknown"}"
            };
        }
        catch (Exception ex) when (ex is not PaymentGatewayException)
        {
            _logger.LogError(ex, "Error refunding Ozow payment {Reference}", request.TransactionReference);
            throw new PaymentGatewayException("Failed to refund Ozow payment", ex);
        }
    }

    private async Task<JsonElement?> FindTransactionAsync(string merchantReference, DateOnly date, string scope)
    {
        var from = date.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var to = date.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var page = 0;
        var totalPages = 1;
        while (page < totalPages)
        {
            var path = $"transactions?fromDate={from}&toDate={to}&siteCode={Uri.EscapeDataString(_config.Ozow.SiteCode)}&limit=50&offset={page * 50}";
            using var message = await CreateAuthorizedRequestAsync(HttpMethod.Get, path, scope);
            using var response = await _httpClient.SendAsync(message);
            var body = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
            {
                throw new PaymentGatewayException($"Ozow transaction lookup failed: {response.StatusCode}");
            }

            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in results.EnumerateArray())
                {
                    if (string.Equals(GetString(item, "merchantReference"), merchantReference, StringComparison.Ordinal))
                    {
                        return item.Clone();
                    }
                }
            }

            totalPages = root.TryGetProperty("meta", out var meta) && meta.TryGetProperty("totalPages", out var pages)
                ? Math.Max(1, pages.GetInt32())
                : page + 1;
            page++;
        }

        return null;
    }

    private VerificationResponse ToVerification(string reference, JsonElement transaction)
    {
        var statusText = GetString(transaction, "status");
        decimal.TryParse(GetString(transaction, "amount", "value"), NumberStyles.Number, CultureInfo.InvariantCulture, out var amount);
        DateTime.TryParse(GetString(transaction, "completedDate") ?? GetString(transaction, "createdDate"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var paymentDate);
        var status = MapTransactionStatus(statusText);
        return new VerificationResponse
        {
            Success = status == PaymentStatus.Successful,
            TransactionReference = reference,
            Amount = amount,
            Currency = GetString(transaction, "amount", "currency") ?? "ZAR",
            PaymentDate = paymentDate,
            Status = status,
            Message = $"Ozow transaction status: {statusText ?? "unknown"}",
            GatewayResponse = new Dictionary<string, string> { ["transactionId"] = GetString(transaction, "id") ?? string.Empty }
        };
    }

    private async Task<HttpRequestMessage> CreateAuthorizedRequestAsync(HttpMethod method, string path, string scope, string? json = null)
    {
        var token = await GetAccessTokenAsync(scope);
        var message = new HttpRequestMessage(method, $"{BaseUrl}/{path}");
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (json is not null)
        {
            message.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        return message;
    }

    private async Task<string> GetAccessTokenAsync(string scope)
    {
        await _tokenLock.WaitAsync();
        try
        {
            var now = DateTimeOffset.UtcNow;
            var isRefund = scope == "refunds";
            var cachedToken = isRefund ? _refundToken : _paymentToken;
            var cachedExpiry = isRefund ? _refundTokenExpiresAt : _paymentTokenExpiresAt;
            if (!string.IsNullOrEmpty(cachedToken) && cachedExpiry > now.AddMinutes(1))
            {
                return cachedToken;
            }

            var tokenUrl = BaseUrl.Replace("/v1", "/v1/token", StringComparison.Ordinal);
            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = _config.Ozow.ClientId,
                ["client_secret"] = _config.Ozow.ClientSecret,
                ["scope"] = scope,
                ["grant_type"] = "client_credentials"
            });
            using var response = await _httpClient.PostAsync(tokenUrl, content);
            var body = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
            {
                throw new PaymentGatewayException($"Ozow authentication failed: {response.StatusCode}");
            }

            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            var token = GetString(root, "access_token");
            if (string.IsNullOrWhiteSpace(token))
            {
                throw new PaymentGatewayException("Ozow authentication response did not include an access token.");
            }

            var expiresIn = int.TryParse(GetString(root, "expires_in"), out var seconds) ? seconds : 300;
            var expiry = now.AddSeconds(Math.Max(60, expiresIn));
            if (isRefund)
            {
                _refundToken = token;
                _refundTokenExpiresAt = expiry;
            }
            else
            {
                _paymentToken = token;
                _paymentTokenExpiresAt = expiry;
            }

            return token;
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    private static bool TryGetReferenceDate(string? reference, out DateOnly date)
    {
        date = default;
        var prefix = GatewayReferencePrefixes.Ozow;
        if (reference is null || reference.Length < prefix.Length + 8 ||
            !reference.StartsWith(prefix, StringComparison.Ordinal) ||
            !DateTime.TryParseExact(reference.Substring(prefix.Length, 8), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDate))
        {
            return false;
        }

        date = DateOnly.FromDateTime(parsedDate);
        return true;
    }

    private static VerificationResponse FailedVerification(string reference, string message) => new()
    {
        TransactionReference = reference,
        Status = PaymentStatus.Failed,
        Message = message
    };

    private static PaymentStatus MapTransactionStatus(string? status) => status?.ToLowerInvariant() switch
    {
        "successful" => PaymentStatus.Successful,
        "error" => PaymentStatus.Failed,
        "refunded" => PaymentStatus.Refunded,
        "incomplete" => PaymentStatus.Cancelled,
        _ => PaymentStatus.Pending
    };

    private static PaymentStatus MapRefundStatus(string? status) => status?.ToLowerInvariant() switch
    {
        "complete" => PaymentStatus.Refunded,
        "failed" or "cancelled" or "returned" => PaymentStatus.Failed,
        _ => PaymentStatus.Pending
    };

    private static string? GetString(JsonElement element, params string[] path)
    {
        foreach (var segment in path)
        {
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(segment, out element))
            {
                return null;
            }
        }

        return element.ValueKind is JsonValueKind.String or JsonValueKind.Number
            ? element.ToString()
            : null;
    }
}
