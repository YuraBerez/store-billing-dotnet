# ADR-0005: Google Play through an own REST client

Status: ACCEPTED
Date: 2026-12-03

## Context

Google publishes a generated .NET client (`Google.Apis.AndroidPublisher.v3`). It brings its own
HTTP stack instead of `IHttpClientFactory`, uses its own JSON stack, and its types would leak into
our public API through the raw-model layer.

## Options

1. Wrap the generated client.
2. Call the REST endpoints with an own typed client and `System.Text.Json`; use `Google.Apis.Auth`
   for service-account access tokens and for Pub/Sub OIDC token validation.
3. Also implement the Google auth flows ourselves.

## Decision

Option 2. The library calls `purchases.subscriptionsv2`, subscription acknowledgement and the
one-time product purchase endpoints over a typed `HttpClient`, with own source-generated models.
Authentication stays with `Google.Apis.Auth`, because writing OAuth and OIDC validation by hand
adds security risk.

## Consequences

- Our public API has no Google types, and hosts configure HTTP through `IHttpClientFactory`.
- We maintain the models for the endpoints we use.
- `Google.Apis.Auth` pulls in Google's core library and its JSON stack, so the Google Play
  package is not marked AOT-compatible until that changes. Checked with `Google.Apis.Auth`
  1.78.0 (2026-12-03): `Google.Apis.Core` depends on `Newtonsoft.Json`, which uses reflection. Our
  own JSON code is source-generated.
- One-time purchases are read with `purchases.productsv2.getproductpurchasev2`, not
  `purchases.products.get`. The v2 resource returns line items (`productLineItem[]` with
  `productId` and `productOfferDetails`: `purchaseOptionId`, `offerId`, `quantity`,
  `refundableQuantity`, `consumptionState`), `purchaseStateContext.purchaseState`
  (`PURCHASED`, `CANCELLED`, `PENDING`), `acknowledgementState`, `orderId`, `testPurchaseContext`,
  `obfuscatedExternalAccountId` and `obfuscatedExternalProfileId`. `purchases.products.get` is not
  marked deprecated, but it does not model purchase options or several line items.
- `purchases.productsv2` has no acknowledge method. One-time purchases are acknowledged with
  `purchases.products.acknowledge`, subscriptions with `purchases.subscriptions.acknowledge`.
  Confirmed against the discovery document (revision `20261203`): `purchases.subscriptionsv2` and
  `purchases.productsv2` have no acknowledge method, and the two acknowledge methods are not
  deprecated.
- Service account credentials are read with `CredentialFactory.FromJson<ServiceAccountCredential>`.
  `GoogleCredential.FromJson`, `FromStream` and `FromFile` are obsolete in 1.78.0 (they accept any
  credential type).
- `Google.Apis.Auth` uses its own HTTP stack. The library gives it the handler of a named client
  from `IHttpMessageHandlerFactory`, with a 30-second timeout and a single try. Its push token
  check reads an `aud` array as an empty list and then accepts any audience, so the library also
  checks `aud` itself.

## Links

- https://developers.google.com/android-publisher/api-ref/rest/v3/purchases.productsv2
- https://developers.google.com/android-publisher/api-ref/rest/v3/purchases.productsv2/getproductpurchasev2
- https://developers.google.com/android-publisher/api-ref/rest/v3/purchases.products/get
