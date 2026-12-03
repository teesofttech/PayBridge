using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using PayBridge.SDK.Application.Dtos;
using PayBridge.SDK.Dtos.Webhooks;
using PayBridge.SDK.Enums;
using PayBridge.SDK.Services;
using Xunit;

namespace PayBridge.SDK.Test.Unit;

[Trait("Category", "Unit")]
public sealed class OzowWebhookSignatureTests
{
    private static readonly byte[] SigningKey = Encoding.UTF8.GetBytes("ozow-test-signing-key-32-bytes!!");
    private static readonly string WebhookSecret = $"whsec_{Convert.ToBase64String(SigningKey)}";
    private static readonly byte[] RawBody = Encoding.UTF8.GetBytes(
        """{"type":"transaction.complete","data":{"TransactionReference":"REF_123"}}""");
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_750_000_000);
    private const string MessageId = "msg_2b7Ozow";

    private static WebhookSignatureVerifier CreateVerifier(string? secret = null) =>
        new(
            new PaymentGatewayConfig { Ozow = new OzowConfig { WebhookSecret = secret ?? WebhookSecret } },
            new FixedTimeProvider(Now));

    private static string Sign(string messageId, string timestamp, byte[] body, byte[]? key = null)
    {
        var signed = Encoding.UTF8.GetBytes($"{messageId}.{timestamp}.").Concat(body).ToArray();
        return Convert.ToBase64String(HMACSHA256.HashData(key ?? SigningKey, signed));
    }

    private static WebhookVerificationRequest CreateRequest(byte[] body, params (string Name, string Value)[] headers) =>
        new(
            PaymentGatewayType.Ozow,
            body,
            headers.ToDictionary(item => item.Name, item => item.Value, StringComparer.OrdinalIgnoreCase),
            "POST",
            "https://example.test/api/webhook/Ozow");

    private static WebhookVerificationRequest SignedRequest(
        byte[]? body = null,
        DateTimeOffset? signedAt = null,
        string? signatureHeader = null)
    {
        var timestamp = (signedAt ?? Now).ToUnixTimeSeconds().ToString();
        var signature = signatureHeader ?? $"v1,{Sign(MessageId, timestamp, RawBody)}";
        return CreateRequest(
            body ?? RawBody,
            ("svix-id", MessageId),
            ("svix-timestamp", timestamp),
            ("svix-signature", signature));
    }

    [Fact]
    public void Verify_AcceptsValidSignature()
    {
        CreateVerifier().Verify(SignedRequest()).IsValid.Should().BeTrue();
    }

    [Fact]
    public void Verify_AcceptsSecretWithoutWhsecPrefix()
    {
        CreateVerifier(Convert.ToBase64String(SigningKey)).Verify(SignedRequest()).IsValid.Should().BeTrue();
    }

    [Fact]
    public void Verify_AcceptsAnyValidV1SignatureInHeader()
    {
        var timestamp = Now.ToUnixTimeSeconds().ToString();
        var header = $"v1,{Convert.ToBase64String(new byte[32])} v1a,ignored v1,{Sign(MessageId, timestamp, RawBody)}";

        CreateVerifier().Verify(SignedRequest(signatureHeader: header)).IsValid.Should().BeTrue();
    }

    [Fact]
    public void Verify_RejectsBodyChangedAfterSigning()
    {
        var tampered = Encoding.UTF8.GetBytes(
            """{"type":"transaction.complete","data":{"TransactionReference":"REF_999"}}""");

        var result = CreateVerifier().Verify(SignedRequest(body: tampered));

        result.IsValid.Should().BeFalse();
        result.FailureReason.Should().Be(WebhookVerificationFailure.InvalidSignature);
    }

    [Fact]
    public void Verify_RejectsSignatureMadeWithDifferentKey()
    {
        var timestamp = Now.ToUnixTimeSeconds().ToString();
        var otherKey = Encoding.UTF8.GetBytes("another-signing-key-of-32-bytes!");
        var header = $"v1,{Sign(MessageId, timestamp, RawBody, otherKey)}";

        var result = CreateVerifier().Verify(SignedRequest(signatureHeader: header));

        result.FailureReason.Should().Be(WebhookVerificationFailure.InvalidSignature);
    }

    [Fact]
    public void Verify_RejectsTimestampOutsideTolerance()
    {
        var result = CreateVerifier().Verify(SignedRequest(signedAt: Now.AddHours(-1)));

        result.IsValid.Should().BeFalse();
        result.FailureReason.Should().Be(WebhookVerificationFailure.TimestampOutsideTolerance);
    }

    [Fact]
    public void Verify_RejectsMissingSvixHeaders()
    {
        var result = CreateVerifier().Verify(CreateRequest(RawBody, ("svix-id", MessageId)));

        result.FailureReason.Should().Be(WebhookVerificationFailure.MissingSignature);
    }

    [Fact]
    public void Verify_RejectsNonNumericTimestamp()
    {
        var result = CreateVerifier().Verify(CreateRequest(
            RawBody,
            ("svix-id", MessageId),
            ("svix-timestamp", "yesterday"),
            ("svix-signature", "v1,abc")));

        result.FailureReason.Should().Be(WebhookVerificationFailure.MalformedSignature);
    }

    [Fact]
    public void Verify_RejectsMalformedSignatureWithoutThrowing()
    {
        var result = CreateVerifier().Verify(SignedRequest(signatureHeader: "v1,not-base64!!"));

        result.FailureReason.Should().Be(WebhookVerificationFailure.InvalidSignature);
    }

    [Theory]
    [InlineData("")]
    [InlineData("whsec_not-base64!!")]
    public void Verify_ReportsMissingConfiguration_ForUnusableSecret(string secret)
    {
        var verifier = new WebhookSignatureVerifier(
            new PaymentGatewayConfig { Ozow = new OzowConfig { WebhookSecret = secret } },
            new FixedTimeProvider(Now));

        verifier.Verify(SignedRequest()).FailureReason.Should().Be(WebhookVerificationFailure.MissingConfiguration);
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
