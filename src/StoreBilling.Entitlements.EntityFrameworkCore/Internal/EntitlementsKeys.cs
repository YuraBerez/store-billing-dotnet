using System.Runtime.CompilerServices;

namespace StoreBilling.Entitlements.EntityFrameworkCore;

/// <summary>
/// The rule for the key values on all databases: a store key, a subject type or a subject ID must
/// not end with a space. SQL Server ignores trailing spaces when it compares text, so
/// <c>"alice "</c> would read and write the grants of <c>"alice"</c>. The rule is the same on every
/// database, so a host can change the database without a change in behavior.
/// </summary>
internal static class EntitlementsKeys
{
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="value"/> ends with a space.</exception>
    public static void Check(string value, [CallerArgumentExpression(nameof(value))] string? paramName = null)
    {
        ArgumentNullException.ThrowIfNull(value, paramName);
        if (value.Length > 0 && value[^1] == ' ')
        {
            throw new ArgumentException("A store key, a subject type or a subject ID must not end with a space.", paramName);
        }
    }

    /// <exception cref="ArgumentNullException"><paramref name="subject"/>, its type or its ID is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The type or the ID ends with a space.</exception>
    public static void Check(EntitlementSubject subject, [CallerArgumentExpression(nameof(subject))] string? paramName = null)
    {
        ArgumentNullException.ThrowIfNull(subject, paramName);
        Check(subject.Type, paramName);
        Check(subject.Id, paramName);
    }
}
