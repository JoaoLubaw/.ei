using Pontuei.Api.Models;

namespace Pontuei.Api.Interfaces.Services;

public interface ITokenService
{
    /// <summary>Claim carrying the id of the session (refresh token) the access token belongs to.</summary>
    public const string SessionIdClaim = "session_id";

    Task<string> GenerateAccessToken(User user, Guid sessionId);
    string GenerateRefreshToken();
}