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
using Pontuei.Shared.Common;

namespace Pontuei.Api.Services;

public class UserService : IUserService
{
    private static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(15);

    private readonly IUserRepository _userRepository;
    private readonly IVerificationCodeRepository _verificationCodeRepository;
    private readonly IUserSessionRepository _userSessionRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IEmailService _emailService;
    private readonly ITransactionRepository _transactionRepository;
    private readonly INotificationRepository _notificationRepository;
    private readonly IUserLoyaltyProgramRepository _userLoyaltyProgramRepository;
    private readonly IStorageService _storageService;
    private readonly ILogger<UserService> _logger;

    public UserService(
        IUserRepository userRepository,
        IVerificationCodeRepository verificationCodeRepository,
        IUserSessionRepository userSessionRepository,
        IUnitOfWork unitOfWork,
        IEmailService emailService,
        ITransactionRepository transactionRepository,
        INotificationRepository notificationRepository,
        IUserLoyaltyProgramRepository userLoyaltyProgramRepository,
        IStorageService storageService,
        ILogger<UserService> logger)
    {
        _userRepository = userRepository;
        _verificationCodeRepository = verificationCodeRepository;
        _userSessionRepository = userSessionRepository;
        _unitOfWork = unitOfWork;
        _emailService = emailService;
        _transactionRepository = transactionRepository;
        _notificationRepository = notificationRepository;
        _userLoyaltyProgramRepository = userLoyaltyProgramRepository;
        _storageService = storageService;
        _logger = logger;
    }

    /// <summary>
    /// Returns a paginated list of users (admin). Non-admins only get their own record.
    /// </summary>
    public async Task<ApiResult<GetUsersResponseDto>> GetUsers(GetUsersRequestDto dto, Guid currentUserId)
    {
        User? loggedUser = await _userRepository.GetByIdAsync(currentUserId);

        if (loggedUser == null)
        {
            return new ApiResult<GetUsersResponseDto>(InternalResultCode.UNLOGGED, HttpStatusCode.Unauthorized, null);
        }

        if (!loggedUser.UserIsAdmin)
        {
            return new ApiResult<GetUsersResponseDto>(
                InternalResultCode.NO_ERROR,
                HttpStatusCode.OK,
                new GetUsersResponseDto
                {
                    TotalElements = 1,
                    TotalPages = 1,
                    Users = new List<UserDto> { loggedUser.Adapt<UserDto>() }
                }
            );
        }

        (dto.Page, dto.Size) = Pagination.Normalize(dto.Page, dto.Size);

        IQueryable<User> query = ApplyFilters(_userRepository.GetAllUsers(), dto);

        int totalElements = await query.CountAsync();

        List<User> users = await query
            .OrderBy(u => u.UserName)
            .Skip(Pagination.Skip(dto.Page, dto.Size))
            .Take(dto.Size)
            .ToListAsync();

        return new ApiResult<GetUsersResponseDto>(
            InternalResultCode.NO_ERROR,
            HttpStatusCode.OK,
            new GetUsersResponseDto
            {
                TotalElements = totalElements,
                TotalPages = Pagination.TotalPages(totalElements, dto.Size),
                Users = users.Adapt<List<UserDto>>()
            }
        );
    }

    private static IQueryable<User> ApplyFilters(IQueryable<User> query, GetUsersRequestDto dto)
    {
        UserFiltersDto? filters = dto.Filters;

        if (filters == null)
            return query;

        if (filters.UserId.HasValue)
            query = query.Where(u => u.UserId == filters.UserId.Value);

        if (!string.IsNullOrEmpty(filters.UserEmail))
            query = query.Where(p => EF.Functions.ILike(p.UserEmail, filters.UserEmail + "%"));

        if (!string.IsNullOrEmpty(filters.UserName))
            query = query.Where(p => EF.Functions.ILike(p.UserName, filters.UserName + "%"));

        if (!string.IsNullOrEmpty(filters.UserPhoneNumber))
            query = query.Where(p => p.UserPhoneNumber != null && EF.Functions.ILike(p.UserPhoneNumber, filters.UserPhoneNumber + "%"));

        if (filters.UserIsAdmin.HasValue)
            query = query.Where(u => u.UserIsAdmin == filters.UserIsAdmin.Value);

        if (filters.UserEmailVerified.HasValue)
            query = query.Where(u => u.UserEmailVerified == filters.UserEmailVerified.Value);

        return query;
    }

