namespace StoreBilling.Stripe;

/// <summary>The shape check of Stripe object IDs: <c>^[a-z]+_[A-Za-z0-9_]+$</c>, at most 255 characters.</summary>
internal static class StripeIds
{
    public const int MaxLength = 255;

    public static bool IsValid(string? id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > MaxLength)
        {
            return false;
        }

        var i = 0;
        while (i < id.Length && id[i] is >= 'a' and <= 'z')
        {
            i++;
        }

        if (i == 0 || i >= id.Length - 1 || id[i] != '_')
        {
            return false;
        }

        for (i++; i < id.Length; i++)
        {
            if (!(char.IsAsciiLetterOrDigit(id[i]) || id[i] == '_'))
            {
                return false;
            }
        }

        return true;
    }
}
