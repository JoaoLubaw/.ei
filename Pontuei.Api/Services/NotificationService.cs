using System.Net;
using Mapster;
using Microsoft.EntityFrameworkCore;
using Pontuei.Shared.Dtos;
using Pontuei.Shared.Dtos.Objects;
using Pontuei.Shared.Dtos.Requests;
using Pontuei.Shared.Dtos.Responses;
using Pontuei.Api.Commons;
using Pontuei.Api.Interfaces.Repositories;
using Pontuei.Api.Interfaces.Services;
using Pontuei.Api.Models;

namespace Pontuei.Api.Services;

/// <summary>
/// 
/// </summary>
public class NotificationService : INotificationService
{
    private readonly INotificationRepository _notificationRepository;
    private readonly IUserRepository _userRepository;
    private readonly IUserSessionRepository _userSessionRepository;
    private readonly ITransactionRepository _transactionRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IPushNotificationService _pushNotificationService;
    private readonly ILogger<NotificationService> _logger;

    public NotificationService(
        INotificationRepository notificationRepository,
        IUserRepository userRepository,
        IUserSessionRepository userSessionRepository,
        ITransactionRepository transactionRepository,
        IUnitOfWork unitOfWork,
        IPushNotificationService pushNotificationService,
        ILogger<NotificationService> logger
    )
    {
        _notificationRepository = notificationRepository;
        _userRepository = userRepository;
        _userSessionRepository = userSessionRepository;
        _transactionRepository = transactionRepository;
        _unitOfWork = unitOfWork;
        _pushNotificationService = pushNotificationService;
        _logger = logger;
    }

    /// <summary>
    /// Returns all notifications for the authenticated user, ordered by
    /// creation time descending, as shown on the "Notificações" screen.
    /// </summary>
    public async Task<ApiResult<GetNotificationsResponseDto>> GetByUserIdAsync(Guid userId, GetNotificationsRequestDto dto, Guid currentUserId)
    {
        User? loggedUser = await _userRepository.GetByIdAsync(currentUserId);

        if (loggedUser == null)
        {
            _logger.LogWarning("User with ID {UserId} not found.", currentUserId);

            return new ApiResult<GetNotificationsResponseDto>(
                InternalResultCode.UNLOGGED,
                HttpStatusCode.Unauthorized,
                null
            );
        }

        if (userId != currentUserId && !loggedUser.UserIsAdmin)
        {
            _logger.LogWarning("User {CurrentUserId} attempted to access notifications for user {UserId} without permission.", currentUserId, userId);

            return new ApiResult<GetNotificationsResponseDto>(
                InternalResultCode.NOT_ALLOWED_TO_GET_THIS_USER,
                HttpStatusCode.Forbidden,
                null
            );
        }

        (dto.Page, dto.Size) = Pagination.Normalize(dto.Page, dto.Size);

        IQueryable<Notification> query = _notificationRepository.GetByUserIdAsync(userId);
        query = ApplyFilters(query, dto);

        int totalElements = await query.CountAsync();
        int totalPages = Pagination.TotalPages(totalElements, dto.Size);
        int skip = Pagination.Skip(dto.Page, dto.Size);

        List<Notification> notifications = await query
            .Skip(skip)
            .Take(dto.Size)
            .ToListAsync();

        List<NotificationDto> notificationDtos = notifications.Adapt<List<NotificationDto>>();

        _logger.LogInformation("Retrieved {Count} notifications for page {Page} with size {Size}. Total elements: {TotalElements}, Total pages: {TotalPages} For user {UserId}.",
            notificationDtos.Count, dto.Page, dto.Size, totalElements, totalPages, currentUserId);

        return new ApiResult<GetNotificationsResponseDto>(
            InternalResultCode.NO_ERROR,
            HttpStatusCode.OK,
            new GetNotificationsResponseDto
            {
                Notifications = notificationDtos,
                Page = dto.Page,
                Size = dto.Size,
                UnreadCount = await _notificationRepository.CountUnreadByUserIdAsync(userId),
                TotalElements = totalElements,
                TotalPages = totalPages
            }
        );
    }

