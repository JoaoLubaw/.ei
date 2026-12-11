using Microsoft.EntityFrameworkCore;
using Pontuei.Api.Commons;
using Pontuei.Api.Data;
using Pontuei.Shared.Dtos.Objects;
using Pontuei.Shared.Enums;
using Pontuei.Api.Interfaces.Jobs;
using Pontuei.Api.Interfaces.Repositories;
using Pontuei.Api.Interfaces.Services;
using Pontuei.Api.Models;

namespace Pontuei.Api.Jobs;

/// <summary>
/// Daily job:
/// <list type="number">
/// <item>flags Pending transactions past their deadline as Late and creates the in-app notifications (committed first);</item>
/// <item>then sends e-mail/push (best effort — a failed send never rolls back the status change, and a
/// failed commit never leads to duplicate sends on the next run);</item>
/// <item>clears push tokens FCM reports as invalid;</item>
/// <item>purges stale sessions and verification codes.</item>
/// </list>
/// </summary>
public class OverdueTransactionJob : IOverdueTransactionJob
{
    private static readonly TimeSpan StaleRetention = TimeSpan.FromDays(30);

    private readonly PontueiDbContext _dbContext;
    private readonly INotificationRepository _notificationRepository;
    private readonly IEmailService _emailService;
    private readonly IPushNotificationService _pushService;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILogger<OverdueTransactionJob> _logger;

    private const string JobUser = "overdue-job";

    public OverdueTransactionJob(
        PontueiDbContext dbContext,
        INotificationRepository notificationRepository,
        IEmailService emailService,
        IPushNotificationService pushService,
        IUnitOfWork unitOfWork,
        ILogger<OverdueTransactionJob> logger)
    {
        _dbContext = dbContext;
        _notificationRepository = notificationRepository;
        _emailService = emailService;
        _pushService = pushService;
        _unitOfWork = unitOfWork;
        _logger = logger;
    }

    public async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("[OverdueJob] Starting overdue transaction check at {Time} UTC", DateTime.UtcNow);

        DateOnly todayBrazil = BrazilTime.Today;

        // Deadline = (item receipt date, or purchase date when not received yet) + deadline days.
        // Must stay in sync with Transaction.ComputeDeadline.
        List<Transaction> overdueTransactions = await _dbContext.Transactions
            .Include(t => t.User)
            .Include(t => t.LoyaltyProgram)
            .Where(t =>
                !t.IsDeleted &&
                t.User != null && !t.User.IsDeleted &&
                t.TransactionStatus == TransactionStatus.Pending &&
                (t.TransactionItemReceiptDate ?? t.TransactionPurchaseDate).AddDays(t.TransactionReceiptDeadlineDays) < todayBrazil)
            .ToListAsync(cancellationToken);

        if (overdueTransactions.Count > 0)
        {
            await ProcessOverdueTransactionsAsync(overdueTransactions, todayBrazil, cancellationToken);
        }
        else
        {
            _logger.LogInformation("[OverdueJob] No overdue transactions found.");
        }