    /// <summary>
    /// Returns a user summary by ID (self or admin), including a pending e-mail change if any.
    /// </summary>
    public async Task<ApiResult<UserDto>> GetByIdAsync(Guid userId, Guid currentUserId)
    {
        User? loggedUser = await _userRepository.GetByIdAsync(currentUserId);

        if (loggedUser == null)
        {
            return new ApiResult<UserDto>(InternalResultCode.UNLOGGED, HttpStatusCode.Unauthorized, null);
        }

        if (!loggedUser.UserIsAdmin && loggedUser.UserId != userId)
        {
            _logger.LogWarning("User {UserId} attempted to access user {TargetUserId} without permission.", currentUserId, userId);

            return new ApiResult<UserDto>(InternalResultCode.NOT_ALLOWED_TO_GET_THIS_USER, HttpStatusCode.Forbidden, null);
        }

        User? user = userId == currentUserId ? loggedUser : await _userRepository.GetByIdAsync(userId);

        if (user == null)
        {
            return new ApiResult<UserDto>(InternalResultCode.ENTITY_NOT_FOUND, HttpStatusCode.NotFound, null);
        }

        VerificationCode? pendingCode = await _verificationCodeRepository.GetPendingAsync(
            user.UserId,
            VerificationCodeType.EmailChangeConfirmation
        );

        UserDto userDto = user.Adapt<UserDto>();
        userDto.PendingEmail = pendingCode?.VerificationCodePayload;

        return new ApiResult<UserDto>(InternalResultCode.NO_ERROR, HttpStatusCode.OK, userDto);
    }

    /// <summary>
    /// Registers a new account. The verification e-mail is best-effort: if it fails, the account is
    /// still created (the user can ask for a new code), so a retry never hits "e-mail already taken".
    /// </summary>
    public async Task<ApiResult<UserDto>> RegisterAsync(CreateUserRequestDto dto, Guid? currentUserId)
    {
        if (currentUserId != null)
        {
            User? loggedUser = await _userRepository.GetByIdAsync(currentUserId.Value);

            if (loggedUser == null || !loggedUser.UserIsAdmin)
            {
                return new ApiResult<UserDto>(InternalResultCode.NOT_ADMIN, HttpStatusCode.Forbidden, null);
            }
        }

        if (!dto.IsValid())
        {
            return new ApiResult<UserDto>(InternalResultCode.MISSING_INFORMATION, HttpStatusCode.BadRequest, null);
        }

        dto.UserEmail = dto.UserEmail.Trim();
        dto.UserName = dto.UserName.Trim();

        if (!dto.IsValidEmail())
        {
            return new ApiResult<UserDto>(InternalResultCode.INVALID_USER_EMAIL, HttpStatusCode.BadRequest, null);
        }

        if (!dto.IsValidPassword())
        {
            return new ApiResult<UserDto>(InternalResultCode.INVALID_USER_PASSWORD, HttpStatusCode.BadRequest, null);
        }

        if (!dto.PasswordsMatch())
        {
            return new ApiResult<UserDto>(InternalResultCode.PASSWORDS_DO_NOT_MATCH, HttpStatusCode.BadRequest, null);
        }

        if (!string.IsNullOrEmpty(dto.UserPhoneNumber) && !dto.IsValidPhoneNumber())
        {
            return new ApiResult<UserDto>(InternalResultCode.INVALID_USER_PHONE_NUMBER, HttpStatusCode.BadRequest, null);
        }

        if (dto.UserIsAdmin == true && currentUserId == null)
        {
            return new ApiResult<UserDto>(InternalResultCode.NOT_ADMIN, HttpStatusCode.Forbidden, null);
        }

        // Include deleted rows: the e-mail column is UNIQUE across all rows.
        if (await _userRepository.GetByEmailAsync(dto.UserEmail, verifyNotDeleted: false) != null)
        {
            return new ApiResult<UserDto>(InternalResultCode.EMAIL_ALREADY_TAKEN, HttpStatusCode.Conflict, null);
        }

        User newUser = await _userRepository.CreateAsync(dto, BCrypt.Net.BCrypt.HashPassword(dto.Password), currentUserId?.ToString() ?? "Own-Registration");

        string confirmationCode = ValidationUtils.Generate6DigitCode();

        await _verificationCodeRepository.CreateAsync(
            userId: newUser.UserId,
            type: VerificationCodeType.EmailConfirmation,
            code: ValidationUtils.HashToken(confirmationCode),
            payload: null,
            expiresAt: DateTime.UtcNow.Add(CodeLifetime),
            createdBy: currentUserId?.ToString() ?? newUser.UserId.ToString()
        );

        bool saved = await _unitOfWork.CommitAsync();

        if (!saved)
        {
            _logger.LogError("Failed to commit new user registration.");

            return new ApiResult<UserDto>(InternalResultCode.DATABASE_CONNECTION, HttpStatusCode.InternalServerError, null);
        }

        try
        {
            await _emailService.SendVerificationEmailAsync(newUser.UserEmail, newUser.UserName, confirmationCode);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Account {UserId} created but the verification e-mail failed; the user can request a new code.", newUser.UserId);
        }

        return new ApiResult<UserDto>(InternalResultCode.NO_ERROR, HttpStatusCode.Created, newUser.Adapt<UserDto>());
    }

