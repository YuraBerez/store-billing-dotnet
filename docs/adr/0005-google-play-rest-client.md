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
  package is not marked AOT-compatible until that changes. Verify this when the package is built.
- One-time purchases are read with `purchases.productsv2.getproductpurchasev2`, not
  `purchases.products.get`. The v2 resource returns line items (`productLineItem[]` with
  `productId` and `productOfferDetails`: `purchaseOptionId`, `offerId`, `quantity`,
  `refundableQuantity`, `consumptionState`), `purchaseStateContext.purchaseState`
  (`PURCHASED`, `CANCELLED`, `PENDING`), `acknowledgementState`, `orderId`, `testPurchaseContext`,
  `obfuscatedExternalAccountId` and `obfuscatedExternalProfileId`. `purchases.products.get` is not
  marked deprecated, but it does not model purchase options or several line items.
- `purchases.productsv2` has no acknowledge method. One-time purchases are acknowledged with
  `purchases.products.acknowledge`, subscriptions with `purchases.subscriptions.acknowledge`.
  Confirm both endpoints against the reference when the Google Play package is implemented.

## Links

- https://developers.google.com/android-publisher/api-ref/rest/v3/purchases.productsv2
- https://developers.google.com/android-publisher/api-ref/rest/v3/purchases.productsv2/getproductpurchasev2
- https://developers.google.com/android-publisher/api-ref/rest/v3/purchases.products/get
