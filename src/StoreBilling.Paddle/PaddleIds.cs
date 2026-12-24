namespace StoreBilling.Paddle;

internal static class PaddleIds
{
    public const int MaxLength = 100;

    /// <summary>A Paddle ID: a lower case prefix, <c>_</c>, then letters and digits (for example <c>sub_01h…</c>).</summary>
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
            if (!char.IsAsciiLetterOrDigit(id[i]))
            {
                return false;
            }
        }

        return true;
    }
}
