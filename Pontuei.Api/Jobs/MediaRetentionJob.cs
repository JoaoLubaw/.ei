using Microsoft.EntityFrameworkCore;
using Pontuei.Api.Commons;
using Pontuei.Api.Data;
using Pontuei.Api.Interfaces.Jobs;
using Pontuei.Api.Interfaces.Repositories;
using Pontuei.Api.Interfaces.Services;
using Pontuei.Api.Models;
using Pontuei.Shared.Dtos.Objects;
using Pontuei.Shared.Enums;

namespace Pontuei.Api.Jobs;

/// <summary>
/// Daily receipt retention (<see cref="MediaRetention"/>), run right after the overdue job:
/// <list type="number">
/// <item><see cref="MediaRetention.NoticeDays"/> days before a closed transaction's receipts expire, writes an
/// in-app notification (linked to the transaction, so the user can open and download them);</item>
/// <item>once the period is over (and the notice is at least that old), deletes the media rows and marks the
/// transaction as purged — committed together with the notices, before anything external;</item>
/// <item>then, best effort: deletes the files from storage and sends the notices as push.</item>
/// </list>
/// </summary>
public class MediaRetentionJob : IMediaRetentionJob
{
    private const string JobUser = "media-retention-job";

    private readonly PontueiDbContext _dbContext;
    private readonly INotificationRepository _notificationRepository;
    private readonly IPushNotificationService _pushService;
    private readonly IStorageService _storageService;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILogger<MediaRetentionJob> _logger;

    public MediaRetentionJob(
        PontueiDbContext dbContext,
        INotificationRepository notificationRepository,
        IPushNotificationService pushService,
        IStorageService storageService,
        IUnitOfWork unitOfWork,
        ILogger<MediaRetentionJob> logger)
    {
        _dbContext = dbContext;
        _notificationRepository = notificationRepository;
        _pushService = pushService;
        _storageService = storageService;
        _unitOfWork = unitOfWork;
        _logger = logger;
    }

    public async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        DateOnly today = BrazilTime.Today;
        DateTime now = DateTime.UtcNow;

        // Closed transactions that still have receipts.
        List<Transaction> candidates = await _dbContext.Transactions
            .Include(t => t.User)
            .Include(t => t.TransactionMedias.Where(m => !m.IsDeleted))
            .Where(t =>
                !t.IsDeleted &&
                t.TransactionClosedAt != null &&
                t.TransactionMediaPurgedAt == null &&
                (t.TransactionStatus == TransactionStatus.Received || t.TransactionStatus == TransactionStatus.Disputed) &&
                t.TransactionMedias.Any(m => !m.IsDeleted))
            .ToListAsync(cancellationToken);

        List<(Transaction Transaction, DateOnly AvailableUntil)> warned = new();
        List<string> filesToDelete = new();
        int purged = 0;

        foreach (Transaction transaction in candidates)
        {
            DateOnly availableUntil = MediaRetention.AvailableUntil(transaction)!.Value;

            if (transaction.TransactionMediaPurgeWarnedAt == null)
            {
                if (today < availableUntil.AddDays(-MediaRetention.NoticeDays)) continue;

                // Notice first; deletion only after a full notice period (AvailableUntil moves if needed).
                transaction.TransactionMediaPurgeWarnedAt = now;
                transaction.UpdateUser = JobUser;
                availableUntil = MediaRetention.AvailableUntil(transaction)!.Value;

                await _notificationRepository.CreateAsync(new NotificationDto
                {
                    UserId = transaction.UserId,
                    TransactionId = transaction.TransactionId,
                    LoyaltyProgramId = transaction.LoyaltyProgramId,
                    NotificationMessage =
                        $"Os comprovantes da compra em \"{transaction.TransactionStore}\" serão apagados após " +
                        $"{availableUntil:dd/MM/yyyy}. Se quiser guardar uma cópia, abra a transação e baixe os arquivos."
                }, JobUser);

                warned.Add((transaction, availableUntil));
                continue;
            }

            if (today <= availableUntil) continue;

            filesToDelete.AddRange(transaction.TransactionMedias.Select(m => m.TransactionMediaFileUrl));
            _dbContext.TransactionMedias.RemoveRange(transaction.TransactionMedias);
            transaction.TransactionMediaPurgedAt = now;
            transaction.UpdateUser = JobUser;
            purged++;
        }

        if (warned.Count == 0 && purged == 0)
        {
            _logger.LogInformation("[MediaRetentionJob] Nothing to notify or delete.");
            return;
        }

        await _unitOfWork.CommitAsync();
        _logger.LogInformation("[MediaRetentionJob] Notified {Warned} transaction(s); deleted the receipts of {Purged}.", warned.Count, purged);

        // Files: the rows are gone, so a failure here only leaves an orphan file (logged).
        foreach (string fileUrl in filesToDelete)
        {
            try
            {
                await _storageService.DeleteFileAsync(fileUrl);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[MediaRetentionJob] Failed to delete file {FileUrl} from storage.", fileUrl);
            }
        }

        await SendPushNoticesAsync(warned, cancellationToken);
    }

    private async Task SendPushNoticesAsync(List<(Transaction Transaction, DateOnly AvailableUntil)> warned, CancellationToken cancellationToken)
    {
        List<(Transaction Transaction, DateOnly AvailableUntil)> targets = warned
            .Where(w => w.Transaction.User is { UserPushNotificationsEnabled: true, IsDeleted: false })
            .ToList();
        if (targets.Count == 0) return;

        List<Guid> userIds = targets.Select(w => w.Transaction.UserId).Distinct().ToList();
        List<UserSession> sessions = await _dbContext.UserSessions
            .Where(s =>
                userIds.Contains(s.UserId) &&
                !s.UserSessionIsRevoked &&
                !s.IsDeleted &&
                s.UserSessionRefreshTokenExpiration > DateTime.UtcNow &&
                s.UserSessionPushNotificationToken != null)
            .ToListAsync(cancellationToken);

        HashSet<string> invalidTokens = new();

        foreach ((Transaction transaction, DateOnly availableUntil) in targets)
        {
            IEnumerable<string> tokens = sessions
                .Where(s => s.UserId == transaction.UserId)
                .Select(s => s.UserSessionPushNotificationToken!)
                .Distinct()
                .Where(t => !invalidTokens.Contains(t));

            foreach (string token in tokens)
            {
                if (cancellationToken.IsCancellationRequested) return;

                try
                {
                    bool valid = await _pushService.SendAsync(
                        token,
                        "Comprovantes serão apagados 🗂️",
                        $"Os comprovantes de \"{transaction.TransactionStore}\" ficam disponíveis até {availableUntil:dd/MM}. Baixe-os se quiser guardar.",
                        cancellationToken);
                    if (!valid) invalidTokens.Add(token);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "[MediaRetentionJob] Failed to send push to a device of user {UserId}.", transaction.UserId);
                }
            }
        }

        if (invalidTokens.Count == 0) return;

        foreach (UserSession session in sessions.Where(s => invalidTokens.Contains(s.UserSessionPushNotificationToken!)))
        {
            session.UserSessionPushNotificationToken = null;
            session.UpdateUser = JobUser;
        }
        await _unitOfWork.CommitAsync();
    }
}
