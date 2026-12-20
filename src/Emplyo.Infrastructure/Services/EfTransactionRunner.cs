using System.Data;
using Emplyo.Application.Common.Interfaces;
using Emplyo.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Emplyo.Infrastructure.Services;

public sealed class EfTransactionRunner : ITransactionRunner
{
    private readonly AppDbContext _db;

    public EfTransactionRunner(AppDbContext db) => _db = db;

    public Task<T> ExecuteAsync<T>(
        Func<CancellationToken, Task<T>> action,
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        CancellationToken ct = default)
    {
        var strategy = _db.Database.CreateExecutionStrategy();
        return strategy.ExecuteAsync(async () =>
        {
            // A retrying execution strategy re-runs the whole delegate. Clear any
            // tracked state from a failed attempt so retries are deterministic.
            _db.ChangeTracker.Clear();
            await using var transaction = await _db.Database.BeginTransactionAsync(isolationLevel, ct);
            try
            {
                var result = await action(ct);
                await transaction.CommitAsync(ct);
                return result;
            }
            catch
            {
                await transaction.RollbackAsync(CancellationToken.None);
                throw;
            }
        });
    }

    public Task ExecuteAsync(
        Func<CancellationToken, Task> action,
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        CancellationToken ct = default)
        => ExecuteAsync(async token =>
        {
            await action(token);
            return true;
        }, isolationLevel, ct);
}
