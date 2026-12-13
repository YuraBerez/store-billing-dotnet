using System.Transactions;
using Microsoft.EntityFrameworkCore;

namespace StoreBilling.Entitlements.EntityFrameworkCore;

/// <summary>Runs several statements as one atomic step for a database that cannot do it in one statement.</summary>
internal static class EntitlementsTransactions
{
    /// <summary>
    /// Runs <paramref name="work"/> in the host's transaction when there is one
    /// (<c>Database.CurrentTransaction</c> or an ambient <see cref="Transaction"/>). Otherwise it runs it
    /// in a transaction of its own, inside the execution strategy of the context, so that a retry
    /// strategy also accepts it.
    /// </summary>
    public static Task RunAtomicAsync(DbContext context, Func<CancellationToken, Task> work, CancellationToken ct) =>
        RunAtomicAsync(
            context,
            async token =>
            {
                await work(token).ConfigureAwait(false);
                return true;
            },
            ct);

    /// <summary>The same as <see cref="RunAtomicAsync(DbContext, Func{CancellationToken, Task}, CancellationToken)"/>, with a result.</summary>
    public static Task<T> RunAtomicAsync<T>(DbContext context, Func<CancellationToken, Task<T>> work, CancellationToken ct)
    {
        if (context.Database.CurrentTransaction is not null || Transaction.Current is not null)
        {
            return work(ct);
        }

        return context.Database.CreateExecutionStrategy().ExecuteAsync(
            (context, work),
            async (_, state, token) =>
            {
                await using var transaction = await state.context.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                var result = await state.work(token).ConfigureAwait(false);
                await transaction.CommitAsync(token).ConfigureAwait(false);
                return result;
            },
            verifySucceeded: null,
            ct);
    }
}
