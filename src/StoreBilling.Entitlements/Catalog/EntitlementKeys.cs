namespace StoreBilling.Entitlements;

/// <summary>The key format of features and entitlements: <c>^[a-z0-9][a-z0-9._-]{0,63}$</c>.</summary>
internal static class EntitlementKeys
{
    public const int MaxLength = 64;

    public static bool IsValid(string? key)
    {
        if (string.IsNullOrEmpty(key) || key.Length > MaxLength || !IsLetterOrDigit(key[0]))
        {
            return false;
        }

        foreach (var c in key)
        {
            if (!IsLetterOrDigit(c) && c is not ('.' or '_' or '-'))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsLetterOrDigit(char c) => c is (>= 'a' and <= 'z') or (>= '0' and <= '9');
}
