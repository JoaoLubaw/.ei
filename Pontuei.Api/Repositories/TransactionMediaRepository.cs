using Microsoft.EntityFrameworkCore;

using Pontuei.Api.Data;

using Pontuei.Shared.Dtos.Requests;

using Pontuei.Api.Interfaces.Repositories;
using Pontuei.Api.Models;

namespace Pontuei.Api.Repositories;

public class TransactionMediaRepository : BaseRepository, ITransactionMediaRepository
{
    public TransactionMediaRepository(PontueiDbContext dbContext) : base(dbContext)
    {
    }

    /// <summary>
    /// Returns the non-deleted media entry with the given <paramref name="transactionMediaId"/>,
    /// or <c>null</c> when not found.
    /// </summary>
    public async Task<TransactionMedia?> GetByIdAsync(Guid transactionMediaId)
    {
        return await _dbContext.TransactionMedias
            .FirstOrDefaultAsync(tm => tm.TransactionMediaId == transactionMediaId && !tm.IsDeleted);
    }

    /// <summary>
    /// Returns all non-deleted media entries for the given transaction, ordered by
    /// <c>transaction_media_display_order</c> ascending.
    /// </summary>
    public IQueryable<TransactionMedia> GetByTransactionIdAsync(Guid transactionId)
    {
        return _dbContext.TransactionMedias
            .Where(tm => tm.TransactionId == transactionId && !tm.IsDeleted)
            .OrderBy(tm => tm.TransactionMediaDisplayOrder)
            .ThenBy(tm => tm.CreationTime);
    }

    /// <summary>
    /// Persists a new media entry and returns the tracked entity.
    /// </summary>
    public Task<TransactionMedia> CreateAsync(Transaction transaction, UpsertTransactionMediaRequestDto media, string createdBy)
    {
        TransactionMedia transactionMedia = new TransactionMedia
        {
            TransactionId = transaction.TransactionId,
            TransactionMediaFileType = media.TransactionMediaFileType,
            TransactionMediaFileUrl = media.TransactionMediaFileUrl,
            TransactionMediaDisplayOrder = media.TransactionMediaDisplayOrder,
            CreationTime = DateTime.UtcNow,
            CreationUser = createdBy
        };

        _dbContext.TransactionMedias.Add(transactionMedia);

        return Task.FromResult(transactionMedia);
    }

    public Task BatchCreateAsync(Transaction transaction, IEnumerable<UpsertTransactionMediaRequestDto> medias, string createdBy)
    {
        List<TransactionMedia> transactionMedias = medias.Select(media => new TransactionMedia
        {
            TransactionId = transaction.TransactionId,
            TransactionMediaFileType = media.TransactionMediaFileType,
            TransactionMediaFileUrl = media.TransactionMediaFileUrl,
            TransactionMediaDisplayOrder = media.TransactionMediaDisplayOrder,
            CreationTime = DateTime.UtcNow,
            CreationUser = createdBy
        }).ToList();

        _dbContext.TransactionMedias.AddRange(transactionMedias);

        return Task.CompletedTask;
    }

    /// <summary>
    /// Synchronizes the media list of a transaction (the "Salvar" action on the Mídias screen):
    /// <list type="bullet">
    /// <item>existing media whose id is in <paramref name="keepMediaIds"/> are kept, re-ordered in that order;</item>
    /// <item>every other existing media is removed;</item>
    /// <item><paramref name="newMedias"/> (already uploaded) are appended after the kept ones.</item>
    /// </list>
    /// Returns the removed entries so the caller can delete the physical files after committing.
    /// </summary>
    public async Task<List<TransactionMedia>> ReplaceAsync(
        Transaction transaction,
        IReadOnlyList<Guid> keepMediaIds,
        IEnumerable<UpsertTransactionMediaRequestDto> newMedias,
        string updatedBy)
    {
        List<TransactionMedia> existingMedias = await _dbContext.TransactionMedias
            .Where(tm => tm.TransactionId == transaction.TransactionId && !tm.IsDeleted)
            .ToListAsync();

        List<TransactionMedia> mediasToDelete = existingMedias
            .Where(existing => !keepMediaIds.Contains(existing.TransactionMediaId))
            .ToList();

        short order = 0;

        foreach (Guid keepId in keepMediaIds.Distinct())
        {
            TransactionMedia? kept = existingMedias.FirstOrDefault(m => m.TransactionMediaId == keepId);
            if (kept == null) continue;

            if (kept.TransactionMediaDisplayOrder != order)
            {
                kept.TransactionMediaDisplayOrder = order;
                kept.UpdateTime = DateTime.UtcNow;
                kept.UpdateUser = updatedBy;
            }

            order++;
        }

        foreach (UpsertTransactionMediaRequestDto newMedia in newMedias)
        {
            _dbContext.TransactionMedias.Add(new TransactionMedia
            {
                TransactionId = transaction.TransactionId,
                TransactionMediaFileType = newMedia.TransactionMediaFileType,
                TransactionMediaFileUrl = newMedia.TransactionMediaFileUrl,
                TransactionMediaDisplayOrder = order++,
                CreationTime = DateTime.UtcNow,
                CreationUser = updatedBy
            });
        }

        _dbContext.TransactionMedias.RemoveRange(mediasToDelete);

        return mediasToDelete;
    }

    /// <summary>
    /// Deletes a single media entry.
    /// </summary>
    public Task DeleteAsync(TransactionMedia media, string deletedBy)
    {
        _dbContext.TransactionMedias.Remove(media);
        return Task.CompletedTask;
    }
}
