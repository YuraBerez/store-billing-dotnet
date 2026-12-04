using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace StoreBilling.Stripe.Serialization;

/// <summary>
/// Reads a Stripe reference field as an ID. Stripe sends the ID as a string, or the full object when
/// the request expands the field; both give the ID. Any other JSON value reads as <see langword="null"/>.
/// </summary>
internal sealed class StripeIdConverter : JsonConverter<string>
{
    public override bool HandleNull => true;

    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.String:
                return reader.GetString();
            case JsonTokenType.StartObject:
                using (var document = JsonDocument.ParseValue(ref reader))
                {
                    return document.RootElement.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String
                        ? id.GetString()
                        : null;
                }

            default:
                reader.Skip();
                return null;
        }
    }

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value);
}

/// <summary>
/// Reads an expandable Stripe field: the full object when the request expanded it, or an object with
/// only the ID when Stripe sent the ID as a string.
/// </summary>
/// <typeparam name="T">The object type.</typeparam>
internal abstract class StripeExpandableConverter<T> : JsonConverter<T>
    where T : class
{
    public override bool HandleNull => true;

    protected abstract JsonTypeInfo<T> TypeInfo { get; }

    public override T? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.String:
                var id = reader.GetString();
                return string.IsNullOrEmpty(id) ? null : FromId(id);
            case JsonTokenType.StartObject:
                return JsonSerializer.Deserialize(ref reader, TypeInfo);
            default:
                reader.Skip();
                return null;
        }
    }

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer, value, TypeInfo);

    protected abstract T FromId(string id);
}

/// <summary>The expandable <c>latest_invoice</c> of a subscription.</summary>
internal sealed class StripeInvoiceConverter : StripeExpandableConverter<StripeInvoice>
{
    protected override JsonTypeInfo<StripeInvoice> TypeInfo => StripeJsonContext.Default.StripeInvoice;

    protected override StripeInvoice FromId(string id) => new() { Id = id };
}

/// <summary>The expandable <c>latest_charge</c> of a PaymentIntent.</summary>
internal sealed class StripeChargeConverter : StripeExpandableConverter<StripeCharge>
{
    protected override JsonTypeInfo<StripeCharge> TypeInfo => StripeJsonContext.Default.StripeCharge;

    protected override StripeCharge FromId(string id) => new() { Id = id };
}
