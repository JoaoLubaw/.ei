using Microsoft.EntityFrameworkCore;
using Pontuei.Api.Data;

namespace Pontuei.Api.Repositories;

public class BaseRepository
{
    protected readonly PontueiDbContext _dbContext;

    public BaseRepository(PontueiDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    /// <summary>
    /// Starts tracking <paramref name="entity"/> only when it is detached.
    /// <para>
    /// Never call <c>DbContext.Attach</c> directly on an entity that may already be tracked:
    /// for an entity in the <c>Added</c> state it resets the state to <c>Unchanged</c>,
    /// turning the pending INSERT into an UPDATE of a row that doesn't exist
    /// (<c>DbUpdateConcurrencyException</c> on commit).
    /// </para>
    /// </summary>
    protected void EnsureTracked<TEntity>(TEntity entity) where TEntity : class
    {
        if (_dbContext.Entry(entity).State == EntityState.Detached)
        {
            _dbContext.Attach(entity);
        }
    }
}
