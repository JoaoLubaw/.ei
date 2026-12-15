using System.Net;
using Mapster;
using Microsoft.EntityFrameworkCore;
using Pontuei.Api.Commons;
using Pontuei.Shared.Dtos.Objects;
using Pontuei.Shared.Dtos.Requests;
using Pontuei.Shared.Dtos.Responses;
using Pontuei.Shared.Enums;
using Pontuei.Api.Interfaces.Repositories;
using Pontuei.Api.Interfaces.Services;
using Pontuei.Api.Models;

namespace Pontuei.Api.Services;

public class TransactionService : ITransactionService
{
    private readonly ITransactionRepository _transactionRepository;
    private readonly IUserLoyaltyProgramRepository _userLoyaltyProgramRepository;
    private readonly ILoyaltyProgramRepository _loyaltyProgramRepository;
    private readonly ITransactionMediaRepository _transactionMediaRepository;
    private readonly IUserRepository _userRepository;
    private readonly IStorageService _storageService;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILogger<TransactionService> _logger;

    public TransactionService(
        ITransactionRepository transactionRepository,
        IUserLoyaltyProgramRepository userLoyaltyProgramRepository,
        ILoyaltyProgramRepository loyaltyProgramRepository,
        ITransactionMediaRepository transactionMediaRepository,
        IUserRepository userRepository,
        IStorageService storageService,
        IUnitOfWork unitOfWork,
        ILogger<TransactionService> logger)
    {
        _transactionRepository = transactionRepository;
        _userLoyaltyProgramRepository = userLoyaltyProgramRepository;
        _loyaltyProgramRepository = loyaltyProgramRepository;
        _transactionMediaRepository = transactionMediaRepository;
        _userRepository = userRepository;
        _storageService = storageService;
        _unitOfWork = unitOfWork;
        _logger = logger;
    }

    /// <summary>
    /// Home dashboard: the user's top 3 programs (by display order) plus an "Outros" card.
    /// Lists every open transaction — Pending and Late (late ones are highlighted by the app).
    /// </summary>
    public async Task<ApiResult<GetDashboardSummaryResponseDto>> GetDashboardSummaryAsync(Guid userId, Guid currentUserId)
    {
        User? loggedUser = await _userRepository.GetByIdAsync(currentUserId);

        if (loggedUser == null)
        {
            return new ApiResult<GetDashboardSummaryResponseDto>(
                InternalResultCode.UNLOGGED,
                HttpStatusCode.Unauthorized,
                null);
        }

        if (userId != currentUserId && !loggedUser.UserIsAdmin)
        {
            _logger.LogWarning("User {CurrentUserId} attempted to access dashboard for user {UserId} without permission.", currentUserId, userId);

            return new ApiResult<GetDashboardSummaryResponseDto>(
                InternalResultCode.NOT_ALLOWED_TO_GET_THIS_USER,
                HttpStatusCode.Forbidden,
                null);
        }

        List<LoyaltyProgram> userFavoritePrograms = await _userLoyaltyProgramRepository
                    .GetByUserIdAsync(userId)
                    .Where(ulp => ulp.LoyaltyProgram != null)
                    .Select(ulp => ulp.LoyaltyProgram!)
                    .ToListAsync();

        List<LoyaltyProgram> top3Programs = userFavoritePrograms.Take(3).ToList();

        HashSet<int> top3ProgramIds = top3Programs.Select(p => p.LoyaltyProgramId).ToHashSet();

        // Late transactions first, then most recent purchases.
        List<Transaction> openTransactions = (await _transactionRepository.GetAllOpenByUserIdAsync(userId))
            .OrderByDescending(t => t.IsOverdue)
            .ThenByDescending(t => t.TransactionPurchaseDate)
            .ToList();

        GetDashboardSummaryResponseDto response = new GetDashboardSummaryResponseDto();

        foreach (LoyaltyProgram program in top3Programs)
        {
            List<Transaction> programTransactions = openTransactions
                .Where(t => t.LoyaltyProgramId == program.LoyaltyProgramId)
                .ToList();

            response.TopPrograms.Add(new DashboardProgramCardDto
            {
                LoyaltyProgram = program.Adapt<LoyaltyProgramDto>(),
                TotalPendingPoints = programTransactions.Sum(t => t.TransactionEstimatedPoints),
                PendingTransactions = programTransactions.Adapt<List<TransactionDto>>()
            });
        }

        List<Transaction> otherTransactions = openTransactions
            .Where(t => !top3ProgramIds.Contains(t.LoyaltyProgramId))
            .ToList();

        response.Others = new DashboardOthersCardDto
        {
            TotalPendingPoints = otherTransactions.Sum(t => t.TransactionEstimatedPoints),
            PendingTransactions = otherTransactions.Adapt<List<TransactionDto>>()
        };

        return new ApiResult<GetDashboardSummaryResponseDto>(
            InternalResultCode.NO_ERROR,
            HttpStatusCode.OK,
            response
        );
    }

