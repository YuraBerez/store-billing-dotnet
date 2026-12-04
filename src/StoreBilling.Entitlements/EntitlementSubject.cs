namespace StoreBilling.Entitlements;

/// <summary>
/// Who holds access. <paramref name="Type"/> separates the kinds of subjects in one host (for
/// example "user", "customer" or "device"); <paramref name="Id"/> is the host's own identifier.
/// Both are compared ordinal.
/// </summary>
/// <param name="Type">The kind of subject.</param>
/// <param name="Id">The identifier of the subject in the host.</param>
public sealed record EntitlementSubject(string Type, string Id)
{
    /// <summary>The default subject type, <c>user</c>.</summary>
    public const string DefaultType = "user";

    /// <summary>Returns a subject of type <see cref="DefaultType"/>.</summary>
    /// <param name="id">The user identifier in the host.</param>
    public static EntitlementSubject User(string id) => new(DefaultType, id);
}
