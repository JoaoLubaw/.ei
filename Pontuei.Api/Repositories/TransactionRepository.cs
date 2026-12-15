using Microsoft.EntityFrameworkCore;

using Pontuei.Api.Commons;
using Pontuei.Api.Data;

using Pontuei.Shared.Dtos.Requests;
using Pontuei.Shared.Enums;
using Pontuei.Api.Interfaces.Repositories;
using Pontuei.Api.Models;

namespace Pontuei.Api.Repositories;

public class TransactionRepository : BaseRepository, ITransactionRepository
{
    public TransactionRepository(PontueiDbContext dbContext) : base(dbContext)
    {
    }

    /// <summary>
    /// Returns the transaction with the given <paramref name="transactionId"/>,
    /// including the <c>LoyaltyProgram</c> and the non-deleted <c>TransactionMedias</c>.
    /// Returns <c>null</c> when not found.
    /// </summary>
    public async Task<Transaction?> GetCompleteByIdAsync(Guid transactionId, bool verifyDeleted = true)
    {
        return await _dbContext.Transactions
            .Include(t => t.LoyaltyProgram)
            .Include(t => t.TransactionMedias.Where(m => !m.IsDeleted).OrderBy(m => m.TransactionMediaDisplayOrder))
            .FirstOrDefaultAsync(t => t.TransactionId == transactionId && (!verifyDeleted || !t.IsDeleted));
    }

    /// <summary>
    /// Returns the transaction with the given <paramref name="transactionId"/>,
    /// or <c>null</c> when not found. Does not include navigation properties.
    /// </summary>
    public async Task<Transaction?> GetByIdAsync(Guid transactionId, bool verifyDeleted = true)
    {
        return await _dbContext.Transactions
            .FirstOrDefaultAsync(t => t.TransactionId == transactionId && (!verifyDeleted || !t.IsDeleted));
    }

    /// <summary>
    /// Returns all transactions for the given user, including <c>LoyaltyProgram</c>.
    /// Ordered by <c>transaction_purchase_date</c> descending.
    /// </summary>
    public IQueryable<Transaction> GetAllByUserIdAsync(Guid userId)
    {
        return _dbContext.Transactions
            .Include(t => t.LoyaltyProgram)
            .Where(t => t.UserId == userId && !t.IsDeleted)
            .OrderByDescending(t => t.TransactionPurchaseDate);
    }

    /// <summary>
    /// Returns the user's "open" transactions — still waiting for points — i.e.
    /// <see cref="TransactionStatus.Pending"/> and <see cref="TransactionStatus.Late"/>.
    /// Used by the home dashboard (late ones are highlighted in the app).
    /// </summary>
    public async Task<List<Transaction>> GetAllOpenByUserIdAsync(Guid userId)
    {
        return await GetAllByUserIdAsync(userId)
            .Where(t => t.TransactionStatus == TransactionStatus.Pending || t.TransactionStatus == TransactionStatus.Late)
            .ToListAsync();
    }

    /// <summary>
    /// Persists a new transaction and returns the tracked entity.
    /// </summary>
    public Task<Transaction> CreateAsync(CreateTransactionRequestDto transactionDto, Guid userId, string createdBy)
    {
        TransactionStatus status = DetermineOpenStatus(transactionDto.TransactionPurchaseDate, transactionDto.TransactionItemReceiptDate, transactionDto.TransactionReceiptDeadlineDays);

        Transaction transaction = new Transaction
        {
            UserId = userId,
            LoyaltyProgramId = transactionDto.LoyaltyProgramId,
            TransactionPurchaseDate = transactionDto.TransactionPurchaseDate,
            TransactionStatus = status,
            TransactionStatusUpdatedAt = status == TransactionStatus.Late ? BrazilTime.Today : null,
            TransactionTotalValue = transactionDto.TransactionTotalValue,
            TransactionDescription = transactionDto.TransactionDescription.Trim(),
            TransactionStore = transactionDto.TransactionStore.Trim(),
            TransactionEstimatedPoints = transactionDto.TransactionTotalValue * transactionDto.TransactionPointsPerReal,
            TransactionItemReceiptDate = transactionDto.TransactionItemReceiptDate,
            TransactionPointsPerReal = transactionDto.TransactionPointsPerReal,
            TransactionReceiptDeadlineDays = transactionDto.TransactionReceiptDeadlineDays,
            CreationTime = DateTime.UtcNow,
            CreationUser = createdBy
        };

        _dbContext.Transactions.Add(transaction);

        return Task.FromResult(transaction);
    }

