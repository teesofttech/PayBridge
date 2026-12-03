# PayBridge documentation

<div class="hero" markdown="1">

PayBridge.SDK v2.0.0 targets .NET 10 and uses EF Core 10 for persistence.

Create and verify payments from ASP.NET Core through a common interface for
Paystack, Flutterwave, Stripe and other gateways.

[Try your first payment](quickstart.md){ .hero__cta }

</div>

## Install PayBridge.SDK

Run this from your ASP.NET Core project folder:

```bash
dotnet add package PayBridge.SDK --version 2.0.0
```

See the [NuGet package](https://www.nuget.org/packages/PayBridge.SDK/2.0.0) or
[GitHub release](https://github.com/teesofttech/PayBridge/releases/tag/v2.0.0).
For .NET 8, use [PayBridge.SDK 1.2.0](https://www.nuget.org/packages/PayBridge.SDK/1.2.0).

## Find the right guide

| What you want to do | Where to start |
| --- | --- |
| Create and verify a mock payment without gateway credentials | [Quick Start](quickstart.md) |
| Upgrade an existing project to .NET 10 and EF Core 10 | [Upgrade to v2](upgrade-to-v2.md) |
| Check which gateways support refunds, webhooks and other operations | [Gateway capability matrix](gateway-capability-matrix.md) |
| Collect a payment with MTN MoMo | [MTN MoMo](mtn-momo.md) |
| Configure and call a real gateway in a sandbox | [API cookbook](api-cookbook.md) and [example API](https://github.com/teesofttech/PayBridge/tree/v2.0.0/PayBridge.SDK.Example) |
| Integrate Ozow's ZAR hosted checkout | [Ozow One API guide](ozow.md) |
| Choose a gateway automatically | [Automatic routing](automatic-gateway-routing.md) |
| Verify callbacks and handle retries safely | [Webhook security](webhook-security.md), [replay protection](webhook-replay-protection.md) and [payment idempotency](payment-idempotency.md) |
| Set up persistence or track refunds | [Integration testing and databases](integration-testing.md) and [refund persistence](refund-persistence.md) |

## Before going live

1. Check which operations and signature checks your gateway supports.
2. Verify payment creation, status checks, callbacks and any refund flows you
   intend to use in a provider sandbox.
3. Store credentials in a server-side secret store and configure webhook
   signature verification, replay protection and payment idempotency.
4. Review migration coverage for your chosen database.

[Report a problem or suggest an improvement](https://github.com/teesofttech/PayBridge/issues).
