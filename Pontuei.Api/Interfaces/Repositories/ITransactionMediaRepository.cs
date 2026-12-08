using Pontuei.Shared.Dtos.Requests;
using Pontuei.Api.Models;

namespace Pontuei.Api.Interfaces.Repositories;

public interface ITransactionMediaRepository
{
    /// <summary>
    /// Returns the non-deleted media entry with the given id, or <c>null</c>.
    /// </summary>
    Task<TransactionMedia?> GetByIdAsync(Guid transactionMediaId);

    /// <summary>
    /// Returns the non-deleted media of a transaction, ordered by display order.
    /// </summary>
    IQueryable<TransactionMedia> GetByTransactionIdAsync(Guid transactionId);

    /// <summary>
    /// Adds a new media entry (not committed).
    /// </summary>
    Task<TransactionMedia> CreateAsync(Transaction transaction, UpsertTransactionMediaRequestDto media, string createdBy);

    /// <summary>
    /// Adds several media entries (not committed).
    /// </summary>
    Task BatchCreateAsync(Transaction transaction, IEnumerable<UpsertTransactionMediaRequestDto> medias, string createdBy);

    /// <summary>
    /// Keeps the media in <paramref name="keepMediaIds"/> (in that order), removes the rest and appends
    /// <paramref name="newMedias"/>. Returns the removed entries (not committed).
    /// </summary>
    Task<List<TransactionMedia>> ReplaceAsync(Transaction transaction, IReadOnlyList<Guid> keepMediaIds, IEnumerable<UpsertTransactionMediaRequestDto> newMedias, string updatedBy);

    /// <summary>
    /// Removes a single media entry (not committed).
    /// </summary>
    Task DeleteAsync(TransactionMedia media, string deletedBy);
}