    /// <summary>
    /// Returns the full detail of a transaction, including (signed) media URLs.
    /// </summary>
    public async Task<ApiResult<TransactionDetailResponseDto>> GetByIdAsync(Guid userId, Guid transactionId, Guid currentUserId)
    {
        User? loggedUser = await _userRepository.GetByIdAsync(currentUserId);

        if (loggedUser == null)
        {
            return new ApiResult<TransactionDetailResponseDto>(
                InternalResultCode.UNLOGGED,
                HttpStatusCode.Unauthorized,
                null);
        }

        if (userId != currentUserId && !loggedUser.UserIsAdmin)
        {
            _logger.LogWarning("User {CurrentUserId} attempted to access transaction {TransactionId} for user {UserId} without permission.", currentUserId, transactionId, userId);

            return new ApiResult<TransactionDetailResponseDto>(
                InternalResultCode.NOT_ALLOWED_TO_GET_THIS_USER,
                HttpStatusCode.Forbidden,
                null);
        }

        Transaction? transaction = await _transactionRepository.GetCompleteByIdAsync(transactionId);

        if (transaction == null || transaction.UserId != userId)
        {
            return new ApiResult<TransactionDetailResponseDto>(
                InternalResultCode.ENTITY_NOT_FOUND,
                HttpStatusCode.NotFound,
                null);
        }

        return new ApiResult<TransactionDetailResponseDto>(
            InternalResultCode.NO_ERROR,
            HttpStatusCode.OK,
            ToDetailDto(transaction)
        );
    }

    /// <summary>
    /// Returns the user's transactions, optionally filtered, ordered by purchase date descending.
    /// </summary>
    public async Task<ApiResult<GetTransactionsResponseDto>> GetAllAsync(Guid userId, GetTransactionsRequestDto dto, Guid currentUserId)
    {
        User? loggedUser = await _userRepository.GetByIdAsync(currentUserId);

        if (loggedUser == null)
        {
            return new ApiResult<GetTransactionsResponseDto>(
                InternalResultCode.UNLOGGED,
                HttpStatusCode.Unauthorized,
                null);
        }

        if (userId != currentUserId && !loggedUser.UserIsAdmin)
        {
            _logger.LogWarning("User {CurrentUserId} attempted to access transactions for user {UserId} without permission.", currentUserId, userId);

            return new ApiResult<GetTransactionsResponseDto>(
                InternalResultCode.NOT_ALLOWED_TO_GET_THIS_USER,
                HttpStatusCode.Forbidden,
                null);
        }

        (dto.Page, dto.Size) = Pagination.Normalize(dto.Page, dto.Size);

        IQueryable<Transaction> query = ApplyFilters(_transactionRepository.GetAllByUserIdAsync(userId), dto);

        int totalElements = await query.CountAsync();

        List<Transaction> transactions = await query
            .Skip(Pagination.Skip(dto.Page, dto.Size))
            .Take(dto.Size)
            .ToListAsync();

        return new ApiResult<GetTransactionsResponseDto>(
            InternalResultCode.NO_ERROR,
            HttpStatusCode.OK,
            new GetTransactionsResponseDto
            {
                Page = dto.Page,
                Size = dto.Size,
                TotalElements = totalElements,
                TotalPages = Pagination.TotalPages(totalElements, dto.Size),
                Transactions = transactions.Adapt<List<TransactionDto>>()
            }
        );
    }

