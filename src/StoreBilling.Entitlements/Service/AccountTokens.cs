namespace StoreBilling.Entitlements;

/// <summary>The one account token rule for every store.</summary>
internal static class AccountTokens
{
    /// <summary>
    /// Compares the account token of a snapshot with the token of a subject. Two UUIDs compare as
    /// <see cref="Guid"/> values (the letter case does not matter); two other values compare ordinal;
    /// one UUID and one other value never match.
    /// </summary>
    /// <returns>
    /// <see langword="null"/> when the tokens match; <see cref="ApplyOutcome.AccountTokenMissing"/> when
    /// one is null or empty; else <see cref="ApplyOutcome.AccountTokenMismatch"/>.
    /// </returns>
    public static ApplyOutcome? Check(string? snapshotToken, string? subjectToken)
    {
        if (string.IsNullOrEmpty(snapshotToken) || string.IsNullOrEmpty(subjectToken))
        {
            return ApplyOutcome.AccountTokenMissing;
        }

        var snapshotIsUuid = Guid.TryParse(snapshotToken, out var snapshotUuid);
        var subjectIsUuid = Guid.TryParse(subjectToken, out var subjectUuid);
        var match = snapshotIsUuid && subjectIsUuid
            ? snapshotUuid == subjectUuid
            : !snapshotIsUuid && !subjectIsUuid && string.Equals(snapshotToken, subjectToken, StringComparison.Ordinal);
        return match ? null : ApplyOutcome.AccountTokenMismatch;
    }
}
