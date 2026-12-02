using BHMHockey.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace BHMHockey.Api.Services;

/// <summary>
/// Makes changes to one game's roster take turns.
///
/// Whether a spot is open is decided by counting the roster and then writing
/// to it. Two requests doing that at the same moment can both count the same
/// last open spot and both take it. Holding this lock from before the count
/// until the write is committed means the second request counts only after the
/// first has finished, so it sees the spot gone.
///
/// The lock is a row lock on the game (SELECT ... FOR UPDATE) inside a
/// transaction, so it is released on commit, rollback or a dropped connection,
/// and games do not wait on each other. Everything read after acquiring it is
/// current. Dispose without committing rolls the work back.
///
/// On a database that is not relational (the in-memory one the tests use)
/// there is nothing to lock and this does nothing.
/// </summary>
public sealed class EventRosterLock : IAsyncDisposable
{
    private readonly IDbContextTransaction? _transaction;

    private EventRosterLock(IDbContextTransaction? transaction) => _transaction = transaction;

    public static async Task<EventRosterLock> AcquireAsync(AppDbContext context, Guid eventId)
    {
        if (!context.Database.IsRelational())
        {
            return new EventRosterLock(null);
        }

        // Inside someone else's transaction: take the lock there and let its
        // owner decide when to commit
        var owned = context.Database.CurrentTransaction == null
            ? await context.Database.BeginTransactionAsync()
            : null;
        try
        {
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM \"Events\" WHERE \"Id\" = {eventId} FOR UPDATE");
        }
        catch
        {
            if (owned != null) await owned.DisposeAsync();
            throw;
        }

        return new EventRosterLock(owned);
    }

    public Task CommitAsync() => _transaction?.CommitAsync() ?? Task.CompletedTask;

    public Task RollbackAsync() => _transaction?.RollbackAsync() ?? Task.CompletedTask;

    public ValueTask DisposeAsync() => _transaction?.DisposeAsync() ?? ValueTask.CompletedTask;
}
