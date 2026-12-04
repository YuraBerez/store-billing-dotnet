using System.Globalization;
using System.Text.Json;

namespace StoreBilling.Stripe.Serialization;

/// <summary>
/// Builds a <see cref="StripeEvent"/> from a raw envelope: the same rules for a pushed webhook and for an
/// event read from the API (<c>GET /v1/events</c>).
/// </summary>
internal static class StripeEventReader
{
    // 9999-12-31T23:59:59Z, the last second that DateTimeOffset can hold.
    private const long MaxUnixSeconds = 253402300799;

    /// <summary>
    /// Returns the event, or <see langword="null"/> when the envelope has no valid <c>id</c>, <c>type</c>,
    /// <c>created</c>, <c>livemode</c> or <c>data.object</c>. The shape of <c>data.object</c> never fails
    /// a valid envelope.
    /// </summary>
    public static StripeEvent? Read(StripeEventEnvelope? envelope, out string? account)
    {
        account = envelope?.Account;
        if (envelope is not { Created: { } created, Livemode: { } live, Data.Object: { ValueKind: JsonValueKind.Object } data }
            || !StripeIds.IsValid(envelope.Id)
            || string.IsNullOrEmpty(envelope.Type)
            || created is < 0 or > MaxUnixSeconds)
        {
            return null;
        }

        return new StripeEvent
        {
            Id = envelope.Id!,
            Type = envelope.Type,
            Created = DateTimeOffset.FromUnixTimeSeconds(created),
            Livemode = live,
            ApiVersion = envelope.ApiVersion,
            DataObject = ReadObject(data),
            PreviousAttributes = ReadPrevious(envelope.Data.PreviousAttributes, data),
        };
    }

    private static StripeEventObject ReadObject(JsonElement data)
    {
        // The event is signed and the envelope is valid: the object shape never fails it. Stripe sends
        // objects without an ID (for example the invoice of invoice.upcoming), so a missing or
        // badly shaped ID reads as null.
        var subscription = String(data, "subscription");
        if (subscription is null
            && data.TryGetProperty("parent", out var parent) && parent.ValueKind == JsonValueKind.Object
            && parent.TryGetProperty("subscription_details", out var details) && details.ValueKind == JsonValueKind.Object)
        {
            subscription = String(details, "subscription");
        }

        long? cancelAt = data.TryGetProperty("cancel_at", out var c) && c.ValueKind == JsonValueKind.Number
            && c.TryGetInt64(out var seconds) && seconds is >= 0 and <= MaxUnixSeconds ? seconds : null;

        return new StripeEventObject
        {
            Id = Id(String(data, "id")),
            ObjectType = String(data, "object") is { Length: > 0 } objectType ? objectType : null,
            CustomerId = Id(String(data, "customer")),
            SubscriptionId = Id(subscription),
            PaymentIntentId = Id(String(data, "payment_intent")),
            Status = String(data, "status"),
            Mode = String(data, "mode"),
            PaymentStatus = String(data, "payment_status"),
            BillingReason = String(data, "billing_reason"),
            CancelAtPeriodEnd = data.TryGetProperty("cancel_at_period_end", out var b) && b.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? b.GetBoolean()
                : null,
            CancelAt = cancelAt is { } value ? DateTimeOffset.FromUnixTimeSeconds(value) : null,
        };
    }

    private static StripePreviousAttributes? ReadPrevious(JsonElement? previous, JsonElement data)
    {
        if (previous is not { ValueKind: JsonValueKind.Object } element)
        {
            return null;
        }

        return new StripePreviousAttributes
        {
            Keys = element.EnumerateObject().Select(p => p.Name).ToArray(),
            Status = String(element, "status"),
            PlanChanged = ItemPrices(element) is { } before && ItemPrices(data) is { } after && !before.SequenceEqual(after, StringComparer.Ordinal),
        };
    }

    /// <summary>
    /// The sorted <c>price|quantity</c> pairs of <c>items.data[]</c>, or <see langword="null"/> when
    /// an item has no price or plan ID. Since API version <c>2025-03-31.basil</c> the period fields are
    /// on the items, so <c>items</c> changes on each renewal; only a price or quantity change is a plan change.
    /// </summary>
    private static string[]? ItemPrices(JsonElement owner)
    {
        if (!owner.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Object
            || !items.TryGetProperty("data", out var list) || list.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var pairs = new List<string>();
        foreach (var item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || (RefId(item, "price") ?? RefId(item, "plan")) is not { } price)
            {
                return null;
            }

            var quantity = item.TryGetProperty("quantity", out var q) && q.ValueKind == JsonValueKind.Number && q.TryGetInt64(out var n) ? n : 1;
            pairs.Add(string.Create(CultureInfo.InvariantCulture, $"{price}|{quantity}"));
        }

        pairs.Sort(StringComparer.Ordinal);
        return [.. pairs];
    }

    /// <summary>A reference that is an ID string or an expanded object with an <c>id</c>.</summary>
    private static string? RefId(JsonElement owner, string name) =>
        !owner.TryGetProperty(name, out var value) ? null
        : value.ValueKind == JsonValueKind.Object ? String(value, "id")
        : value.ValueKind == JsonValueKind.String ? value.GetString()
        : null;

    private static string? String(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string? Id(string? id) => StripeIds.IsValid(id) ? id : null;
}
