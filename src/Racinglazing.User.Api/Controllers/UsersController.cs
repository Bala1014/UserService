using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Racinglazing.User.Api.Common;
using Racinglazing.User.Application.Contracts;
using Racinglazing.User.Application.Features.Users;

namespace Racinglazing.User.Api.Controllers;

[Route("api/v1/users")]
public class UsersController(IUserService users) : ApiControllerBase
{
    /// <summary>Returns the authenticated user's own profile.</summary>
    [Authorize]
    [HttpGet("me")]
    public async Task<IActionResult> Me(CancellationToken ct)
        => Data(await users.GetCurrentAsync(ct));

    /// <summary>Updates the authenticated user's profile.</summary>
    [Authorize]
    [HttpPut("me")]
    public async Task<IActionResult> UpdateMe([FromBody] UpdateProfileRequest body, CancellationToken ct)
        => Data(await users.UpdateCurrentAsync(body, ct));

    /// <summary>Normalises and stores an uploaded avatar for the signed-in user.</summary>
    [Authorize]
    [HttpPost("me/avatar")]
    [RequestSizeLimit(5 * 1024 * 1024)]
    [Consumes("multipart/form-data")]
    public async Task<IActionResult> UploadAvatar([FromForm] IFormFile? file, CancellationToken ct)
    {
        if (file is null) return BadRequest(new ErrorEnvelope(new ErrorBody("INVALID_AVATAR", "Choose an image to upload.")));
        await using var content = file.OpenReadStream();
        return Data(await users.UploadAvatarAsync(content, file.ContentType, file.Length, ct));
    }

    /// <summary>Sets an original, generated initials-and-pattern avatar.</summary>
    [Authorize]
    [HttpPut("me/avatar")]
    public async Task<IActionResult> SelectAvatar([FromBody] SelectAvatarRequest body, CancellationToken ct)
        => Data(await users.SelectAvatarAsync(body, ct));

    /// <summary>
    /// Returns a single user's public reference (id, username, display name,
    /// avatar). Used by the other services to render author details.
    /// </summary>
    [HttpGet("{userId:guid}")]
    public async Task<IActionResult> Get(Guid userId, CancellationToken ct)
        => Data(await users.GetPublicAsync(userId, ct));

    /// <summary>Serves an uploaded or generated public community avatar.</summary>
    [HttpGet("{userId:guid}/avatar")]
    [ResponseCache(Duration = 3600, Location = ResponseCacheLocation.Any)]
    public async Task<IActionResult> Avatar(Guid userId, CancellationToken ct)
    {
        var avatar = await users.GetAvatarAsync(userId, ct);
        Response.Headers.CacheControl = "public, max-age=3600";
        return File(avatar.Content, avatar.ContentType, enableRangeProcessing: false);
    }

    /// <summary>
    /// Batch public-reference lookup, keyed by id. This is the endpoint
    /// ForumService's <c>IUserProfileProvider</c> (and RaceService) call to turn
    /// stored author ids into display data in a single round trip.
    /// </summary>
    [HttpPost("batch")]
    public async Task<IActionResult> Batch([FromBody] BatchUsersRequest body, CancellationToken ct)
        => Data(await users.GetManyAsync(body.Ids, ct));
}

/// <summary>Ids to resolve in a batch lookup.</summary>
public record BatchUsersRequest(IReadOnlyList<Guid> Ids);