    /// <summary>
    /// Applies partial updates from the "Informações de conta" screen.
    /// A new e-mail is not applied immediately: a confirmation code is sent to it and the change
    /// happens on <c>/auth/verify-email</c>.
    /// </summary>
    public async Task<ApiResult<UserDto>> UpdateAsync(Guid userId, UpdateUserRequestDto dto, Guid currentUserId)
    {
        User? loggedUser = await _userRepository.GetByIdAsync(currentUserId);

        if (loggedUser == null)
        {
            return new ApiResult<UserDto>(InternalResultCode.UNLOGGED, HttpStatusCode.Unauthorized, null);
        }

        if (!loggedUser.UserIsAdmin && loggedUser.UserId != userId)
        {
            _logger.LogWarning("User {UserId} attempted to update user {TargetUserId} without permission.", currentUserId, userId);

            return new ApiResult<UserDto>(InternalResultCode.NOT_ALLOWED_TO_EDIT_USER, HttpStatusCode.Forbidden, null);
        }

        User? userToUpdate = userId == currentUserId ? loggedUser : await _userRepository.GetByIdAsync(userId);

        if (userToUpdate == null)
        {
            return new ApiResult<UserDto>(InternalResultCode.ENTITY_NOT_FOUND, HttpStatusCode.NotFound, null);
        }

        // ── Validate everything before changing anything ──

        if (dto.UserName != null && (string.IsNullOrWhiteSpace(dto.UserName) || dto.UserName.Trim().Length > 100))
        {
            return new ApiResult<UserDto>(InternalResultCode.INVALID_INPUT, HttpStatusCode.BadRequest, null);
        }

        if (!string.IsNullOrEmpty(dto.UserPhoneNumber) && !dto.IsValidPhoneNumber())
        {
            return new ApiResult<UserDto>(InternalResultCode.INVALID_USER_PHONE_NUMBER, HttpStatusCode.BadRequest, null);
        }

        string? newEmail = null;
        string? emailChangeCode = null;

        if (dto.UserEmail != null)
        {
            dto.UserEmail = dto.UserEmail.Trim();

            if (!dto.IsValidEmail())
            {
                return new ApiResult<UserDto>(InternalResultCode.INVALID_USER_EMAIL, HttpStatusCode.BadRequest, null);
            }

            if (!string.Equals(dto.UserEmail, userToUpdate.UserEmail, StringComparison.OrdinalIgnoreCase))
            {
                if (await _userRepository.GetByEmailAsync(dto.UserEmail, verifyNotDeleted: false) != null)
                {
                    return new ApiResult<UserDto>(InternalResultCode.EMAIL_ALREADY_TAKEN, HttpStatusCode.Conflict, null);
                }

                newEmail = dto.UserEmail;
                emailChangeCode = ValidationUtils.Generate6DigitCode();

                await _verificationCodeRepository.InvalidatePendingAsync(userToUpdate.UserId, VerificationCodeType.EmailChangeConfirmation, currentUserId.ToString());
                await _verificationCodeRepository.CreateAsync(
                    userId: userToUpdate.UserId,
                    type: VerificationCodeType.EmailChangeConfirmation,
                    code: ValidationUtils.HashToken(emailChangeCode),
                    payload: newEmail,
                    expiresAt: DateTime.UtcNow.Add(CodeLifetime),
                    createdBy: currentUserId.ToString()
                );
            }
        }

        if (dto.UserName != null)
        {
            dto.UserName = dto.UserName.Trim();
        }

        User updatedUser = await _userRepository.UpdateAsync(userToUpdate, dto, loggedUser.UserName);

        await _unitOfWork.CommitAsync();

        if (newEmail != null && emailChangeCode != null)
        {
            try
            {
                await _emailService.SendEmailChangeCodeAsync(newEmail, userToUpdate.UserName, emailChangeCode);
                await _emailService.SendEmailChangeNotificationAsync(userToUpdate.UserEmail, userToUpdate.UserName, newEmail);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to send e-mail change messages for user {UserId}.", userId);

                return new ApiResult<UserDto>(InternalResultCode.EMAIL_SEND_ERROR, HttpStatusCode.InternalServerError, null);
            }
        }

        _logger.LogInformation("User {UserId} updated by {CurrentUserId}.", userId, currentUserId);

        UserDto result = updatedUser.Adapt<UserDto>();
        result.PendingEmail = newEmail;

        return new ApiResult<UserDto>(InternalResultCode.NO_ERROR, HttpStatusCode.OK, result);
    }

