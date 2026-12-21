using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using Npgsql.EntityFrameworkCore.PostgreSQL;

namespace LinguaReadApi.Data;

public class LinguaReadNpgsqlRetryingExecutionStrategy : NpgsqlRetryingExecutionStrategy
{
    public LinguaReadNpgsqlRetryingExecutionStrategy(
        ExecutionStrategyDependencies dependencies,
        int maxRetryCount,
        TimeSpan maxRetryDelay,
        ICollection<string>? errorCodesToAdd)
        : base(dependencies, maxRetryCount, maxRetryDelay, errorCodesToAdd)
    {
    }

    public LinguaReadNpgsqlRetryingExecutionStrategy(
        DbContext context,
        int maxRetryCount,
        TimeSpan maxRetryDelay,
        ICollection<string>? errorCodesToAdd)
        : base(context, maxRetryCount, maxRetryDelay, errorCodesToAdd)
    {
    }

    protected override bool ShouldRetryOn(Exception? exception)
    {
        if (exception is null || IsPostgresDiskFull(exception))
        {
            return false;
        }

        return base.ShouldRetryOn(exception);
    }

    internal bool ShouldRetryForTesting(Exception exception) => ShouldRetryOn(exception);

    internal static bool IsPostgresDiskFull(Exception exception)
    {
        var pending = new Stack<Exception>();
        pending.Push(exception);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (current is PostgresException { SqlState: PostgresErrorCodes.DiskFull })
            {
                return true;
            }

            if (current is AggregateException aggregate)
            {
                foreach (var inner in aggregate.InnerExceptions)
                {
                    pending.Push(inner);
                }
            }
            else if (current.InnerException != null)
            {
                pending.Push(current.InnerException);
            }
        }

        return false;
    }
}
