using System.Text;

namespace StoreBilling;

/// <summary>The proof of purchase that a client app sends to the backend.</summary>
/// <param name="Store">The store that sold the purchase.</param>
/// <param name="ProductId">
/// The product identifier the client reports. The client sends it, so it is not trusted. For a
/// subscription, grant access from <see cref="SubscriptionSnapshot.ProductIds"/>, never from this value.
/// </param>
/// <param name="Token">
/// App Store: a signed transaction (JWS) or a transaction ID. Google Play: the purchase token.
/// <see cref="object.ToString"/> does not show it.
/// </param>
public sealed record PurchaseProof(Store Store, string ProductId, string Token)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Store = ").Append(Store)
            .Append(", ProductId = ").Append(ProductId)
            .Append(", Token = ***");
        return true;
    }
}