    /// <summary>
    /// Changes the password after verifying the current one, revoking every session.
    /// </summary>
    public async Task<ApiResult<UserDto>> ChangePasswordAsync(Guid userId, ChangePasswordRequestDto dto, Guid currentUserId, Guid? currentSessionId = null)
    {
        User? loggedUser = await _userRepository.GetByIdAsync(currentUserId);

        if (loggedUser == null)
        {
            return new ApiResult<UserDto>(InternalResultCode.UNLOGGED, HttpStatusCode.Unauthorized, null);
        }

        if (!loggedUser.UserIsAdmin && loggedUser.UserId != userId)
        {
            return new ApiResult<UserDto>(InternalResultCode.NOT_ALLOWED_TO_EDIT_USER, HttpStatusCode.Forbidden, null);
        }

        User? userToUpdate = userId == currentUserId ? loggedUser : await _userRepository.GetByIdAsync(userId);

        if (userToUpdate == null)
        {
            return new ApiResult<UserDto>(InternalResultCode.ENTITY_NOT_FOUND, HttpStatusCode.NotFound, null);
        }

        // 400 (not 401): a wrong current password is a validation error, not an expired session —
        // a 401 would make the app try to refresh the token and log the user out.
        if (!BCrypt.Net.BCrypt.Verify(dto.CurrentPassword, userToUpdate.UserPasswordHash))
        {
            return new ApiResult<UserDto>(InternalResultCode.INVALID_CURRENT_PASSWORD, HttpStatusCode.BadRequest, null);
        }

        if (!dto.IsValidPassword())
        {
            return new ApiResult<UserDto>(InternalResultCode.INVALID_USER_PASSWORD, HttpStatusCode.BadRequest, null);
        }

        if (!dto.PasswordsMatch())
        {
            return new ApiResult<UserDto>(InternalResultCode.PASSWORDS_DO_NOT_MATCH, HttpStatusCode.BadRequest, null);
        }

        User updatedUser = await _userRepository.UpdatePasswordAsync(userToUpdate, BCrypt.Net.BCrypt.HashPassword(dto.NewPassword), loggedUser.UserName);

        // Users changing their own password stay logged in on this device; every other session is revoked.
        Guid? keepSessionId = userId == currentUserId ? currentSessionId : null;
        await _userSessionRepository.RevokeAllByUserIdAsync(userToUpdate, loggedUser.UserName, keepSessionId);
        await _unitOfWork.CommitAsync();

        _logger.LogInformation("Password changed for user {UserId}; other sessions revoked.", userToUpdate.UserId);

        return new ApiResult<UserDto>(InternalResultCode.NO_ERROR, HttpStatusCode.OK, updatedUser.Adapt<UserDto>());
    }