    private static IQueryable<Transaction> ApplyFilters(IQueryable<Transaction> query, GetTransactionsRequestDto dto)
    {
        TransactionFiltersDto? filters = dto.Filters;

        if (filters == null)
            return query;

        if (filters.TransactionId.HasValue)
            query = query.Where(t => t.TransactionId == filters.TransactionId.Value);

        if (filters.LoyaltyProgramId.HasValue)
            query = query.Where(t => t.LoyaltyProgramId == filters.LoyaltyProgramId.Value);

        if (filters.TransactionStatus.HasValue)
            query = query.Where(t => t.TransactionStatus == filters.TransactionStatus.Value);

        if (filters.TransactionPurchaseDate.HasValue)
            query = query.Where(t => t.TransactionPurchaseDate == filters.TransactionPurchaseDate.Value);

        if (!string.IsNullOrWhiteSpace(filters.TransactionStore))
            query = query.Where(t => EF.Functions.ILike(t.TransactionStore, "%" + filters.TransactionStore + "%"));

        if (filters.IsOverdue.HasValue)
        {
            // Same rule as Transaction.IsOverdue, translated to SQL so it runs before paging.
            DateOnly today = BrazilTime.Today;
            bool overdue = filters.IsOverdue.Value;

            query = query.Where(t =>
                (t.TransactionStatus == TransactionStatus.Late ||
                 (t.TransactionStatus == TransactionStatus.Pending &&
                  (t.TransactionItemReceiptDate ?? t.TransactionPurchaseDate).AddDays(t.TransactionReceiptDeadlineDays) < today))
                == overdue);
        }

        if (filters.IsClosed == true)
        {
            // History: closed transactions, most recently closed first.
            query = query
                .Where(t => t.TransactionStatus == TransactionStatus.Received || t.TransactionStatus == TransactionStatus.Disputed)
                .OrderByDescending(t => t.TransactionStatusUpdatedAt)
                .ThenByDescending(t => t.TransactionPurchaseDate);
        }

        if (filters.ReceivedLate.HasValue)
        {
            // Credited after the deadline (same deadline rule as Transaction.Deadline, in SQL).
            bool late = filters.ReceivedLate.Value;

            query = query.Where(t =>
                t.TransactionStatus == TransactionStatus.Received &&
                ((t.TransactionStatusUpdatedAt != null &&
                  t.TransactionStatusUpdatedAt > (t.TransactionItemReceiptDate ?? t.TransactionPurchaseDate).AddDays(t.TransactionReceiptDeadlineDays))
                 == late));
        }

        return query;
    }

    /// <summary>
    /// Registers a new transaction. Estimated points = total value × points-per-real.
    /// </summary>
    public async Task<ApiResult<TransactionDetailResponseDto>> CreateAsync(Guid userId, CreateTransactionRequestDto dto, Guid currentUserId)
    {
        User? loggedUser = await _userRepository.GetByIdAsync(currentUserId);

        if (loggedUser == null)
        {
            return new ApiResult<TransactionDetailResponseDto>(
                InternalResultCode.UNLOGGED,
                HttpStatusCode.Unauthorized,
                null);
        }

        if (userId != currentUserId && !loggedUser.UserIsAdmin)
        {
            _logger.LogWarning("User {CurrentUserId} attempted to create a transaction for user {UserId} without permission.", currentUserId, userId);

            return new ApiResult<TransactionDetailResponseDto>(
                InternalResultCode.NOT_ALLOWED_TO_EDIT_USER,
                HttpStatusCode.Forbidden,
                null);
        }

        if (!dto.IsValid())
        {
            return new ApiResult<TransactionDetailResponseDto>(
                InternalResultCode.MISSING_INFORMATION,
                HttpStatusCode.BadRequest,
                null
            );
        }

        // Media paths must point to files this user uploaded (never to arbitrary objects/URLs),
        // otherwise they would be pre-signed and exposed.
        string ownPrefix = $"/{_storageService.MediaBucket}/{userId}/";
        if (dto.Medias != null &&
            (dto.Medias.Count > MediaFileInspector.MaxMediaPerTransaction ||
             dto.Medias.Any(m => string.IsNullOrWhiteSpace(m.TransactionMediaFileUrl)
                                 || !m.TransactionMediaFileUrl.StartsWith(ownPrefix, StringComparison.Ordinal)
                                 || m.TransactionMediaFileUrl.Contains(".."))))
        {
            _logger.LogWarning("User {CurrentUserId} sent invalid media paths when creating a transaction.", currentUserId);

            return new ApiResult<TransactionDetailResponseDto>(
                InternalResultCode.INVALID_INPUT,
                HttpStatusCode.BadRequest,
                null);
        }

        LoyaltyProgram? program = await _loyaltyProgramRepository.GetByIdAsync(dto.LoyaltyProgramId, VerifyActive: true);

        if (program == null)
        {
            _logger.LogWarning("Attempt to create transaction with inactive or non-existent loyalty program: {ProgramId}", dto.LoyaltyProgramId);

            return new ApiResult<TransactionDetailResponseDto>(
                InternalResultCode.ENTITY_NOT_FOUND,
                HttpStatusCode.NotFound,
                null);
        }

        Transaction newTransaction = await _transactionRepository.CreateAsync(dto, userId, currentUserId.ToString());

        if (dto.Medias != null && dto.Medias.Any())
        {
            await _transactionMediaRepository.BatchCreateAsync(newTransaction, dto.Medias, currentUserId.ToString());
        }

        bool saved = await _unitOfWork.CommitAsync();

        if (!saved)
        {
            _logger.LogError("Failed to save the transaction for user: {UserId}", userId);

            return new ApiResult<TransactionDetailResponseDto>(
                InternalResultCode.DATABASE_CONNECTION,
                HttpStatusCode.InternalServerError,
                null);
        }

        newTransaction.LoyaltyProgram = program;

        _logger.LogInformation("Successfully created transaction {TransactionId} for user {UserId} by user {CurrentUserId}.", newTransaction.TransactionId, userId, currentUserId);

        return new ApiResult<TransactionDetailResponseDto>(
            InternalResultCode.NO_ERROR,
            HttpStatusCode.Created,
            ToDetailDto(newTransaction)
        );
    }

