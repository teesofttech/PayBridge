# PayBridge.SDK

Accept payments in ASP.NET Core through a common interface for Paystack,
Flutterwave, Stripe and other payment gateways. Create payments, verify their
status and request refunds where the provider supports them.

[Documentation](https://teesofttech.github.io/PayBridge/) ·
[NuGet](https://www.nuget.org/packages/PayBridge.SDK/2.0.0) ·
[v2.0.0 release](https://github.com/teesofttech/PayBridge/releases/tag/v2.0.0)

## Install

Run this from your ASP.NET Core project folder:

```bash
dotnet add package PayBridge.SDK --version 2.0.0
```

v2.0.0 requires .NET 10 and uses EF Core 10 for persistence. If you still
target .NET 8, use [PayBridge.SDK 1.2.0](https://www.nuget.org/packages/PayBridge.SDK/1.2.0).
If you’re upgrading an existing integration, follow the
[v2 upgrade guide](https://teesofttech.github.io/PayBridge/upgrade-to-v2/).

## Try your first payment

The [Quick Start](https://teesofttech.github.io/PayBridge/quickstart/) shows how to
run a small ASP.NET Core app that creates and verifies a mock payment. It uses
in-memory SQLite and needs no provider credentials or external database.

For a real sandbox integration, follow the
[example API](PayBridge.SDK.Example/README.md) to configure a gateway and store
your credentials in user secrets or a managed secret store.

## What you can build

- **Payments and refunds.** Use the common payment interface across gateways.
  Check the [gateway capability matrix](https://teesofttech.github.io/PayBridge/gateway-capability-matrix/)
  for supported operations, sandbox evidence and webhook support.
- **Gateway routing.** Use
  [automatic routing](https://teesofttech.github.io/PayBridge/automatic-gateway-routing/)
  to select an enabled gateway from your configuration.
- **Payment storage.** The built-in repository supports SQL Server, PostgreSQL and
  MySQL 8 or later. The bundled migrations target SQL Server. See the
  [database integration guide](https://teesofttech.github.io/PayBridge/integration-testing/).
- **Webhook handling.** Review
  [webhook security](https://teesofttech.github.io/PayBridge/webhook-security/)
  and [payment idempotency](https://teesofttech.github.io/PayBridge/payment-idempotency/)
  before processing real payments.

Find more integration examples in the
[API cookbook](https://teesofttech.github.io/PayBridge/api-cookbook/).

## Contributing

See the [contributing guide](CONTRIBUTING.md) for the project workflow, or
[open an issue](https://github.com/teesofttech/PayBridge/issues) to report a
problem or suggest an improvement.

## Licence

PayBridge is available under the [MIT licence](LICENSE).