    /// <summary>
    /// Applies field-level changes to an existing transaction row and returns the updated entity.
    /// Estimated points are always recalculated from the resulting value × points-per-real, and
    /// open transactions (Pending/Late) have their status re-evaluated against the new deadline.
    /// </summary>
    public Task<Transaction> UpdateAsync(
            Transaction transaction,
            UpdateTransactionRequestDto transactionDto,
            LoyaltyProgram? newLoyaltyProgram,
            string updatedBy
        )
    {
        EnsureTracked(transaction);

        if (transactionDto.TransactionPurchaseDate.HasValue && transactionDto.TransactionPurchaseDate.Value != transaction.TransactionPurchaseDate)
        {
            transaction.TransactionPurchaseDate = transactionDto.TransactionPurchaseDate.Value;
            _dbContext.Entry(transaction).Property(t => t.TransactionPurchaseDate).IsModified = true;
        }

        if (transactionDto.TransactionTotalValue.HasValue && transactionDto.TransactionTotalValue.Value != transaction.TransactionTotalValue)
        {
            transaction.TransactionTotalValue = transactionDto.TransactionTotalValue.Value;
            _dbContext.Entry(transaction).Property(t => t.TransactionTotalValue).IsModified = true;
        }

        if (transactionDto.TransactionDescription != null && transactionDto.TransactionDescription.Trim() != transaction.TransactionDescription)
        {
            transaction.TransactionDescription = transactionDto.TransactionDescription.Trim();
            _dbContext.Entry(transaction).Property(t => t.TransactionDescription).IsModified = true;
        }

        if (transactionDto.TransactionStore != null && transactionDto.TransactionStore.Trim() != transaction.TransactionStore)
        {
            transaction.TransactionStore = transactionDto.TransactionStore.Trim();
            _dbContext.Entry(transaction).Property(t => t.TransactionStore).IsModified = true;
        }

        if (transactionDto.TransactionItemReceiptDate.HasValue && transactionDto.TransactionItemReceiptDate.Value != transaction.TransactionItemReceiptDate)
        {
            transaction.TransactionItemReceiptDate = transactionDto.TransactionItemReceiptDate;
            _dbContext.Entry(transaction).Property(t => t.TransactionItemReceiptDate).IsModified = true;
        }

        if (transactionDto.TransactionPointsPerReal.HasValue && transactionDto.TransactionPointsPerReal.Value != transaction.TransactionPointsPerReal)
        {
            transaction.TransactionPointsPerReal = transactionDto.TransactionPointsPerReal.Value;
            _dbContext.Entry(transaction).Property(t => t.TransactionPointsPerReal).IsModified = true;
        }

        if (transactionDto.TransactionReceiptDeadlineDays.HasValue && transactionDto.TransactionReceiptDeadlineDays.Value != transaction.TransactionReceiptDeadlineDays)
        {
            transaction.TransactionReceiptDeadlineDays = transactionDto.TransactionReceiptDeadlineDays.Value;
            _dbContext.Entry(transaction).Property(t => t.TransactionReceiptDeadlineDays).IsModified = true;
        }

        if (newLoyaltyProgram != null && newLoyaltyProgram.LoyaltyProgramId != transaction.LoyaltyProgramId)
        {
            transaction.LoyaltyProgramId = newLoyaltyProgram.LoyaltyProgramId;
            transaction.LoyaltyProgram = newLoyaltyProgram;
            _dbContext.Entry(transaction).Property(t => t.LoyaltyProgramId).IsModified = true;
        }

        // Always derived from the final values, so changing only one of the two factors still updates it.
        decimal newEstimatedPoints = transaction.TransactionTotalValue * transaction.TransactionPointsPerReal;
        if (newEstimatedPoints != transaction.TransactionEstimatedPoints)
        {
            transaction.TransactionEstimatedPoints = newEstimatedPoints;
            _dbContext.Entry(transaction).Property(t => t.TransactionEstimatedPoints).IsModified = true;
        }

        // Only open transactions follow the deadline; Received/Disputed are final user decisions.
        if (transaction.TransactionStatus is TransactionStatus.Pending or TransactionStatus.Late)
        {
            TransactionStatus newStatus = DetermineOpenStatus(transaction.TransactionPurchaseDate, transaction.TransactionItemReceiptDate, transaction.TransactionReceiptDeadlineDays);
            if (newStatus != transaction.TransactionStatus)
            {
                transaction.TransactionStatus = newStatus;
                transaction.TransactionStatusUpdatedAt = BrazilTime.Today;
                _dbContext.Entry(transaction).Property(t => t.TransactionStatus).IsModified = true;
                _dbContext.Entry(transaction).Property(t => t.TransactionStatusUpdatedAt).IsModified = true;
            }
        }

        transaction.UpdateTime = DateTime.UtcNow;
        _dbContext.Entry(transaction).Property(t => t.UpdateTime).IsModified = true;

        transaction.UpdateUser = updatedBy;
        _dbContext.Entry(transaction).Property(t => t.UpdateUser).IsModified = true;

        return Task.FromResult(transaction);
    }

