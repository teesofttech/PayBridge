# PayBridge.SDK

Add Paystack, Flutterwave and other gateways to an ASP.NET Core app through
one checkout interface. Create payments, verify their status and request
refunds where supported by the provider.

## Install

PayBridge v2 targets .NET 10.

```bash
dotnet add package PayBridge.SDK --version 2.0.0
```

For a .NET 8 application, see the
[v1.2.0 package](https://www.nuget.org/packages/PayBridge.SDK/1.2.0).
Existing users can read the [v2 upgrade guide](https://teesofttech.github.io/PayBridge/upgrade-to-v2/).

## Try a payment

Start with the [NuGet Quick Start](https://teesofttech.github.io/PayBridge/quickstart/).
Its small ASP.NET Core example creates and verifies a mock payment with
no provider credentials, external database or real charges.

- [Gateway capability matrix](https://teesofttech.github.io/PayBridge/gateway-capability-matrix/)
  lists the adapters, supported operations and sandbox test evidence.
- [Ozow One API guide](https://teesofttech.github.io/PayBridge/ozow/)
  explains Ozow hosted checkout, refunds and signed webhooks.
- [Example API](https://github.com/teesofttech/PayBridge/tree/master/PayBridge.SDK.Example)
  shows provider configuration and integration flows.
- [Webhook security](https://teesofttech.github.io/PayBridge/webhook-security/)
  explains signature verification and replay protection.

## Persistence

`AddDBRepository` registers SQL Server, PostgreSQL or MySQL 8.0 and later.
The local Quick Start uses in-memory SQLite directly with EF Core.
The migration history shipped with the SDK targets SQL Server.
See the [database integration guide](https://teesofttech.github.io/PayBridge/integration-testing/)
for coverage and migration details.

## Support and licence

Report problems in [GitHub Issues](https://github.com/teesofttech/PayBridge/issues).
The SDK is available under the [MIT licence](https://github.com/teesofttech/PayBridge/blob/master/LICENSE).
