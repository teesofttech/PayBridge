using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using PayBridge.SDK.Application.Dtos;
using PayBridge.SDK.Application.Dtos.Request;
using PayBridge.SDK.Dtos.Request;
using PayBridge.SDK.Dtos.Response;
using PayBridge.SDK.Enums;
using PayBridge.SDK.Exceptions;
using PayBridge.SDK.Interfaces;

namespace PayBridge.SDK;

/// <summary>
/// MTN Mobile Money Collection API adapter. Request-to-pay is asynchronous and
/// requires the customer to approve the prompt on their mobile device.
/// </summary>
public sealed class MTNMomoGateway : IPaymentGateway
{
    private const string SandboxBaseUrl = "https://sandbox.momodeveloper.mtn.com";
    private const string LiveBaseUrl = "https://momodeveloper.mtn.com";
    private readonly PaymentGatewayConfig _config;
    private readonly HttpClient _httpClient;
    private readonly ILogger<MTNMomoGateway> _logger;
    private readonly SemaphoreSlim _tokenLock = new(1, 1);
    private string? _accessToken;
    private DateTimeOffset _tokenExpiresAt;

    public MTNMomoGateway(
        PaymentGatewayConfig config,
        IHttpClientFactory httpClientFactory,
        ILogger<MTNMomoGateway> logger)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _httpClient = httpClientFactory.CreateClient(nameof(MTNMomoGateway));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public PaymentGatewayType GatewayType => PaymentGatewayType.MtnMomo;

    private string BaseUrl => _config.MtnMomo.IsSandbox ? SandboxBaseUrl : LiveBaseUrl;

