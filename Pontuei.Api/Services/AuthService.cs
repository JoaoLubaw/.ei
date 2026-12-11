using System.Net;
using Mapster;
using Microsoft.EntityFrameworkCore;
using Pontuei.Shared.Dtos.Objects;
using Pontuei.Shared.Dtos.Requests;
using Pontuei.Shared.Dtos.Responses;
using Pontuei.Shared.Enums;
using Pontuei.Api.Interfaces.Repositories;
using Pontuei.Api.Interfaces.Services;
using Pontuei.Api.Models;
using Pontuei.Shared.Common;

namespace Pontuei.Api.Services;

public class AuthService : IAuthService
{
    private const int MaxVerificationAttempts = 5;

    /// <summary>
    /// Payload that marks a <see cref="VerificationCodeType.PasswordReset"/> row as the
    /// short-lived reset token issued by step 2 (as opposed to the 6-digit code sent by e-mail).
    /// Only rows with this payload are accepted by <see cref="ResetPasswordAsync"/>.
    /// </summary>
    private const string AuthorizedResetPayload = "AUTHORIZED_RESET";

    private static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan ResendCooldown = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan ShortSessionLifetime = TimeSpan.FromDays(1);
    private static readonly TimeSpan LongSessionLifetime = TimeSpan.FromDays(30);

    private readonly IUserRepository _userRepository;
    private readonly IVerificationCodeRepository _verificationCodeRepository;
    private readonly IUserSessionRepository _userSessionRepository;
    private readonly ITokenService _tokenService;
    private readonly IEmailService _emailService;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILogger<AuthService> _logger;

    public AuthService(
        IUserRepository userRepository,
        IVerificationCodeRepository verificationCodeRepository,
        IUserSessionRepository userSessionRepository,
        ITokenService tokenService,
        IEmailService emailService,
        IUnitOfWork unitOfWork,
        ILogger<AuthService> logger)
    {
        _userRepository = userRepository;
        _verificationCodeRepository = verificationCodeRepository;
        _userSessionRepository = userSessionRepository;
        _tokenService = tokenService;
        _unitOfWork = unitOfWork;
        _emailService = emailService;
        _logger = logger;
    }