    private IQueryable<Notification> ApplyFilters(IQueryable<Notification> query, GetNotificationsRequestDto dto)
    {
        if (dto.Filters == null)
            return query;

        if (dto.Filters.NotificationId.HasValue)
        {
            query = query.Where(n => n.NotificationId == dto.Filters.NotificationId.Value);
        }

        if (dto.Filters.TransactionId.HasValue)
        {
            query = query.Where(n => n.TransactionId == dto.Filters.TransactionId.Value);
        }

        if (dto.Filters.LoyaltyProgramId.HasValue)
        {
            query = query.Where(n => n.LoyaltyProgramId == dto.Filters.LoyaltyProgramId.Value);
        }

        if (dto.Filters.NotificationIsRead.HasValue)
        {
            query = query.Where(n => n.NotificationIsRead == dto.Filters.NotificationIsRead.Value);
        }

        return query;
    }

    // ── Read-state mutations ──────────────────────────────────────────────

    /// <summary>
    /// Marks a single notification as read.
    /// Typically triggered when the user taps a notification row.
    /// </summary>
    /// <exception cref="KeyNotFoundException">Thrown when the notification is not found.</exception>
    /// <exception cref="UnauthorizedAccessException">Thrown when the notification does not belong to <paramref name="userId"/>.</exception>
    public async Task<ApiResult<NotificationDto>> MarkAsReadAsync(Guid userId, Guid notificationId, Guid currentUserId)
    {
        User? loggedUser = await _userRepository.GetByIdAsync(currentUserId);

        if (loggedUser == null)
        {
            _logger.LogWarning("User with ID {UserId} not found.", currentUserId);

            return new ApiResult<NotificationDto>(
                InternalResultCode.UNLOGGED,
                HttpStatusCode.Unauthorized,
                null
            );
        }

        Notification? notification = await _notificationRepository.GetByIdAsync(notificationId);

        if (notification == null)
        {
            _logger.LogWarning("Notification with ID {NotificationId} not found for user {UserId}.", notificationId, currentUserId);

            return new ApiResult<NotificationDto>(
                InternalResultCode.ENTITY_NOT_FOUND,
                HttpStatusCode.NotFound,
                null
            );
        }

        if (notification.UserId != userId)
        {
            _logger.LogWarning("User with ID {UserId} attempted to mark notification {NotificationId} as read, but it belongs to user {OwnerId}.", currentUserId, notificationId, notification.UserId);

            return new ApiResult<NotificationDto>(
                InternalResultCode.NOT_ALLOWED_TO_CREATE_OR_EDIT_ITEM,
                HttpStatusCode.Forbidden,
                null
            );
        }

        await _notificationRepository.MarkAsReadAsync(notification, loggedUser.UserName);
        await _unitOfWork.CommitAsync();

        return new ApiResult<NotificationDto>(
            InternalResultCode.NO_ERROR,
            HttpStatusCode.OK,
            notification.Adapt<NotificationDto>()
        );

    }

    /// <summary>
    /// Marks all of the user's unread notifications as read.
    /// Triggered by "Marcar todas as notificações como lidas" at the bottom of the screen.
    /// Returns a summary with the number of rows updated.
    /// </summary>
    public async Task<ApiResult<GetNotificationsResponseDto>> MarkAllAsReadAsync(GetNotificationsRequestDto requestDto, Guid userId, Guid currentUserId)
    {
        User? loggedUser = await _userRepository.GetByIdAsync(currentUserId);

        if (loggedUser == null)
        {
            _logger.LogWarning("User with ID {UserId} not found.", currentUserId);

            return new ApiResult<GetNotificationsResponseDto>(
                InternalResultCode.UNLOGGED,
                HttpStatusCode.Unauthorized,
                null
            );
        }

        if (userId != currentUserId && !loggedUser.UserIsAdmin)
        {
            _logger.LogWarning("User {CurrentUserId} attempted to mark all notifications as read for user {UserId} without permission.", currentUserId, userId);

            return new ApiResult<GetNotificationsResponseDto>(
                InternalResultCode.NOT_ALLOWED_TO_GET_THIS_USER,
                HttpStatusCode.Forbidden,
                null
            );
        }

        int updatedCount = await _notificationRepository.MarkAllAsReadAsync(userId, loggedUser.UserName);
        await _unitOfWork.CommitAsync();

        _logger.LogInformation("Marked all notifications as read for user {UserId}. Total updated: {UpdatedCount}.", currentUserId, updatedCount);

        (requestDto.Page, requestDto.Size) = Pagination.Normalize(requestDto.Page, requestDto.Size);

        IQueryable<Notification> query = _notificationRepository.GetByUserIdAsync(userId);
        query = ApplyFilters(query, requestDto);

        int totalElements = await query.CountAsync();
        int totalPages = Pagination.TotalPages(totalElements, requestDto.Size);
        int skip = Pagination.Skip(requestDto.Page, requestDto.Size);

        List<Notification> notifications = await query
            .Skip(skip)
            .Take(requestDto.Size)
            .ToListAsync();

        List<NotificationDto> notificationDtos = notifications.Adapt<List<NotificationDto>>();
        return new ApiResult<GetNotificationsResponseDto>(
            InternalResultCode.NO_ERROR,
            HttpStatusCode.OK,
            new GetNotificationsResponseDto
            {
                Notifications = notificationDtos,
                Page = requestDto.Page,
                Size = requestDto.Size,
                TotalElements = totalElements,
                UnreadCount = 0,
                TotalPages = totalPages
            }
        );

    }