    /// <summary>
    /// Applies partial edits to an open (Pending/Late) transaction. Admins may edit any status.
    /// </summary>
    public async Task<ApiResult<TransactionDetailResponseDto>> UpdateAsync(Guid userId, Guid transactionId, UpdateTransactionRequestDto dto, Guid currentUserId)
    {
        User? loggedUser = await _userRepository.GetByIdAsync(currentUserId);

        if (loggedUser == null)
        {
            return new ApiResult<TransactionDetailResponseDto>(
                InternalResultCode.UNLOGGED,
                HttpStatusCode.Unauthorized,
                null
            );
        }

        if (userId != currentUserId && !loggedUser.UserIsAdmin)
        {
            _logger.LogWarning("User {CurrentUserId} attempted to update transaction {TransactionId} for user {UserId} without permission.", currentUserId, transactionId, userId);

            return new ApiResult<TransactionDetailResponseDto>(
                InternalResultCode.NOT_ALLOWED_TO_EDIT_USER,
                HttpStatusCode.Forbidden,
                null
            );
        }

        if (!dto.IsValid())
        {
            return new ApiResult<TransactionDetailResponseDto>(
                InternalResultCode.INVALID_INPUT,
                HttpStatusCode.BadRequest,
                null
            );
        }

        Transaction? transaction = await _transactionRepository.GetCompleteByIdAsync(transactionId);

        if (transaction == null || transaction.UserId != userId)
        {
            return new ApiResult<TransactionDetailResponseDto>(
                InternalResultCode.ENTITY_NOT_FOUND,
                HttpStatusCode.NotFound,
                null
            );
        }

        if (transaction.TransactionStatus != TransactionStatus.Pending
            && transaction.TransactionStatus != TransactionStatus.Late
            && !loggedUser.UserIsAdmin)
        {
            return new ApiResult<TransactionDetailResponseDto>(
                InternalResultCode.TRANSACTION_NOT_PENDING,
                HttpStatusCode.BadRequest,
                null
            );
        }

        // Cross-field rules evaluated on the values the transaction will end up with.
        decimal finalValue = dto.TransactionTotalValue ?? transaction.TransactionTotalValue;
        decimal finalPointsPerReal = dto.TransactionPointsPerReal ?? transaction.TransactionPointsPerReal;
        DateOnly finalPurchaseDate = dto.TransactionPurchaseDate ?? transaction.TransactionPurchaseDate;
        DateOnly? finalReceiptDate = dto.TransactionItemReceiptDate ?? transaction.TransactionItemReceiptDate;

        if (finalValue * finalPointsPerReal > TransactionLimits.MaxAmount
            || (finalReceiptDate.HasValue && finalReceiptDate.Value < finalPurchaseDate))
        {
            return new ApiResult<TransactionDetailResponseDto>(
                InternalResultCode.INVALID_INPUT,
                HttpStatusCode.BadRequest,
                null
            );
        }

        LoyaltyProgram? newProgram = null;
        if (dto.LoyaltyProgramId.HasValue && dto.LoyaltyProgramId.Value != transaction.LoyaltyProgramId)
        {
            newProgram = await _loyaltyProgramRepository.GetByIdAsync(dto.LoyaltyProgramId.Value, VerifyActive: true);

            if (newProgram == null)
            {
                return new ApiResult<TransactionDetailResponseDto>(
                    InternalResultCode.ENTITY_NOT_FOUND,
                    HttpStatusCode.NotFound,
                    null
                );
            }
        }

        Transaction updatedTransaction = await _transactionRepository.UpdateAsync(transaction, dto, newProgram, currentUserId.ToString());

        bool saved = await _unitOfWork.CommitAsync();

        if (!saved)
        {
            _logger.LogError("Failed to update transaction: {TransactionId}", transactionId);

            return new ApiResult<TransactionDetailResponseDto>(
                InternalResultCode.DATABASE_CONNECTION,
                HttpStatusCode.InternalServerError,
                null
            );
        }

        _logger.LogInformation("Successfully updated transaction {TransactionId} for user {UserId} by user {CurrentUserId}.", transactionId, userId, currentUserId);

        return new ApiResult<TransactionDetailResponseDto>(
            InternalResultCode.NO_ERROR,
            HttpStatusCode.OK,
            ToDetailDto(updatedTransaction)
        );
    }