    /// <summary>
    /// Validates the 6-digit code from the "Confirme seu email" screen.
    /// <list type="bullet">
    /// <item>If there is a pending e-mail change, the code confirms the new address (works for verified accounts).</item>
    /// <item>Otherwise it confirms the account e-mail after registration.</item>
    /// </list>
    /// </summary>
    public async Task<ApiResult<EmptyDto>> VerifyEmailAsync(VerifyEmailRequestDto dto, Guid loggedUserId)
    {
        User? user = await _userRepository.GetByIdAsync(loggedUserId);

        if (user == null)
        {
            _logger.LogWarning("Try to verify email for non-existent user: {UserId}", loggedUserId);

            return new ApiResult<EmptyDto>(InternalResultCode.UNLOGGED, HttpStatusCode.Unauthorized, null);
        }

        VerificationCode? pendingCode = await _verificationCodeRepository.GetPendingAsync(
            loggedUserId, VerificationCodeType.EmailChangeConfirmation);

        if (pendingCode == null)
        {
            if (user.UserEmailVerified)
            {
                return new ApiResult<EmptyDto>(InternalResultCode.EMAIL_ALREADY_VERIFIED, HttpStatusCode.BadRequest, null);
            }

            pendingCode = await _verificationCodeRepository.GetPendingAsync(
                loggedUserId, VerificationCodeType.EmailConfirmation);
        }

        if (pendingCode == null)
        {
            _logger.LogWarning("No pending verification code found for user: {UserId}", loggedUserId);

            return new ApiResult<EmptyDto>(InternalResultCode.INVALID_CODE, HttpStatusCode.BadRequest, null);
        }

        if (pendingCode.VerificationCodeFailedAttempts >= MaxVerificationAttempts)
        {
            _logger.LogWarning("Verification code locked out after too many failed attempts for user: {UserId}", loggedUserId);

            return new ApiResult<EmptyDto>(InternalResultCode.TOO_MANY_INVALID_TOKEN_ATTEMPTS, HttpStatusCode.TooManyRequests, null);
        }

        if (pendingCode.VerificationCodeHash != ValidationUtils.HashToken(dto.Code.Trim()))
        {
            await _verificationCodeRepository.IncrementFailedAttemptsAsync(pendingCode, user.UserId.ToString());
            await _unitOfWork.CommitAsync();

            _logger.LogWarning("Invalid verification code entered for user: {UserId}", loggedUserId);

            return new ApiResult<EmptyDto>(InternalResultCode.INVALID_CODE, HttpStatusCode.BadRequest, null);
        }

        if (pendingCode.VerificationCodeType == VerificationCodeType.EmailChangeConfirmation)
        {
            string? newEmail = pendingCode.VerificationCodePayload;

            if (string.IsNullOrWhiteSpace(newEmail))
            {
                return new ApiResult<EmptyDto>(InternalResultCode.INVALID_CODE, HttpStatusCode.BadRequest, null);
            }

            // The address may have been taken since the change was requested.
            User? emailOwner = await _userRepository.GetByEmailAsync(newEmail, verifyNotDeleted: false);
            if (emailOwner != null && emailOwner.UserId != user.UserId)
            {
                await _verificationCodeRepository.MarkAsUsedAsync(pendingCode, user.UserId.ToString());
                await _unitOfWork.CommitAsync();

                return new ApiResult<EmptyDto>(InternalResultCode.EMAIL_ALREADY_TAKEN, HttpStatusCode.Conflict, null);
            }

            user.UserEmail = newEmail;
        }

        await _verificationCodeRepository.MarkAsUsedAsync(pendingCode, user.UserId.ToString());
        await _userRepository.SetEmailVerifiedAsync(user, user.UserId.ToString());

        bool saved = await _unitOfWork.CommitAsync();
        if (!saved)
        {
            _logger.LogError("Failed to save email verification in the database for user: {UserId}", loggedUserId);

            return new ApiResult<EmptyDto>(InternalResultCode.DATABASE_CONNECTION, HttpStatusCode.InternalServerError, null);
        }

        _logger.LogInformation("Email verified successfully for user: {UserId} ({CodeType})", loggedUserId, pendingCode.VerificationCodeType);

        return new ApiResult<EmptyDto>(InternalResultCode.NO_ERROR, HttpStatusCode.OK, null);
    }

    public async Task<ApiResult<LoginResponseDto>> LoginAsync(LoginRequestDto dto, string? ipAddress)
    {
        if (!dto.IsValid())
        {
            return new ApiResult<LoginResponseDto>(InternalResultCode.INVALID_CREDENTIALS, HttpStatusCode.Unauthorized, null);
        }

        User? user = await _userRepository.GetByEmailAsync(dto.UserEmail.Trim());

        if (user == null || !BCrypt.Net.BCrypt.Verify(dto.Password, user.UserPasswordHash))
        {
            _logger.LogWarning("Failed login attempt.");

            return new ApiResult<LoginResponseDto>(InternalResultCode.INVALID_CREDENTIALS, HttpStatusCode.Unauthorized, null);
        }

        TimeSpan lifetime = dto.RememberMe ? LongSessionLifetime : ShortSessionLifetime;

        return await IssueSessionAsync(user, lifetime, dto.DeviceInfo, ipAddress, pushNotificationToken: null);
    }

