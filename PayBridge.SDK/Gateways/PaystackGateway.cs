using System.Globalization;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PayBridge.SDK.Application.Dtos;
using PayBridge.SDK.Application.Dtos.Request;
using PayBridge.SDK.Dtos.Request;
using PayBridge.SDK.Dtos.Response;
using PayBridge.SDK.Enums;
using PayBridge.SDK.Interfaces;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace PayBridge.SDK;
public class PaystackGateway : IPaymentGateway
{
    private readonly PaymentGatewayConfig _config;
    private readonly HttpClient _httpClient;
    private readonly ILogger<PaystackGateway> _logger;
    private static readonly Uri BaseAddress = new("https://api.paystack.co");
    private static readonly JsonSerializerOptions RequestJsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public PaymentGatewayType GatewayType => PaymentGatewayType.Paystack;

    public PaystackGateway(IOptions<PaymentGatewayConfig> config, ILogger<PaystackGateway> logger)
        : this(config, logger, new HttpClient())
    {
    }

    public PaystackGateway(
        IOptions<PaymentGatewayConfig> config,
        ILogger<PaystackGateway> logger,
        IHttpClientFactory clientFactory)
        : this(config, logger, clientFactory.CreateClient())
    {
    }

    private PaystackGateway(
        IOptions<PaymentGatewayConfig> config,
        ILogger<PaystackGateway> logger,
        HttpClient httpClient)
    {
        _config = config.Value;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        if (string.IsNullOrWhiteSpace(_config.Paystack.SecretKey))
        {
            throw new InvalidOperationException("Paystack secret key is required");
        }

        _httpClient = httpClient;
        _httpClient.BaseAddress = BaseAddress;
        _httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        _httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _config.Paystack.SecretKey);
    }

    public async Task<PaymentResponse> CreatePaymentAsync(PaymentRequest request)
    {
        _logger.LogInformation("Creating Paystack payment");

        try
        {
            // Prepare request payload for Paystack
            var paystackRequest = new
            {
                amount = (int)(request.Amount * 100), // Paystack expects amount in kobo (smallest currency unit)
                email = request.CustomerEmail,
                currency = request.Currency,
                callback_url = string.IsNullOrWhiteSpace(request.RedirectUrl) ? null : request.RedirectUrl,
                metadata = JsonSerializer.Serialize(new
                {
                    custom_fields = new[]
                    {
                        new {

                            display_name = "Customer Name", variable_name = "customer_name", value = request.CustomerName
                        },
                        new {
                            display_name = "Customer Phone", variable_name = "customer_phone", value = request.CustomerPhone
                        }
                    },
                    additional_info = request.Metadata
                }),
                reference = $"PS-{Guid.NewGuid():N}"
            };

            // Serialize and send the request
            using var content = new StringContent(
                JsonSerializer.Serialize(paystackRequest, RequestJsonOptions),
                Encoding.UTF8,
                "application/json");

            using var response = await _httpClient.PostAsync("/transaction/initialize", content);
            var responseBody = await response.Content.ReadAsStringAsync();

            // Parse the response
            using var jsonDocument = JsonDocument.Parse(responseBody);
            var root = jsonDocument.RootElement;

            if (response.IsSuccessStatusCode && root.GetProperty("status").GetBoolean())
            {
                var data = root.GetProperty("data");
                return new PaymentResponse
                {
                    Success = true,
                    TransactionReference = paystackRequest.reference,
                    Message = "Payment initiated successfully",
                    Status = PaymentStatus.Pending,
                    CheckoutUrl = data.GetProperty("authorization_url").GetString() ?? string.Empty,
                    GatewayResponse = new Dictionary<string, string>
                    {
                        { "access_code", data.GetProperty("access_code").GetString() ?? string.Empty }
                    }
                };
            }
            else
            {
                string errorMessage = root.TryGetProperty("message", out var message)
                    ? message.GetString() ?? "Unknown error occurred"
                    : "Unknown error occurred";

                _logger.LogError("Paystack payment initiation failed: {Error}", errorMessage);

                return new PaymentResponse
                {
                    Success = false,
                    Message = errorMessage,
                    Status = PaymentStatus.Failed
                };
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating Paystack payment");
            throw new Exception("Failed to create payment with Paystack", ex);
        }
    }

    public async Task<VerificationResponse> VerifyPaymentAsync(string transactionReference)
    {
        _logger.LogInformation("Verifying Paystack payment: {Reference}", transactionReference);

        try
        {
            using var response = await _httpClient.GetAsync($"/transaction/verify/{Uri.EscapeDataString(transactionReference)}");
            var responseBody = await response.Content.ReadAsStringAsync();

            using var jsonDocument = JsonDocument.Parse(responseBody);
            var root = jsonDocument.RootElement;

            if (response.IsSuccessStatusCode && root.GetProperty("status").GetBoolean())
            {
                var data = root.GetProperty("data");

                var statusStr = data.GetProperty("status").GetString()?.ToLowerInvariant();
                var paymentStatus = statusStr switch
                {
                    "success" => PaymentStatus.Successful,
                    "failed" => PaymentStatus.Failed,
                    "abandoned" => PaymentStatus.Cancelled,
                    "reversed" => PaymentStatus.Refunded,
                    _ => PaymentStatus.Pending
                };

                return new VerificationResponse
                {
                    Success = true,
                    TransactionReference = transactionReference,
                    Message = "Payment verification successful",
                    Status = paymentStatus,
                    Amount = data.GetProperty("amount").GetDecimal() / 100,
                    AmountSettled = data.GetProperty("amount").GetDecimal() / 100,
                    Currency = data.GetProperty("currency").GetString() ?? string.Empty,
                    PaymentDate = data.TryGetProperty("paid_at", out var paidAt) && !string.IsNullOrEmpty(paidAt.GetString())
                        ? DateTime.Parse(paidAt.GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)
                        : DateTime.UtcNow,
                    GatewayResponse = new Dictionary<string, string>
                    {
                        { "channel", data.GetProperty("channel").GetString() ?? string.Empty },
                        { "gateway_response", data.GetProperty("gateway_response").GetString() ?? string.Empty },
                    },
                    PaymentMethod = data.GetProperty("channel").GetString() ?? string.Empty,
                    Fee = data.TryGetProperty("fees", out var fee) && fee.ValueKind == JsonValueKind.Number
                        ? fee.GetDecimal() / 100 : 0,
                    Metadata = data.TryGetProperty("metadata", out var meta) && meta.ValueKind == JsonValueKind.Object
                        && meta.TryGetProperty("additional_info", out var additionalInfo)
                        && additionalInfo.ValueKind == JsonValueKind.Object
                        ? additionalInfo.Deserialize<Dictionary<string, string>>()!
                        : new Dictionary<string, string>()

                };
            }
            else
            {
                string errorMessage = root.TryGetProperty("message", out var message)
                    ? message.GetString() ?? "Unknown error occurred during verification"
                    : "Unknown error occurred during verification";

                _logger.LogError("Paystack verification failed: {Error}", errorMessage);

                return new VerificationResponse
                {
                    Success = false,
                    TransactionReference = transactionReference,
                    Message = errorMessage,
                    Status = PaymentStatus.Failed
                };
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error verifying Paystack payment");
            throw new Exception("Failed to verify payment with Paystack", ex);
        }
    }

    public async Task<RefundResponse> RefundPaymentAsync(RefundRequest request)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(request.Amount);
        _logger.LogInformation("Processing refund for transaction: {Reference}", request.TransactionReference);

        try
        {
            // Prepare refund request for Paystack
            var paystackRequest = new
            {
                transaction = request.TransactionReference,
                amount = request.Amount > 0 ? (int?)(request.Amount * 100) : null,
                merchant_note = request.Reason
            };

            using var content = new StringContent(
                JsonSerializer.Serialize(paystackRequest, RequestJsonOptions),
                Encoding.UTF8,
                "application/json");

            using var response = await _httpClient.PostAsync("/refund", content);
            var responseBody = await response.Content.ReadAsStringAsync();

            using var jsonDocument = JsonDocument.Parse(responseBody);
            var root = jsonDocument.RootElement;

            if (response.IsSuccessStatusCode && root.GetProperty("status").GetBoolean())
            {
                var data = root.GetProperty("data");

                var refundStatus = data.TryGetProperty("status", out var status) ? status.GetString() : null;
                var paymentStatus = refundStatus?.ToLowerInvariant() switch
                {
                    "processed" => PaymentStatus.Refunded,
                    "failed" => PaymentStatus.Failed,
                    _ => PaymentStatus.Pending
                };
                var id = data.GetProperty("id");

                return new RefundResponse
                {
                    Success = paymentStatus != PaymentStatus.Failed,
                    RefundReference = id.ValueKind == JsonValueKind.Number ? id.GetRawText() : id.GetString() ?? string.Empty,
                    Message = root.TryGetProperty("message", out var refundMessage)
                        ? refundMessage.GetString() ?? string.Empty : string.Empty,
                    Amount = data.GetProperty("amount").GetDecimal() / 100,
                    Status = paymentStatus,
                    RefundDate = data.TryGetProperty("created_at", out var createdAt) && createdAt.ValueKind == JsonValueKind.String
                        ? DateTime.Parse(createdAt.GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)
                        : DateTime.UtcNow
                };
            }
            else
            {
                string errorMessage = root.TryGetProperty("message", out var message)
                    ? message.GetString() ?? "Unknown error occurred during refund"
                    : "Unknown error occurred during refund";

                _logger.LogError("Paystack refund failed: {Error}", errorMessage);

                return new RefundResponse
                {
                    Success = false,
                    Message = errorMessage,
                    Status = PaymentStatus.Failed
                };
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error processing Paystack refund");
            throw new Exception("Failed to process refund with Paystack", ex);
        }
    }

}
