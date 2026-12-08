using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Pontuei.Shared.Dtos.Objects;
using Pontuei.Shared.Dtos.Requests;
using Pontuei.Shared.Dtos.Responses;
using Pontuei.Api.Interfaces.Services;
using Swashbuckle.AspNetCore.Annotations;

namespace Pontuei.Api.Controllers;

[Route("configurations")]
[SwaggerTag("Runtime configuration (admin only)")]
[Authorize]
public class ConfigurationController : PontueiControllerBase
{
    private readonly IConfigurationService _configurationService;

    public ConfigurationController(
        IConfigurationService configurationService,
        ILogger<ConfigurationController> logger) : base(logger)
    {
        _configurationService = configurationService;
    }

    /// <summary>
    /// Returns a paginated list of configuration entries (e.g. <c>jwt_expiration_time</c>, <c>notification_time</c>).
    /// </summary>
    /// <response code="200">Returns the configuration list.</response>
    /// <response code="401">Requires session authentication.</response>
    /// <response code="403">Caller is not an admin.</response>
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(GetConfigurationsResponseDto))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized, Type = typeof(ErrorApiResult))]
    [ProducesResponseType(StatusCodes.Status403Forbidden, Type = typeof(ErrorApiResult))]
    [HttpGet]
    public async Task<ActionResult<GetConfigurationsResponseDto>> GetConfigurations([FromQuery] GetConfigurationsRequestDto requestDto)
    {
        Guid? currentUserId = CurrentUserId();
        if (currentUserId is null) return Unauthorized();

        try
        {
            return ToActionResult(await _configurationService.GetAllAsync(requestDto, currentUserId.Value));
        }
        catch (Exception ex)
        {
            return HandleException(ex, nameof(GetConfigurations));
        }
    }

    /// <summary>
    /// Returns a configuration entry by ID.
    /// </summary>
    /// <response code="200">Returns the configuration entry.</response>
    /// <response code="401">Requires session authentication.</response>
    /// <response code="403">Caller is not an admin.</response>
    /// <response code="404">Configuration not found.</response>
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ConfigurationDto))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized, Type = typeof(ErrorApiResult))]
    [ProducesResponseType(StatusCodes.Status403Forbidden, Type = typeof(ErrorApiResult))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ErrorApiResult))]
    [HttpGet("{configurationId:int}")]
    public async Task<ActionResult<ConfigurationDto>> GetConfigurationById([FromRoute] int configurationId)
    {
        Guid? currentUserId = CurrentUserId();
        if (currentUserId is null) return Unauthorized();

        try
        {
            return ToActionResult(await _configurationService.GetByIdAsync(configurationId, currentUserId.Value));
        }
        catch (Exception ex)
        {
            return HandleException(ex, nameof(GetConfigurationById));
        }
    }

    /// <summary>
    /// Updates a configuration entry's value and/or description. The value is validated against the entry type.
    /// </summary>
    /// <response code="200">Configuration updated.</response>
    /// <response code="400">Value doesn't match the configuration type.</response>
    /// <response code="401">Requires session authentication.</response>
    /// <response code="403">Caller is not an admin.</response>
    /// <response code="404">Configuration not found.</response>
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ConfigurationDto))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ErrorApiResult))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized, Type = typeof(ErrorApiResult))]
    [ProducesResponseType(StatusCodes.Status403Forbidden, Type = typeof(ErrorApiResult))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ErrorApiResult))]
    [HttpPatch("{configurationId:int}")]
    public async Task<ActionResult<ConfigurationDto>> UpdateConfiguration(
        [FromRoute] int configurationId,
        [FromBody] UpdateConfigurationRequestDto requestDto)
    {
        Guid? currentUserId = CurrentUserId();
        if (currentUserId is null) return Unauthorized();

        _logger.LogInformation("UpdateConfiguration called for {ConfigurationId} by {UserId}", configurationId, currentUserId);

        try
        {
            return ToActionResult(await _configurationService.UpdateAsync(configurationId, requestDto, currentUserId.Value));
        }
        catch (Exception ex)
        {
            return HandleException(ex, nameof(UpdateConfiguration));
        }
    }
}