    /// <summary>
    /// Transitions an open transaction to Received or Disputed ("Atualizar status").
    /// </summary>
    public async Task<ApiResult<TransactionDetailResponseDto>> UpdateStatusAsync(Guid userId, Guid transactionId, UpdateTransactionStatusRequestDto dto, Guid currentUserId)
    {
        User? loggedUser = await _userRepository.GetByIdAsync(currentUserId);

        if (loggedUser == null)
        {
            return new ApiResult<TransactionDetailResponseDto>(
                InternalResultCode.UNLOGGED,
                HttpStatusCode.Unauthorized,
                null
            );
        }

        if (userId != currentUserId && !loggedUser.UserIsAdmin)
        {
            _logger.LogWarning("User {CurrentUserId} attempted to update status of transaction {TransactionId} for user {UserId} without permission.", currentUserId, transactionId, userId);

            return new ApiResult<TransactionDetailResponseDto>(
                InternalResultCode.NOT_ALLOWED_TO_EDIT_USER,
                HttpStatusCode.Forbidden,
                null
            );
        }

        if (dto.TransactionStatus != TransactionStatus.Received && dto.TransactionStatus != TransactionStatus.Disputed)
        {
            return new ApiResult<TransactionDetailResponseDto>(
                InternalResultCode.INVALID_INPUT,
                HttpStatusCode.Conflict,
                null
            );
        }

        if (dto.TransactionActualReceivedPoints is < 0)
        {
            return new ApiResult<TransactionDetailResponseDto>(
                InternalResultCode.INVALID_INPUT,
                HttpStatusCode.BadRequest,
                null
            );
        }

        Transaction? transaction = await _transactionRepository.GetCompleteByIdAsync(transactionId);

        if (transaction == null || transaction.UserId != userId)
        {
            return new ApiResult<TransactionDetailResponseDto>(
                InternalResultCode.ENTITY_NOT_FOUND,
                HttpStatusCode.NotFound,
                null
            );
        }

        if (transaction.TransactionStatus != TransactionStatus.Pending
            && transaction.TransactionStatus != TransactionStatus.Late
            && !loggedUser.UserIsAdmin)
        {
            return new ApiResult<TransactionDetailResponseDto>(
                InternalResultCode.TRANSACTION_NOT_PENDING,
                HttpStatusCode.BadRequest,
                null
            );
        }

        transaction = await _transactionRepository.UpdateStatusAsync(transaction, dto.TransactionStatus, dto.TransactionActualReceivedPoints, dto.TransactionStatusEffectiveDate, currentUserId.ToString());

        bool saved = await _unitOfWork.CommitAsync();

        if (!saved)
            return new ApiResult<TransactionDetailResponseDto>(
                InternalResultCode.DATABASE_CONNECTION,
                HttpStatusCode.InternalServerError,
                null
            );

        _logger.LogInformation("Updated status of transaction {TransactionId} for user {UserId} to {NewStatus}.", transactionId, userId, dto.TransactionStatus);

        return new ApiResult<TransactionDetailResponseDto>(
            InternalResultCode.NO_ERROR,
            HttpStatusCode.OK,
            ToDetailDto(transaction)
        );
    }