    /// <summary>
    /// Rotates the refresh token: the old session is revoked and a new one is created with the
    /// same lifetime class (short session stays short, "remember me" stays long).
    /// </summary>
    public async Task<ApiResult<LoginResponseDto>> RefreshTokenAsync(RefreshTokenRequestDto dto, string? ipAddress)
    {
        UserSession? activeSession = await _userSessionRepository.GetActiveByRefreshTokenHashAsync(ValidationUtils.HashToken(dto.RefreshToken));

        if (activeSession == null)
        {
            _logger.LogWarning("Attempt to use invalid or expired refresh token.");

            return new ApiResult<LoginResponseDto>(InternalResultCode.REFRESH_TOKEN_EXPIRED, HttpStatusCode.Unauthorized, null);
        }

        User? user = await _userRepository.GetByIdAsync(activeSession.UserId);

        if (user == null)
        {
            return new ApiResult<LoginResponseDto>(InternalResultCode.REFRESH_TOKEN_EXPIRED, HttpStatusCode.Unauthorized, null);
        }

        await _userSessionRepository.RevokeAsync(activeSession, user.UserId.ToString());

        TimeSpan originalLifetime = activeSession.UserSessionRefreshTokenExpiration - activeSession.CreationTime;
        TimeSpan lifetime = originalLifetime > ShortSessionLifetime + TimeSpan.FromHours(1)
            ? LongSessionLifetime
            : ShortSessionLifetime;

        _logger.LogInformation("Refresh token used for user: {UserId}. New session created.", user.UserId);

        return await IssueSessionAsync(
            user,
            lifetime,
            dto.DeviceInfo ?? activeSession.UserSessionDeviceInfo,
            ipAddress,
            activeSession.UserSessionPushNotificationToken);
    }

    /// <summary>
    /// Revokes the session that owns <paramref name="refreshToken"/>. Anonymous by design:
    /// possession of the refresh token is the credential (the access token may already be gone).
    /// </summary>
    public async Task<ApiResult<EmptyDto>> LogoutAsync(string refreshToken)
    {
        UserSession? activeSession = await _userSessionRepository.GetActiveByRefreshTokenHashAsync(ValidationUtils.HashToken(refreshToken));

        if (activeSession != null)
        {
            // Stop pushing to this device once the user logs out.
            await _userSessionRepository.SetPushNotificationTokenAsync(activeSession, null, activeSession.UserId.ToString());
            await _userSessionRepository.RevokeAsync(activeSession, activeSession.UserId.ToString());
            await _unitOfWork.CommitAsync();

            _logger.LogInformation("Logout successful for session: {SessionId}", activeSession.UserSessionId);
        }

        return new ApiResult<EmptyDto>(InternalResultCode.NO_ERROR, HttpStatusCode.OK, null);
    }

    public async Task<ApiResult<EmptyDto>> UpdatePushNotificationTokenAsync(Guid sessionId, UpdatePushNotificationTokenRequestDto dto, Guid currentUserId)
    {
        UserSession? session = await _userSessionRepository.GetByIdAsync(sessionId);

        if (session == null)
        {
            return new ApiResult<EmptyDto>(InternalResultCode.ENTITY_NOT_FOUND, HttpStatusCode.NotFound, null);
        }

        if (session.UserId != currentUserId)
        {
            _logger.LogWarning("User {CurrentUserId} attempted to update push token for session {SessionId} belonging to user {OwnerId}.", currentUserId, sessionId, session.UserId);

            return new ApiResult<EmptyDto>(InternalResultCode.NOT_ALLOWED_TO_EDIT_USER, HttpStatusCode.Forbidden, null);
        }

        await _userSessionRepository.SetPushNotificationTokenAsync(session, dto.PushNotificationToken, session.UserId.ToString());
        await _unitOfWork.CommitAsync();

        return new ApiResult<EmptyDto>(InternalResultCode.NO_ERROR, HttpStatusCode.OK, null);
    }

