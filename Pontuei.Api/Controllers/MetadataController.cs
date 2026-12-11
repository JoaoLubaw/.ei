using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Pontuei.Shared.Dtos;
using Pontuei.Shared.Dtos.Objects;
using Pontuei.Api.Interfaces.Services;
using Swashbuckle.AspNetCore.Annotations;

namespace Pontuei.Api.Controllers;

[Route("metadata")]
[SwaggerTag("API and database version information")]
[Authorize]
public class MetadataController : PontueiControllerBase
{
    private readonly IMetadataService _metadataService;

    public MetadataController(
        IMetadataService metadataService,
        ILogger<MetadataController> logger) : base(logger)
    {
        _metadataService = metadataService;
    }

    /// <summary>
    /// Returns the API assembly version and the current database version.
    /// </summary>
    /// <response code="200">Returns the versions.</response>
    /// <response code="401">Requires session authentication.</response>
    /// <response code="404">No database version row found.</response>
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(VersionsDtos))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized, Type = typeof(ErrorApiResult))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ErrorApiResult))]
    [HttpGet("versions")]
    public async Task<ActionResult<VersionsDtos>> GetVersions()
    {
        Guid? currentUserId = CurrentUserId();
        if (currentUserId is null) return Unauthorized();

        try
        {
            return ToActionResult(await _metadataService.GetCurrentVersionsAsync(currentUserId.Value.ToString()));
        }
        catch (Exception ex)
        {
            return HandleException(ex, nameof(GetVersions));
        }
    }
}