    /// <summary>
    /// Soft-deletes a transaction (and its media rows).
    /// </summary>
    public async Task<ApiResult<TransactionDetailResponseDto>> DeleteAsync(Guid userId, Guid transactionId, Guid currentUserId)
    {
        User? loggedUser = await _userRepository.GetByIdAsync(currentUserId);

        if (loggedUser == null)
        {
            return new ApiResult<TransactionDetailResponseDto>(
                InternalResultCode.UNLOGGED,
                HttpStatusCode.Unauthorized,
                null
            );
        }

        if (userId != currentUserId && !loggedUser.UserIsAdmin)
        {
            _logger.LogWarning("User {CurrentUserId} attempted to delete transaction {TransactionId} for user {UserId} without permission.", currentUserId, transactionId, userId);

            return new ApiResult<TransactionDetailResponseDto>(
                InternalResultCode.NOT_ALLOWED_TO_EDIT_USER,
                HttpStatusCode.Forbidden,
                null
            );
        }

        Transaction? transaction = await _transactionRepository.GetCompleteByIdAsync(transactionId);

        if (transaction == null || transaction.UserId != userId)
        {
            return new ApiResult<TransactionDetailResponseDto>(
                InternalResultCode.ENTITY_NOT_FOUND,
                HttpStatusCode.NotFound,
                null
            );
        }

        await _transactionRepository.DeleteAsync(transaction, currentUserId.ToString());

        bool saved = await _unitOfWork.CommitAsync();

        if (!saved)
            return new ApiResult<TransactionDetailResponseDto>(
                InternalResultCode.DATABASE_CONNECTION,
                HttpStatusCode.InternalServerError,
                null
            );

        _logger.LogInformation("Deleted transaction {TransactionId} for user {UserId} by user {CurrentUserId}.", transactionId, userId, currentUserId);

        return new ApiResult<TransactionDetailResponseDto>(
            InternalResultCode.NO_ERROR,
            HttpStatusCode.OK,
            ToDetailDto(transaction)
        );
    }

    // ── Media ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Validates ownership and the file content, uploads it to storage and adds it to the transaction.
    /// </summary>
    public async Task<ApiResult<TransactionMediaDto>> AddMediaAsync(Guid userId, Guid transactionId, IFormFile file, Guid currentUserId)
    {
        (ApiResult<TransactionMediaDto>? error, Transaction? transaction) = await GetOwnedTransactionAsync<TransactionMediaDto>(userId, transactionId, currentUserId);
        if (error != null) return error;

        // Closed transactions only lose receipts (retention): no new files.
        if (IsClosed(transaction!))
            return new ApiResult<TransactionMediaDto>(InternalResultCode.TRANSACTION_NOT_PENDING, HttpStatusCode.BadRequest, null);

        int currentCount = await _transactionMediaRepository.GetByTransactionIdAsync(transactionId).CountAsync();
        if (currentCount >= MediaFileInspector.MaxMediaPerTransaction)
        {
            return new ApiResult<TransactionMediaDto>(InternalResultCode.INVALID_INPUT, HttpStatusCode.BadRequest, null);
        }

        TransactionMediaFileType? fileType = await MediaFileInspector.DetectTypeAsync(file);
        if (fileType == null)
        {
            return new ApiResult<TransactionMediaDto>(InternalResultCode.INVALID_TYPE, HttpStatusCode.BadRequest, null);
        }

        string fileUrl = await _storageService.UploadMediaAsync(file, fileType.Value, userId, transactionId);

        TransactionMedia newMedia = await _transactionMediaRepository.CreateAsync(transaction!, new UpsertTransactionMediaRequestDto
        {
            TransactionMediaFileUrl = fileUrl,
            TransactionMediaFileType = fileType.Value,
            TransactionMediaDisplayOrder = (short)currentCount
        }, currentUserId.ToString());

        bool saved;
        try
        {
            saved = await _unitOfWork.CommitAsync();
        }
        catch
        {
            await TryDeleteFilesAsync([fileUrl]);
            throw;
        }

        if (!saved)
        {
            await TryDeleteFilesAsync([fileUrl]);
            return new ApiResult<TransactionMediaDto>(InternalResultCode.DATABASE_CONNECTION, HttpStatusCode.InternalServerError, null);
        }

        _logger.LogInformation("Added media {MediaId} to transaction {TransactionId}.", newMedia.TransactionMediaId, transactionId);

        TransactionMediaDto resultDto = newMedia.Adapt<TransactionMediaDto>();
        SignMediaUrls([resultDto]);

        return new ApiResult<TransactionMediaDto>(InternalResultCode.NO_ERROR, HttpStatusCode.Created, resultDto);
    }