    /// <summary>
    /// Re-sends the pending verification code: the e-mail change code (to the new address) when a change
    /// is pending, otherwise the account confirmation code. Enforces a 60-second cooldown.
    /// </summary>
    public async Task<ApiResult<EmptyDto>> ResendVerificationEmailAsync(ResendVerificationEmailRequestDto dto, Guid loggedUserId)
    {
        User? user = await _userRepository.GetByIdAsync(loggedUserId);

        if (user == null)
        {
            return new ApiResult<EmptyDto>(InternalResultCode.ENTITY_NOT_FOUND, HttpStatusCode.NotFound, null);
        }

        VerificationCode? pendingChange = await _verificationCodeRepository.GetPendingAsync(user.UserId, VerificationCodeType.EmailChangeConfirmation);

        VerificationCodeType type;
        string targetEmail;
        string? payload = null;

        if (pendingChange != null && !string.IsNullOrWhiteSpace(pendingChange.VerificationCodePayload))
        {
            type = VerificationCodeType.EmailChangeConfirmation;
            targetEmail = pendingChange.VerificationCodePayload;
            payload = pendingChange.VerificationCodePayload;
        }
        else if (user.UserEmailVerified)
        {
            return new ApiResult<EmptyDto>(InternalResultCode.EMAIL_ALREADY_VERIFIED, HttpStatusCode.BadRequest, null);
        }
        else
        {
            type = VerificationCodeType.EmailConfirmation;
            targetEmail = user.UserEmail;
        }

        if (await IsInCooldownAsync(user.UserId, type))
        {
            return new ApiResult<EmptyDto>(InternalResultCode.TOO_MANY_REQUESTS, HttpStatusCode.TooManyRequests, null);
        }

        await _verificationCodeRepository.InvalidatePendingAsync(user.UserId, type, user.UserId.ToString());

        string newCode = ValidationUtils.Generate6DigitCode();

        await _verificationCodeRepository.CreateAsync(
            userId: user.UserId,
            type: type,
            code: ValidationUtils.HashToken(newCode),
            payload: payload,
            expiresAt: DateTime.UtcNow.Add(CodeLifetime),
            createdBy: user.UserId.ToString()
        );

        await _unitOfWork.CommitAsync();

        try
        {
            if (type == VerificationCodeType.EmailChangeConfirmation)
                await _emailService.SendEmailChangeCodeAsync(targetEmail, user.UserName, newCode);
            else
                await _emailService.SendVerificationEmailAsync(targetEmail, user.UserName, newCode);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to resend verification email for user {UserId}.", user.UserId);

            return new ApiResult<EmptyDto>(InternalResultCode.EMAIL_SEND_ERROR, HttpStatusCode.InternalServerError, null);
        }

        _logger.LogInformation("Verification code ({Type}) resent for user: {UserId}", type, user.UserId);

        return new ApiResult<EmptyDto>(InternalResultCode.NO_ERROR, HttpStatusCode.OK, null);
    }

    /// <summary>
    /// Step 1 of the reset flow. Always answers the same way (no user enumeration), including
    /// when the e-mail fails or the request falls inside the resend cooldown.
    /// </summary>
    public async Task<ApiResult<EmptyDto>> ForgotPasswordAsync(ForgotPasswordRequestDto dto)
    {
        User? user = string.IsNullOrWhiteSpace(dto.UserEmail)
            ? null
            : await _userRepository.GetByEmailAsync(dto.UserEmail.Trim());

        if (user != null && !await IsInCooldownAsync(user.UserId, VerificationCodeType.PasswordReset))
        {
            await _verificationCodeRepository.InvalidatePendingAsync(user.UserId, VerificationCodeType.PasswordReset, "System");

            string resetCode = ValidationUtils.Generate6DigitCode();

            await _verificationCodeRepository.CreateAsync(
                userId: user.UserId,
                type: VerificationCodeType.PasswordReset,
                code: ValidationUtils.HashToken(resetCode),
                payload: null,
                expiresAt: DateTime.UtcNow.Add(CodeLifetime),
                createdBy: "System"
            );

            await _unitOfWork.CommitAsync();

            try
            {
                await _emailService.SendResetPasswordToken(user.UserEmail, user.UserName, resetCode);
                _logger.LogInformation("Reset password code sent for user: {UserId}", user.UserId);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to send reset password code for user {UserId}.", user.UserId);
            }
        }

        return new ApiResult<EmptyDto>(InternalResultCode.NO_ERROR, HttpStatusCode.OK, null);
    }