    public async Task<ApiResult<int>> GetUnreadCountAsync(Guid userId, Guid currentUserId)
    {
        User? loggedUser = await _userRepository.GetByIdAsync(currentUserId);

        if (loggedUser == null)
        {
            _logger.LogWarning("User with ID {UserId} not found.", currentUserId);

            return new ApiResult<int>(
                InternalResultCode.UNLOGGED,
                HttpStatusCode.Unauthorized,
                0
            );
        }

        int unreadCount = await _notificationRepository.CountUnreadByUserIdAsync(userId);

        return new ApiResult<int>(
            InternalResultCode.NO_ERROR,
            HttpStatusCode.OK,
            unreadCount
        );
    }

    /// <summary>
    /// [ADMIN / TEST] Creates a notification for the given user (optionally linked to one of their
    /// transactions) and pushes it to every active device of that user.
    /// </summary>
    public async Task<ApiResult<NotificationDto>> SendTestNotificationAsync(
        Guid userId, Guid? transactionId, Guid currentUserId)
    {
        User? loggedUser = await _userRepository.GetByIdAsync(currentUserId);
        if (loggedUser == null)
        {
            return new ApiResult<NotificationDto>(InternalResultCode.UNLOGGED, HttpStatusCode.Unauthorized, null);
        }

        if (!loggedUser.UserIsAdmin)
        {
            _logger.LogWarning("Non-admin user {UserId} attempted to send a test notification.", currentUserId);
            return new ApiResult<NotificationDto>(InternalResultCode.NOT_ADMIN, HttpStatusCode.Forbidden, null);
        }

        User? targetUser = await _userRepository.GetByIdAsync(userId);
        if (targetUser == null)
        {
            return new ApiResult<NotificationDto>(InternalResultCode.ENTITY_NOT_FOUND, HttpStatusCode.NotFound, null);
        }

        Transaction? transaction = null;
        if (transactionId.HasValue)
        {
            transaction = await _transactionRepository.GetCompleteByIdAsync(transactionId.Value);
            if (transaction == null || transaction.UserId != userId)
            {
                return new ApiResult<NotificationDto>(InternalResultCode.ENTITY_NOT_FOUND, HttpStatusCode.NotFound, null);
            }
        }

        string message = transaction == null
            ? "Esta é uma notificação de teste do .ei."
            : $"[Teste] O prazo para creditação dos pontos da sua compra em \"{transaction.TransactionStore}\" " +
              $"({transaction.LoyaltyProgram?.LoyaltyProgramName ?? "programa de pontos"}) expirou.";

        Notification notification = await _notificationRepository.CreateAsync(new NotificationDto
        {
            UserId = userId,
            TransactionId = transaction?.TransactionId,
            LoyaltyProgramId = transaction?.LoyaltyProgramId,
            NotificationMessage = message,
            NotificationPointsAmount = transaction == null ? null : (int)transaction.TransactionEstimatedPoints
        }, loggedUser.UserId.ToString());

        await _unitOfWork.CommitAsync();

        List<string> tokens = await _userSessionRepository.GetActiveByUserIdAsync(userId)
            .Where(s => s.UserSessionPushNotificationToken != null)
            .Select(s => s.UserSessionPushNotificationToken!)
            .Distinct()
            .ToListAsync();

        foreach (string token in tokens)
        {
            try
            {
                await _pushNotificationService.SendAsync(token, "Notificação de teste", message);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to push test notification to a device of user {UserId}.", userId);
            }
        }

        _logger.LogInformation("Test notification {NotificationId} created for user {UserId} ({DeviceCount} device(s)).",
            notification.NotificationId, userId, tokens.Count);

        return new ApiResult<NotificationDto>(InternalResultCode.NO_ERROR, HttpStatusCode.Created, notification.Adapt<NotificationDto>());
    }
}