        await PurgeStaleRecordsAsync(cancellationToken);
    }

    private async Task ProcessOverdueTransactionsAsync(List<Transaction> overdueTransactions, DateOnly todayBrazil, CancellationToken cancellationToken)
    {
        _logger.LogInformation("[OverdueJob] Found {Count} overdue transaction(s) to process.", overdueTransactions.Count);

        // 1. Flag as Late + in-app notification, committed before any external send.
        foreach (Transaction transaction in overdueTransactions)
        {
            transaction.TransactionStatus = TransactionStatus.Late;
            transaction.TransactionStatusUpdatedAt = todayBrazil;
            transaction.UpdateUser = JobUser;

            await _notificationRepository.CreateAsync(new NotificationDto
            {
                UserId = transaction.UserId,
                TransactionId = transaction.TransactionId,
                LoyaltyProgramId = transaction.LoyaltyProgramId,
                NotificationMessage = BuildMessage(transaction),
                NotificationPointsAmount = (int)transaction.TransactionEstimatedPoints
            }, JobUser);
        }

        await _unitOfWork.CommitAsync();

        // 2. External channels (best effort).
        List<Guid> userIds = overdueTransactions.Select(t => t.UserId).Distinct().ToList();

        List<UserSession> pushSessions = await _dbContext.UserSessions
            .Where(s =>
                userIds.Contains(s.UserId) &&
                !s.UserSessionIsRevoked &&
                !s.IsDeleted &&
                s.UserSessionRefreshTokenExpiration > DateTime.UtcNow &&
                s.UserSessionPushNotificationToken != null)
            .ToListAsync(cancellationToken);

        HashSet<string> invalidTokens = new();

        foreach (Transaction transaction in overdueTransactions)
        {
            if (cancellationToken.IsCancellationRequested) break;

            User user = transaction.User!;
            string programName = transaction.LoyaltyProgram?.LoyaltyProgramName ?? "programa de pontos";

            if (user.UserEmailNotificationsEnabled && user.UserEmailVerified)
            {
                try
                {
                    await _emailService.SendOverdueTransactionEmailAsync(
                        user.UserEmail,
                        user.UserName,
                        transaction.TransactionStore,
                        programName,
                        transaction.Deadline,
                        (int)transaction.TransactionEstimatedPoints);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "[OverdueJob] Failed to send overdue email to user {UserId}.", user.UserId);
                }
            }

            if (!user.UserPushNotificationsEnabled) continue;

            IEnumerable<string> tokens = pushSessions
                .Where(s => s.UserId == user.UserId)
                .Select(s => s.UserSessionPushNotificationToken!)
                .Distinct()
                .Where(t => !invalidTokens.Contains(t));

            string pushTitle = "Prazo expirado! ⏰";
            string pushBody = $"Os pontos de \"{transaction.TransactionStore}\" podem não ter sido creditados. Confira agora!";

            foreach (string token in tokens)
            {
                if (cancellationToken.IsCancellationRequested) break;

                try
                {
                    bool valid = await _pushService.SendAsync(token, pushTitle, pushBody, cancellationToken);
                    if (!valid) invalidTokens.Add(token);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "[OverdueJob] Failed to send push to a device of user {UserId}.", user.UserId);
                }
            }
        }

        // 3. Stop using tokens FCM no longer accepts.
        if (invalidTokens.Count > 0)
        {
            foreach (UserSession session in pushSessions.Where(s => invalidTokens.Contains(s.UserSessionPushNotificationToken!)))
            {
                session.UserSessionPushNotificationToken = null;
                session.UpdateUser = JobUser;
            }

            await _unitOfWork.CommitAsync();
            _logger.LogInformation("[OverdueJob] Cleared {Count} invalid push token(s).", invalidTokens.Count);
        }

        _logger.LogInformation("[OverdueJob] Finished. Processed {Count} overdue transaction(s).", overdueTransactions.Count);
    }

    /// <summary>
    /// Deletes sessions that expired or were revoked long ago and old verification codes
    /// (every refresh creates a new session row, so the table would otherwise grow forever).
    /// </summary>
    private async Task PurgeStaleRecordsAsync(CancellationToken cancellationToken)
    {
        DateTime threshold = DateTime.UtcNow.Subtract(StaleRetention);

        int sessions = await _dbContext.UserSessions
            .Where(s => s.UserSessionRefreshTokenExpiration < threshold || (s.UserSessionIsRevoked && s.UpdateTime < threshold))
            .ExecuteDeleteAsync(cancellationToken);

        int codes = await _dbContext.VerificationCodes
            .Where(vc => vc.VerificationCodeExpiresAt < threshold)
            .ExecuteDeleteAsync(cancellationToken);

        _logger.LogInformation("[OverdueJob] Purged {Sessions} stale session(s) and {Codes} old verification code(s).", sessions, codes);
    }

    private static string BuildMessage(Transaction transaction)
    {
        string programName = transaction.LoyaltyProgram?.LoyaltyProgramName ?? "programa de pontos";

        return $"O prazo para creditação dos pontos da sua compra em " +
               $"\"{transaction.TransactionStore}\" ({programName}) expirou. " +
               $"Verifique se os pontos foram creditados corretamente.";
    }
}