    /// <summary>
    /// Step 2: validates the 6-digit code (max 5 attempts) and issues a single-use reset token.
    /// </summary>
    public async Task<ApiResult<VerifyResetCodeResponseDto>> VerifyResetCodeAsync(VerifyResetCodeRequestDto dto)
    {
        User? user = string.IsNullOrWhiteSpace(dto.UserEmail)
            ? null
            : await _userRepository.GetByEmailAsync(dto.UserEmail.Trim());

        // Same answer for "unknown e-mail" and "no pending code" to avoid user enumeration.
        VerificationCode? pendingCode = user == null
            ? null
            : await _verificationCodeRepository.GetPendingAsync(user.UserId, VerificationCodeType.PasswordReset, excludePayload: AuthorizedResetPayload);

        if (user == null || pendingCode == null)
        {
            return new ApiResult<VerifyResetCodeResponseDto>(InternalResultCode.INVALID_CODE, HttpStatusCode.BadRequest, null);
        }

        if (pendingCode.VerificationCodeFailedAttempts >= MaxVerificationAttempts)
        {
            _logger.LogWarning("Password reset code locked out after too many failed attempts for user: {UserId}", user.UserId);

            return new ApiResult<VerifyResetCodeResponseDto>(InternalResultCode.TOO_MANY_INVALID_TOKEN_ATTEMPTS, HttpStatusCode.TooManyRequests, null);
        }

        if (pendingCode.VerificationCodeHash != ValidationUtils.HashToken(dto.Code.Trim()))
        {
            await _verificationCodeRepository.IncrementFailedAttemptsAsync(pendingCode, user.UserId.ToString());
            await _unitOfWork.CommitAsync();

            return new ApiResult<VerifyResetCodeResponseDto>(InternalResultCode.INVALID_CODE, HttpStatusCode.BadRequest, null);
        }

        await _verificationCodeRepository.MarkAsUsedAsync(pendingCode, "PasswordReset");

        string resetToken = ValidationUtils.GenerateSecureToken();

        await _verificationCodeRepository.CreateAsync(
            userId: user.UserId,
            type: VerificationCodeType.PasswordReset,
            code: ValidationUtils.HashToken(resetToken),
            payload: AuthorizedResetPayload,
            expiresAt: DateTime.UtcNow.Add(CodeLifetime),
            createdBy: user.UserId.ToString()
        );

        await _unitOfWork.CommitAsync();

        _logger.LogInformation("Password reset code verified; reset token issued for user: {UserId}", user.UserId);

        return new ApiResult<VerifyResetCodeResponseDto>(
            InternalResultCode.NO_ERROR,
            HttpStatusCode.OK,
            new VerifyResetCodeResponseDto { ResetToken = resetToken });
    }