    /// <summary>
    /// Synchronizes the transaction media ("Salvar" on the Mídias screen): keeps the media listed in
    /// <paramref name="keepMediaIds"/> (in that order), removes the others and appends <paramref name="newFiles"/>.
    /// Files of removed media are deleted from storage after the database commit.
    /// </summary>
    public async Task<ApiResult<IEnumerable<TransactionMediaDto>>> ReplaceMediaAsync(Guid userId, Guid transactionId, IReadOnlyList<Guid> keepMediaIds, IReadOnlyList<IFormFile> newFiles, Guid currentUserId)
    {
        (ApiResult<IEnumerable<TransactionMediaDto>>? error, Transaction? transaction) = await GetOwnedTransactionAsync<IEnumerable<TransactionMediaDto>>(userId, transactionId, currentUserId);
        if (error != null) return error;

        // Closed transactions only lose receipts (retention, or a removal through DeleteMedia): no new files.
        if (IsClosed(transaction!))
            return new ApiResult<IEnumerable<TransactionMediaDto>>(InternalResultCode.TRANSACTION_NOT_PENDING, HttpStatusCode.BadRequest, null);

        List<Guid> existingIds = await _transactionMediaRepository.GetByTransactionIdAsync(transactionId)
            .Select(m => m.TransactionMediaId)
            .ToListAsync();

        List<Guid> keptIds = keepMediaIds.Distinct().Where(existingIds.Contains).ToList();

        if (keptIds.Count + newFiles.Count > MediaFileInspector.MaxMediaPerTransaction)
        {
            return new ApiResult<IEnumerable<TransactionMediaDto>>(InternalResultCode.INVALID_INPUT, HttpStatusCode.BadRequest, null);
        }

        // Validate every file before uploading anything.
        List<(IFormFile File, TransactionMediaFileType Type)> validated = new();
        foreach (IFormFile file in newFiles)
        {
            TransactionMediaFileType? fileType = await MediaFileInspector.DetectTypeAsync(file);
            if (fileType == null)
            {
                return new ApiResult<IEnumerable<TransactionMediaDto>>(InternalResultCode.INVALID_TYPE, HttpStatusCode.BadRequest, null);
            }
            validated.Add((file, fileType.Value));
        }

        List<string> uploadedUrls = new();
        List<UpsertTransactionMediaRequestDto> newMedias = new();
        List<TransactionMedia> removedMedias;
        bool saved;

        try
        {
            foreach ((IFormFile file, TransactionMediaFileType type) in validated)
            {
                string fileUrl = await _storageService.UploadMediaAsync(file, type, userId, transactionId);
                uploadedUrls.Add(fileUrl);
                newMedias.Add(new UpsertTransactionMediaRequestDto
                {
                    TransactionMediaFileUrl = fileUrl,
                    TransactionMediaFileType = type
                });
            }

            removedMedias = await _transactionMediaRepository.ReplaceAsync(transaction!, keptIds, newMedias, currentUserId.ToString());
            bool committed = await _unitOfWork.CommitAsync();

            // A save with nothing added/removed (only re-ordering, or no change at all) may affect 0 rows.
            saved = committed || (newMedias.Count == 0 && removedMedias.Count == 0);
        }
        catch
        {
            await TryDeleteFilesAsync(uploadedUrls);
            throw;
        }

        if (!saved)
        {
            await TryDeleteFilesAsync(uploadedUrls);
            return new ApiResult<IEnumerable<TransactionMediaDto>>(InternalResultCode.DATABASE_CONNECTION, HttpStatusCode.InternalServerError, null);
        }

        await TryDeleteFilesAsync(removedMedias.Select(m => m.TransactionMediaFileUrl));

        List<TransactionMedia> savedMedias = await _transactionMediaRepository.GetByTransactionIdAsync(transactionId).ToListAsync();
        List<TransactionMediaDto> mediaDtos = savedMedias.Adapt<List<TransactionMediaDto>>();
        SignMediaUrls(mediaDtos);

        _logger.LogInformation("Synchronized media for transaction {TransactionId}: kept {Kept}, added {Added}, removed {Removed}.",
            transactionId, keptIds.Count, newMedias.Count, removedMedias.Count);

        return new ApiResult<IEnumerable<TransactionMediaDto>>(InternalResultCode.NO_ERROR, HttpStatusCode.OK, mediaDtos);
    }