    /// <summary>
    /// Applies a user-driven status transition (Received / Disputed).
    /// <list type="bullet">
    /// <item><c>Received</c>: actual points = informed value, or the estimate when not informed.</item>
    /// <item><c>Disputed</c>: actual points are only stored when explicitly informed (partial credit).</item>
    /// </list>
    /// The status date defaults to today (Brasília) when not informed.
    /// </summary>
    public Task<Transaction> UpdateStatusAsync(Transaction transaction, TransactionStatus newStatus, decimal? actualReceivedPoints, DateOnly? statusEffectiveDate, string updatedBy)
    {
        EnsureTracked(transaction);

        transaction.TransactionStatus = newStatus;
        _dbContext.Entry(transaction).Property(t => t.TransactionStatus).IsModified = true;

        decimal? newActualPoints = newStatus == TransactionStatus.Received
            ? actualReceivedPoints ?? transaction.TransactionEstimatedPoints
            : actualReceivedPoints;

        transaction.TransactionActualReceivedPoints = newActualPoints;
        _dbContext.Entry(transaction).Property(t => t.TransactionActualReceivedPoints).IsModified = true;

        transaction.TransactionStatusUpdatedAt = statusEffectiveDate ?? BrazilTime.Today;
        _dbContext.Entry(transaction).Property(t => t.TransactionStatusUpdatedAt).IsModified = true;

        // Received/Disputed close the transaction: the receipt retention period starts now.
        if (newStatus is TransactionStatus.Received or TransactionStatus.Disputed)
        {
            transaction.TransactionClosedAt = DateTime.UtcNow;
            _dbContext.Entry(transaction).Property(t => t.TransactionClosedAt).IsModified = true;
        }

        transaction.UpdateTime = DateTime.UtcNow;
        _dbContext.Entry(transaction).Property(t => t.UpdateTime).IsModified = true;

        transaction.UpdateUser = updatedBy;
        _dbContext.Entry(transaction).Property(t => t.UpdateUser).IsModified = true;

        return Task.FromResult(transaction);
    }

    /// <summary>
    /// Soft-deletes a transaction and its media rows.
    /// </summary>
    public Task DeleteAsync(Transaction transaction, string deletedBy)
    {
        EnsureTracked(transaction);

        transaction.IsDeleted = true;
        _dbContext.Entry(transaction).Property(t => t.IsDeleted).IsModified = true;

        transaction.UpdateTime = DateTime.UtcNow;
        _dbContext.Entry(transaction).Property(t => t.UpdateTime).IsModified = true;

        transaction.UpdateUser = deletedBy;
        _dbContext.Entry(transaction).Property(t => t.UpdateUser).IsModified = true;

        foreach (TransactionMedia media in transaction.TransactionMedias)
        {
            media.IsDeleted = true;
            _dbContext.Entry(media).Property(tm => tm.IsDeleted).IsModified = true;

            media.UpdateTime = DateTime.UtcNow;
            _dbContext.Entry(media).Property(tm => tm.UpdateTime).IsModified = true;

            media.UpdateUser = deletedBy;
            _dbContext.Entry(media).Property(tm => tm.UpdateUser).IsModified = true;
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Status of an open transaction given its dates: Late when the deadline has passed (Brasília), else Pending.
    /// </summary>
    private static TransactionStatus DetermineOpenStatus(DateOnly purchaseDate, DateOnly? itemReceiptDate, int receiptDeadlineDays)
    {
        DateOnly deadline = Transaction.ComputeDeadline(purchaseDate, itemReceiptDate, receiptDeadlineDays);

        return BrazilTime.Today > deadline ? TransactionStatus.Late : TransactionStatus.Pending;
    }

    /// <summary>
    /// Account deletion: marks every transaction of the user and its media (soft-deleted ones
    /// included — they still hold purchase data and receipts) for permanent removal at the next
    /// commit. Returns the stored file URLs of the media, so they can be removed from storage.
    /// </summary>
    public async Task<List<string>> RemoveAllByUserIdAsync(Guid userId)
    {
        List<Transaction> transactions = await _dbContext.Transactions
            .Include(t => t.TransactionMedias)
            .Where(t => t.UserId == userId)
            .ToListAsync();

        List<TransactionMedia> medias = transactions.SelectMany(t => t.TransactionMedias).ToList();
        List<string> fileUrls = medias.Select(m => m.TransactionMediaFileUrl).Where(url => !string.IsNullOrWhiteSpace(url)).ToList();

        _dbContext.TransactionMedias.RemoveRange(medias);
        _dbContext.Transactions.RemoveRange(transactions);

        return fileUrls;
    }
}