    /// <summary>
    /// Step 3: sets the new password. Only the reset token issued by step 2 is accepted —
    /// never the 6-digit code itself — and all sessions are revoked.
    /// </summary>
    public async Task<ApiResult<EmptyDto>> ResetPasswordAsync(ResetPasswordRequestDto dto)
    {
        if (!dto.IsValidPassword())
        {
            return new ApiResult<EmptyDto>(InternalResultCode.INVALID_USER_PASSWORD, HttpStatusCode.BadRequest, null);
        }

        if (!dto.PasswordsMatch())
        {
            return new ApiResult<EmptyDto>(InternalResultCode.PASSWORDS_DO_NOT_MATCH, HttpStatusCode.BadRequest, null);
        }

        VerificationCode? validationContext = await _verificationCodeRepository.GetByHashAsync(
            ValidationUtils.HashToken(dto.ResetToken),
            VerificationCodeType.PasswordReset,
            verifyActive: true
        );

        if (validationContext == null || validationContext.VerificationCodePayload != AuthorizedResetPayload)
        {
            return new ApiResult<EmptyDto>(InternalResultCode.INVALID_RESET_PASSWORD_TOKEN, HttpStatusCode.BadRequest, null);
        }

        User? userToUpdate = await _userRepository.GetByIdAsync(validationContext.UserId);

        if (userToUpdate == null)
        {
            return new ApiResult<EmptyDto>(InternalResultCode.INVALID_RESET_PASSWORD_TOKEN, HttpStatusCode.BadRequest, null);
        }

        await _userRepository.UpdatePasswordAsync(userToUpdate, BCrypt.Net.BCrypt.HashPassword(dto.NewPassword), "PasswordReset");
        await _verificationCodeRepository.MarkAsUsedAsync(validationContext, "PasswordReset");
        await _userSessionRepository.RevokeAllByUserIdAsync(userToUpdate, "PasswordReset");
        await _unitOfWork.CommitAsync();

        _logger.LogInformation("Password reset successful and all sessions revoked for user: {UserId}", userToUpdate.UserId);

        return new ApiResult<EmptyDto>(InternalResultCode.NO_ERROR, HttpStatusCode.OK, null);
    }