    public async Task<PaymentResponse> CreatePaymentAsync(PaymentRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Amount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request.Amount), "Payment amount must be greater than zero.");
        }
        if (string.IsNullOrWhiteSpace(request.Currency))
        {
            throw new ArgumentException("A currency is required for an MTN MoMo payment.", nameof(request));
        }
        if (string.IsNullOrWhiteSpace(request.CustomerPhone))
        {
            throw new ArgumentException("CustomerPhone must contain the payer's MSISDN.", nameof(request));
        }

        try
        {
            var reference = Guid.NewGuid().ToString("D");
            var token = await GetAccessTokenAsync();
            using var message = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/collection/v1_0/requesttopay");
            AddCollectionHeaders(message, token);
            message.Headers.Add("X-Reference-Id", reference);
            if (!string.IsNullOrWhiteSpace(request.WebhookUrl))
            {
                message.Headers.Add("X-Callback-Url", request.WebhookUrl);
            }

            var description = string.IsNullOrWhiteSpace(request.Description) ? "Payment" : request.Description;
            var payload = new
            {
                amount = request.Amount.ToString("0.##", CultureInfo.InvariantCulture),
                currency = request.Currency.Trim().ToUpperInvariant(),
                externalId = reference,
                payer = new { partyIdType = "MSISDN", partyId = request.CustomerPhone.Trim() },
                payerMessage = description,
                payeeNote = description
            };
            message.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

            using var response = await _httpClient.SendAsync(message);
            var responseBody = await response.Content.ReadAsStringAsync();
            if (response.StatusCode != System.Net.HttpStatusCode.Accepted)
            {
                _logger.LogWarning("MTN MoMo request-to-pay was rejected with status {StatusCode}", response.StatusCode);
                return new PaymentResponse
                {
                    Success = false,
                    TransactionReference = reference,
                    Status = PaymentStatus.Failed,
                    Message = $"MTN MoMo payment initiation failed: {response.StatusCode}",
                    GatewayResponse = new Dictionary<string, string> { ["httpStatus"] = ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture) }
                };
            }

            return new PaymentResponse
            {
                Success = true,
                TransactionReference = reference,
                Status = PaymentStatus.Pending,
                Message = "Payment request sent. The customer must approve the prompt on their mobile device.",
                GatewayResponse = new Dictionary<string, string>
                {
                    ["referenceId"] = reference,
                    ["httpStatus"] = ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture),
                    ["response"] = responseBody
                }
            };
        }
        catch (Exception ex) when (ex is not PaymentGatewayException)
        {
            _logger.LogError(ex, "Error initiating MTN MoMo request-to-pay");
            throw new PaymentGatewayException("Failed to initiate MTN MoMo payment", ex);
        }
    }

    public async Task<VerificationResponse> VerifyPaymentAsync(string transactionReference)
    {
        if (!Guid.TryParse(transactionReference, out var reference))
        {
            throw new ArgumentException("MTN MoMo transaction references must be UUIDs.", nameof(transactionReference));
        }

        try
        {
            var token = await GetAccessTokenAsync();
            using var message = new HttpRequestMessage(
                HttpMethod.Get,
                $"{BaseUrl}/collection/v1_0/requesttopay/{reference:D}");
            AddCollectionHeaders(message, token);

            using var response = await _httpClient.SendAsync(message);
            if (!response.IsSuccessStatusCode)
            {
                return new VerificationResponse
                {
                    Success = false,
                    TransactionReference = reference.ToString("D"),
                    Status = PaymentStatus.Failed,
                    Message = $"MTN MoMo verification failed: {response.StatusCode}"
                };
            }

            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var root = document.RootElement;
            var providerStatus = GetString(root, "status") ?? "UNKNOWN";
            var amountText = GetString(root, "amount");
            decimal.TryParse(amountText, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount);
            var currency = GetString(root, "currency") ?? string.Empty;
            var status = providerStatus.ToUpperInvariant() switch
            {
                "SUCCESSFUL" => PaymentStatus.Successful,
                "FAILED" or "REJECTED" => PaymentStatus.Failed,
                "CANCELLED" => PaymentStatus.Cancelled,
                _ => PaymentStatus.Pending
            };

            return new VerificationResponse
            {
                Success = status == PaymentStatus.Successful,
                TransactionReference = reference.ToString("D"),
                Amount = amount,
                Currency = currency,
                Status = status,
                Message = $"MTN MoMo payment status: {providerStatus}",
                PaymentMethod = "Mobile Money",
                Metadata = new Dictionary<string, string> { ["externalId"] = GetString(root, "externalId") ?? string.Empty },
                GatewayResponse = new Dictionary<string, string>
                {
                    ["status"] = providerStatus,
                    ["financialTransactionId"] = GetString(root, "financialTransactionId") ?? string.Empty
                }
            };
        }
        catch (Exception ex) when (ex is not PaymentGatewayException)
        {
            _logger.LogError(ex, "Error verifying MTN MoMo payment {Reference}", transactionReference);
            throw new PaymentGatewayException("Failed to verify MTN MoMo payment", ex);
        }
    }

    public Task<RefundResponse> RefundPaymentAsync(RefundRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        throw new NotSupportedException(
            "MTN MoMo Collection refunds are not supported by this adapter. The public Refund API contract is documented under a separate product and must be confirmed with MTN before implementation.");
    }

    private async Task<string> GetAccessTokenAsync()
    {
        if (!string.IsNullOrEmpty(_accessToken) && DateTimeOffset.UtcNow < _tokenExpiresAt)
        {
            return _accessToken;
        }

        await _tokenLock.WaitAsync();
        try
        {
            if (!string.IsNullOrEmpty(_accessToken) && DateTimeOffset.UtcNow < _tokenExpiresAt)
            {
                return _accessToken;
            }

            using var message = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/collection/token/");
            var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes(
                $"{_config.MtnMomo.ApiUser}:{_config.MtnMomo.ApiKey}"));
            message.Headers.Authorization = new AuthenticationHeaderValue("Basic", credentials);
            message.Headers.Add("Ocp-Apim-Subscription-Key", _config.MtnMomo.CollectionSubscriptionKey);
            message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            using var response = await _httpClient.SendAsync(message);
            if (!response.IsSuccessStatusCode)
            {
                throw new PaymentGatewayException($"MTN MoMo access token request failed: {response.StatusCode}");
            }

            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            _accessToken = GetString(document.RootElement, "access_token")
                ?? throw new PaymentGatewayException("MTN MoMo token response did not contain access_token.");
            var expiresIn = 300;
            if (document.RootElement.TryGetProperty("expires_in", out var expires))
            {
                if (expires.ValueKind == JsonValueKind.Number && expires.TryGetInt32(out var seconds))
                {
                    expiresIn = seconds;
                }
                else if (int.TryParse(expires.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedSeconds))
                {
                    expiresIn = parsedSeconds;
                }
            }
            _tokenExpiresAt = DateTimeOffset.UtcNow.AddSeconds(Math.Max(1, expiresIn - 30));
            return _accessToken;
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    private void AddCollectionHeaders(HttpRequestMessage message, string token)
    {
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        message.Headers.Add("Ocp-Apim-Subscription-Key", _config.MtnMomo.CollectionSubscriptionKey);
        message.Headers.Add("X-Target-Environment", _config.MtnMomo.IsSandbox
            ? "sandbox"
            : _config.MtnMomo.TargetEnvironment);
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    private static string? GetString(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var value))
        {
            return null;
        }

        return value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();
    }
}
