# PayBridge.SDK

Add Paystack, Flutterwave and other payment gateways to ASP.NET Core through
one checkout interface. Create and verify payments, then request refunds where
the provider supports them.

- [Documentation site](https://teesofttech.github.io/PayBridge/)
- [NuGet package](https://www.nuget.org/packages/PayBridge.SDK)
- [GitHub issues](https://github.com/teesofttech/PayBridge/issues)
- [MIT licence](https://github.com/teesofttech/PayBridge/blob/master/LICENSE)

## Getting started

Start with the [NuGet Quick Start](https://teesofttech.github.io/PayBridge/quickstart/).
It runs a small ASP.NET Core app that creates and verifies a mock payment
without provider credentials or an external database.

PayBridge v2 targets .NET 10 and EF Core 10. The published v1.2.0 package
targets .NET 8. Check NuGet for the versions currently available.

For a real sandbox integration, use the
[example API](https://github.com/teesofttech/PayBridge/tree/master/PayBridge.SDK.Example)
and keep provider credentials in user secrets or a managed secret store.

## Features

- **Gateway adapters:** 15 providers share a common payment interface. See the
  [capability matrix](https://teesofttech.github.io/PayBridge/gateway-capability-matrix/)
  for supported operations, webhook signature handling and sandbox evidence.
- **Payment lifecycle:** create and verify payments, with refund requests where
  supported by the provider.
- **Persistence:** the built-in repository supports SQL Server, PostgreSQL and
  MySQL 8 or later. The shipped migration history targets SQL Server; review
  provider-specific migration guidance before upgrading other databases.
- **Security:** webhook signature verification is available for the providers
  listed in the capability matrix. Follow the
  [webhook security guide](https://teesofttech.github.io/PayBridge/webhook-security/)
  before processing callbacks.

## Documentation

- [Quick Start](https://teesofttech.github.io/PayBridge/quickstart/)
- [API cookbook](https://teesofttech.github.io/PayBridge/api-cookbook/)
- [Automatic gateway routing](https://teesofttech.github.io/PayBridge/automatic-gateway-routing/)
- [Gateway capability matrix](https://teesofttech.github.io/PayBridge/gateway-capability-matrix/)
- [Upgrade to v2](https://teesofttech.github.io/PayBridge/upgrade-to-v2/)

## Contributing

Issues and pull requests are welcome. See the
[contributing guide](https://github.com/teesofttech/PayBridge/blob/master/CONTRIBUTING.md)
for the project workflow, or open a
[GitHub issue](https://github.com/teesofttech/PayBridge/issues) to report a
problem or suggest an improvement.

## Licence

PayBridge is released under the [MIT licence](LICENSE).