    /// <summary>
    /// Google login via a Firebase ID token. Finds the user by Google id, then by (verified) e-mail,
    /// or creates a new account.
    /// </summary>
    public async Task<ApiResult<LoginResponseDto>> GoogleLoginAsync(GoogleLoginRequestDto dto, string? ipAddress)
    {
        FirebaseAdmin.Auth.FirebaseToken decodedToken;

        try
        {
            decodedToken = await FirebaseAdmin.Auth.FirebaseAuth.DefaultInstance.VerifyIdTokenAsync(dto.IdToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to verify Google ID token.");

            return new ApiResult<LoginResponseDto>(InternalResultCode.INVALID_CREDENTIALS, HttpStatusCode.Unauthorized, null);
        }

        string googleId = decodedToken.Uid;
        string? email = decodedToken.Claims.GetValueOrDefault("email")?.ToString()?.Trim();
        string? name = decodedToken.Claims.GetValueOrDefault("name")?.ToString()?.Trim();
        bool emailVerified = bool.TryParse(decodedToken.Claims.GetValueOrDefault("email_verified")?.ToString(), out bool ev) && ev;

        // Linking or creating accounts by e-mail is only safe when the provider vouches for the address.
        if (string.IsNullOrEmpty(email) || !emailVerified)
        {
            _logger.LogWarning("Google ID token without a verified e-mail.");

            return new ApiResult<LoginResponseDto>(InternalResultCode.INVALID_CREDENTIALS, HttpStatusCode.Unauthorized, null);
        }

        if (string.IsNullOrEmpty(name))
        {
            name = email.Split('@')[0];
        }

        if (name.Length > 100)
        {
            name = name[..100];
        }

        User? user = await _userRepository.GetByGoogleIdAsync(googleId);

        if (user != null && user.IsDeleted)
        {
            return new ApiResult<LoginResponseDto>(InternalResultCode.INVALID_CREDENTIALS, HttpStatusCode.Unauthorized, null);
        }

        if (user == null)
        {
            user = await _userRepository.GetByEmailAsync(email);

            if (user != null)
            {
                user.UserGoogleId = googleId;

                if (!user.UserEmailVerified)
                {
                    // Someone may have registered this address without owning it (pre-account takeover).
                    // Google proved ownership now: invalidate the unverified password and any sessions it opened.
                    await _userRepository.UpdatePasswordAsync(user, BCrypt.Net.BCrypt.HashPassword(ValidationUtils.GenerateSecureToken()), "Google-OAuth");
                    await _userSessionRepository.RevokeAllByUserIdAsync(user, "Google-OAuth");
                    await _verificationCodeRepository.InvalidatePendingAsync(user.UserId, VerificationCodeType.EmailConfirmation, "Google-OAuth");
                    await _userRepository.SetEmailVerifiedAsync(user, "Google-OAuth");
                }

                _logger.LogInformation("Linked Google account to existing user: {UserId}", user.UserId);
            }
            else
            {
                CreateUserRequestDto autoCreateDto = new CreateUserRequestDto
                {
                    UserName = name,
                    UserEmail = email,
                    Password = ValidationUtils.GenerateSecureToken(),
                    ConfirmPassword = string.Empty,
                    UserAcceptedTerms = true,
                    UserPushNotificationsEnabled = true,
                    UserEmailNotificationsEnabled = true
                };

                user = await _userRepository.CreateAsync(autoCreateDto, BCrypt.Net.BCrypt.HashPassword(autoCreateDto.Password), "Google-OAuth");
                user.UserGoogleId = googleId;
                await _userRepository.SetEmailVerifiedAsync(user, "Google-OAuth");

                _logger.LogInformation("New account created through Google login.");
            }
        }

        return await IssueSessionAsync(user, LongSessionLifetime, dto.DeviceInfo, ipAddress, pushNotificationToken: null);
    }

    // ── Helpers ───────────────────────────────────────────────────────────

    /// <summary>
    /// Creates a session for <paramref name="user"/> (plus any pending changes tracked by the
    /// caller) in a single commit and returns the token pair.
    /// </summary>
    private async Task<ApiResult<LoginResponseDto>> IssueSessionAsync(User user, TimeSpan lifetime, string? deviceInfo, string? ipAddress, string? pushNotificationToken)
    {
        string refreshToken = _tokenService.GenerateRefreshToken();
        DateTime expiration = DateTime.UtcNow.Add(lifetime);

        // The session id is generated on Add, so it can be embedded in the access token
        // (lets "change password" keep the current session while revoking the others).
        UserSession session = await _userSessionRepository.CreateAsync(
            userId: user.UserId,
            refreshTokenHash: ValidationUtils.HashToken(refreshToken),
            refreshTokenExpiresAt: expiration,
            deviceInfo: Truncate(deviceInfo, 255),
            ipAddress: Truncate(ipAddress, 45),
            pushNotificationToken: pushNotificationToken,
            createdBy: user.UserId.ToString()
        );

        string accessToken = await _tokenService.GenerateAccessToken(user, session.UserSessionId);

        bool saved = await _unitOfWork.CommitAsync();

        if (!saved)
        {
            _logger.LogError("Failed to save session for user: {UserId}", user.UserId);

            return new ApiResult<LoginResponseDto>(InternalResultCode.DATABASE_CONNECTION, HttpStatusCode.InternalServerError, null);
        }

        _logger.LogInformation("Session {SessionId} issued for user {UserId}.", session.UserSessionId, user.UserId);

        return new ApiResult<LoginResponseDto>(
            InternalResultCode.NO_ERROR,
            HttpStatusCode.OK,
            new LoginResponseDto
            {
                AccessToken = accessToken,
                RefreshToken = refreshToken,
                RefreshTokenExpiresAt = expiration,
                SessionId = session.UserSessionId,
                User = user.Adapt<UserDto>()
            }
        );
    }

    private async Task<bool> IsInCooldownAsync(Guid userId, VerificationCodeType type)
    {
        DateTime? lastCreation = await _verificationCodeRepository.GetLastCreationTimeAsync(userId, type);
        return lastCreation.HasValue && lastCreation.Value > DateTime.UtcNow.Subtract(ResendCooldown);
    }

    private static string? Truncate(string? value, int maxLength) =>
        value == null || value.Length <= maxLength ? value : value[..maxLength];
}