    /// <summary>
    /// Removes a single media entry and its file in storage.
    /// </summary>
    public async Task<ApiResult<TransactionMediaDto>> DeleteMediaAsync(Guid userId, Guid transactionId, Guid transactionMediaId, Guid currentUserId)
    {
        (ApiResult<TransactionMediaDto>? error, _) = await GetOwnedTransactionAsync<TransactionMediaDto>(userId, transactionId, currentUserId);
        if (error != null) return error;

        TransactionMedia? media = await _transactionMediaRepository.GetByIdAsync(transactionMediaId);

        if (media == null || media.TransactionId != transactionId)
            return new ApiResult<TransactionMediaDto>(InternalResultCode.ENTITY_NOT_FOUND, HttpStatusCode.NotFound, null);

        await _transactionMediaRepository.DeleteAsync(media, currentUserId.ToString());

        bool saved = await _unitOfWork.CommitAsync();

        if (!saved)
            return new ApiResult<TransactionMediaDto>(InternalResultCode.DATABASE_CONNECTION, HttpStatusCode.InternalServerError, null);

        await TryDeleteFilesAsync([media.TransactionMediaFileUrl]);

        _logger.LogInformation("Deleted media {MediaId} from transaction {TransactionId}.", transactionMediaId, transactionId);

        TransactionMediaDto deletedDto = media.Adapt<TransactionMediaDto>();
        deletedDto.TransactionMediaFileUrl = null; // the file no longer exists

        return new ApiResult<TransactionMediaDto>(InternalResultCode.NO_ERROR, HttpStatusCode.OK, deletedDto);
    }

    // ── Helpers ───────────────────────────────────────────────────────────

    /// <summary>
    /// Loads the caller and the transaction and checks that the caller may change its media
    /// (owner or admin). Runs before any file reaches storage.
    /// </summary>
    private async Task<(ApiResult<T>? Error, Transaction? Transaction)> GetOwnedTransactionAsync<T>(Guid userId, Guid transactionId, Guid currentUserId)
    {
        User? loggedUser = await _userRepository.GetByIdAsync(currentUserId);

        if (loggedUser == null)
            return (new ApiResult<T>(InternalResultCode.UNLOGGED, HttpStatusCode.Unauthorized, default), null);

        if (userId != currentUserId && !loggedUser.UserIsAdmin)
            return (new ApiResult<T>(InternalResultCode.NOT_ALLOWED_TO_EDIT_USER, HttpStatusCode.Forbidden, default), null);

        Transaction? transaction = await _transactionRepository.GetByIdAsync(transactionId);

        if (transaction == null || transaction.UserId != userId)
            return (new ApiResult<T>(InternalResultCode.ENTITY_NOT_FOUND, HttpStatusCode.NotFound, default), null);

        return (null, transaction);
    }

    private static bool IsClosed(Transaction transaction) =>
        transaction.TransactionStatus is TransactionStatus.Received or TransactionStatus.Disputed;

    private TransactionDetailResponseDto ToDetailDto(Transaction transaction)
    {
        TransactionDetailResponseDto dto = transaction.Adapt<TransactionDetailResponseDto>();

        if (dto.Medias != null)
            SignMediaUrls(dto.Medias);

        return dto;
    }

    private async Task TryDeleteFilesAsync(IEnumerable<string> fileUrls)
    {
        foreach (string fileUrl in fileUrls)
        {
            try
            {
                await _storageService.DeleteFileAsync(fileUrl);
            }
            catch (Exception ex)
            {
                // Best effort: an orphaned file must not fail a request whose data is already consistent.
                _logger.LogWarning(ex, "Failed to delete file {FileUrl} from storage.", fileUrl);
            }
        }
    }

    private void SignMediaUrls(IEnumerable<TransactionMediaDto> mediaDtos)
    {
        string bucket = _storageService.MediaBucket;
        string bucketPrefix = $"/{bucket}/";

        foreach (TransactionMediaDto media in mediaDtos)
        {
            if (string.IsNullOrEmpty(media.TransactionMediaFileUrl)) continue;

            if (media.TransactionMediaFileUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase)) continue;

            string objectKey = media.TransactionMediaFileUrl.StartsWith(bucketPrefix, StringComparison.OrdinalIgnoreCase)
                ? media.TransactionMediaFileUrl[bucketPrefix.Length..]
                : media.TransactionMediaFileUrl.TrimStart('/');

            media.TransactionMediaFileUrl = _storageService.GeneratePreSignedUrl(bucket, objectKey);
        }
    }
}
