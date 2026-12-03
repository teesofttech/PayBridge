# Gateway Capability Matrix

The matrix records operations visible in the SDK source and the providers
supported by its webhook signature verifier. Merchant account permissions,
country, currency and payment method can affect availability.

See [Automatic gateway routing](automatic-gateway-routing.md) for the SDK's
currency groups and routing rules. Confirm the currencies and payment methods
available on your merchant account with the provider.

| Gateway | Create | Verify | Refund Adapter | Webhook Signature Contract | Auth Pattern |
| --- | --- | --- | --- | --- | --- |
| Paystack | Yes | Yes | Yes | Yes | Bearer secret key + HMAC-SHA512 webhook signature |
| Flutterwave | Yes | Yes | Yes | Yes | Bearer secret key + Base64 HMAC webhook signature |
| Stripe | Yes | Yes | Yes | Yes | Bearer secret key + signed timestamp webhook |
| Checkout.com | Yes | Yes | Yes | Yes | Bearer secret key + webhook signature |
| BenefitPay | Yes | Yes | Yes | No | Merchant ID and API key |
| Knet | Yes | Yes | Yes | No | Transport credentials |
| Monnify | Yes | Yes | Yes | Yes | OAuth2-style secret flow + webhook signature |
| Squad | Yes | Yes | Yes | Yes | Bearer secret key + webhook signature |
| Korapay | Yes | Yes | Yes | Yes | Bearer secret key + data-field signature |
| Interswitch | Yes | Yes | Yes | No | OAuth2 + HMAC request signing |
| Remita | Yes | Yes | Yes | No | Hash-based API credentials |
| OPay | Yes | Yes | Yes | No | HMAC request signing |
| DPO Group | Yes | Yes | Yes | No | XML API token model |
| PawaPay | Yes | Yes | Yes | No | Bearer token |
| PeachPayments | Yes | Yes | Yes | Yes | Bearer AccessToken + signed webhook tuple |
| MTN MoMo | Yes | Yes | No | No | API User and API Key for bearer token + Collection subscription key |
| Ozow | Yes | Yes | Yes | Yes | OAuth2 client credentials + Svix signed webhook |

## Test evidence

- Paystack has mocked create, verify and refund tests, and opt-in sandbox
  tests for checkout and verification. See the
  [Paystack sandbox walkthrough](paystack-sandbox.md) for setup.

- PeachPayments has mocked create, verify and refund tests, plus an opt-in
  sandbox suite.
- MTN MoMo uses the asynchronous Collection request-to-pay flow. Refunds and
  webhook signature verification are not implemented by this adapter.
- Flutterwave has mocked refund tests and an
  [opt-in sandbox refund test](flutterwave-refunds.md#sandbox-verification).
- Sandbox test availability describes the tests included in the repository.
  Consult [Integration testing](integration-testing.md) and GitHub Actions for
  recorded runs. Other rows describe adapter implementation.

## Operational Guidance

### Use explicit provider webhooks when signature contracts exist

- Configure callback paths as /api/webhook/{gateway} and map each provider dashboard to its provider-specific route.

### Do not expose generic public webhooks for unsupported signature-contract providers

- Providers without implemented signature verification should rely on server-to-server verification workflows before state change.

### Refund behavior in production

- Adapter support means the SDK has a refund path.
- Provider-side final status can still be Pending or Failed based on asynchronous processing, entitlement, and transaction state.