    /// <summary>
    /// Deletes the account (privacy policy / Play Store "account deletion"):
    /// <list type="bullet">
    /// <item>personal data anonymized on the user row (soft delete, frees the e-mail);</item>
    /// <item>transactions, their receipts and notifications permanently removed;</item>
    /// <item>enrolled programs removed and every session revoked (revoked sessions are purged
    /// by the daily job after 30 days);</item>
    /// <item>receipt files removed from storage once the database commit succeeded.</item>
    /// </list>
    /// </summary>
    public async Task<ApiResult<EmptyDto>> DeleteAccountAsync(Guid userId, Guid currentUserId)
    {
        User? loggedUser = await _userRepository.GetByIdAsync(currentUserId);

        if (loggedUser == null)
        {
            return new ApiResult<EmptyDto>(InternalResultCode.UNLOGGED, HttpStatusCode.Unauthorized, null);
        }

        if (!loggedUser.UserIsAdmin && loggedUser.UserId != userId)
        {
            _logger.LogWarning("User {UserId} attempted to delete user {TargetUserId} without permission.", currentUserId, userId);

            return new ApiResult<EmptyDto>(InternalResultCode.NOT_ALLOWED_TO_EDIT_USER, HttpStatusCode.Forbidden, null);
        }

        User? userToDelete = userId == currentUserId ? loggedUser : await _userRepository.GetByIdAsync(userId);

        if (userToDelete == null)
        {
            return new ApiResult<EmptyDto>(InternalResultCode.ENTITY_NOT_FOUND, HttpStatusCode.NotFound, null);
        }

        string deletedBy = loggedUser.UserId.ToString();

        // One commit: either the whole account goes or nothing changes.
        await _notificationRepository.RemoveAllByUserIdAsync(userToDelete.UserId);
        List<string> receiptFiles = await _transactionRepository.RemoveAllByUserIdAsync(userToDelete.UserId);
        await _userLoyaltyProgramRepository.DeleteAllUserLoyaltyProgramsAsync(userToDelete, deletedBy);
        await _userSessionRepository.RevokeAllByUserIdAsync(userToDelete, deletedBy);
        await _userRepository.SoftDeleteAsync(userToDelete, deletedBy);

        await _unitOfWork.CommitAsync();

        // Files only after the data is gone (best effort: a leftover file is logged, not fatal).
        foreach (string fileUrl in receiptFiles)
        {
            try
            {
                await _storageService.DeleteFileAsync(fileUrl);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Account deletion: failed to delete file {FileUrl} from storage.", fileUrl);
            }
        }

        _logger.LogInformation("User {UserId} deleted by {CurrentUserId} ({Files} receipt file(s) removed).", userId, currentUserId, receiptFiles.Count);

        return new ApiResult<EmptyDto>(InternalResultCode.NO_ERROR, HttpStatusCode.OK, null);
    }
}
