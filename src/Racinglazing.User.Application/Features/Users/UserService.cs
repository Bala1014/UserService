using Racinglazing.User.Application.Abstractions.Identity;
using Racinglazing.User.Application.Abstractions.Persistence;
using Racinglazing.User.Application.Abstractions.Services;
using Racinglazing.User.Application.Common;
using Racinglazing.User.Application.Contracts;
using Racinglazing.User.Domain.Common;
using DomainUser = Racinglazing.User.Domain.Entities.User;
using Racinglazing.User.Domain.Entities;
using System.Security;

namespace Racinglazing.User.Application.Features.Users;

/// <summary>
/// User-profile use cases: reading and editing the signed-in user, and the
/// public/batch lookups the other services use to enrich their responses.
/// </summary>
public interface IUserService
{
    /// <summary>The authenticated user's own profile.</summary>
    Task<UserDto> GetCurrentAsync(CancellationToken ct = default);

    /// <summary>Edits the authenticated user's profile.</summary>
    Task<UserDto> UpdateCurrentAsync(UpdateProfileRequest request, CancellationToken ct = default);

    Task<UserDto> UploadAvatarAsync(Stream content, string? contentType, long length, CancellationToken ct = default);
    Task<UserDto> SelectAvatarAsync(SelectAvatarRequest request, CancellationToken ct = default);
    Task<AvatarContent> GetAvatarAsync(Guid userId, CancellationToken ct = default);

    /// <summary>Public reference for a single user.</summary>
    Task<UserRefDto> GetPublicAsync(Guid userId, CancellationToken ct = default);

    /// <summary>
    /// Batch public references keyed by id. This is what ForumService's
    /// <c>IUserProfileProvider</c> and RaceService call to turn stored author ids
    /// into display names and avatars in one round trip.
    /// </summary>
    Task<IReadOnlyDictionary<string, UserRefDto>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default);
}

public sealed record AvatarContent(Stream Content, string ContentType);

public sealed class UserService(
    IUserRepository users,
    IUnitOfWork uow,
    ICurrentUser currentUser,
    IDateTimeProvider clock,
    IAvatarImageProcessor imageProcessor,
    IAvatarStorage avatarStorage,
    IAvatarUrlBuilder avatarUrlBuilder) : IUserService
{
    public async Task<UserDto> GetCurrentAsync(CancellationToken ct = default)
    {
        var id = currentUser.RequireUserId();
        var user = await users.GetByIdWithRolesAsync(id, ct)
            ?? throw new NotFoundException("USER_NOT_FOUND", "The account could not be found.");
        return ContractMapper.ToDto(user, ContractMapper.RoleNames(user), AvatarUrlFor(user));
    }

    public async Task<UserDto> UpdateCurrentAsync(UpdateProfileRequest request, CancellationToken ct = default)
    {
        var id = currentUser.RequireUserId();
        var user = await users.GetByIdWithRolesAsync(id, ct)
            ?? throw new NotFoundException("USER_NOT_FOUND", "The account could not be found.");

        user.UpdateProfile(request.DisplayName.Trim(), request.AvatarUrl?.Trim(), request.Bio?.Trim(), clock.UtcNow);
        await uow.SaveChangesAsync(ct);
        return ContractMapper.ToDto(user, ContractMapper.RoleNames(user), AvatarUrlFor(user));
    }

    public async Task<UserDto> UploadAvatarAsync(Stream content, string? contentType, long length, CancellationToken ct = default)
    {
        if (length <= 0 || length > 5 * 1024 * 1024)
            throw new ValidationFailedException("INVALID_AVATAR", "Avatar images must be no larger than 5 MB.");

        var user = await GetCurrentUserAsync(ct);
        var previousKey = user.AvatarMode == AvatarModes.Upload ? user.AvatarStorageKey : null;
        var processed = await imageProcessor.ProcessAsync(content, contentType, ct);
        var key = $"avatars/{user.Id:N}/{Guid.NewGuid():N}.webp";
        await avatarStorage.SaveAsync(key, processed.Bytes, processed.ContentType, ct);

        try
        {
            var now = clock.UtcNow;
            user.SetUploadedAvatar(avatarUrlBuilder.Build(user.Id, now), key, now);
            await uow.SaveChangesAsync(ct);
        }
        catch
        {
            await avatarStorage.DeleteAsync(key, ct);
            throw;
        }

        if (!string.IsNullOrWhiteSpace(previousKey) && previousKey != key)
            await avatarStorage.DeleteAsync(previousKey, ct);
        return ContractMapper.ToDto(user, ContractMapper.RoleNames(user), AvatarUrlFor(user));
    }

    public async Task<UserDto> SelectAvatarAsync(SelectAvatarRequest request, CancellationToken ct = default)
    {
        if (!AvatarStyles.All.Contains(request.Style))
            throw new ValidationFailedException("INVALID_AVATAR_STYLE", "The selected avatar style is not available.");

        var user = await GetCurrentUserAsync(ct);
        var previousKey = user.AvatarMode == AvatarModes.Upload ? user.AvatarStorageKey : null;
        var now = clock.UtcNow;
        user.SetPatternAvatar(request.Style, avatarUrlBuilder.Build(user.Id, now), now);
        await uow.SaveChangesAsync(ct);
        if (!string.IsNullOrWhiteSpace(previousKey)) await avatarStorage.DeleteAsync(previousKey, ct);
        return ContractMapper.ToDto(user, ContractMapper.RoleNames(user), AvatarUrlFor(user));
    }

    public async Task<AvatarContent> GetAvatarAsync(Guid userId, CancellationToken ct = default)
    {
        var user = await users.GetByIdAsync(userId, ct)
            ?? throw new NotFoundException("USER_NOT_FOUND", "The requested user could not be found.");
        if (user.AvatarMode == AvatarModes.Upload && !string.IsNullOrWhiteSpace(user.AvatarStorageKey))
        {
            var stored = await avatarStorage.OpenReadAsync(user.AvatarStorageKey, ct);
            if (stored is not null) return new AvatarContent(stored.Content, stored.ContentType);
        }

        var svg = BuildPatternSvg(user.DisplayName, AvatarStyles.All.Contains(user.AvatarStyle) ? user.AvatarStyle : AvatarStyles.Checkered);
        return new AvatarContent(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(svg)), "image/svg+xml");
    }

    public async Task<UserRefDto> GetPublicAsync(Guid userId, CancellationToken ct = default)
    {
        var user = await users.GetByIdAsync(userId, ct)
            ?? throw new NotFoundException("USER_NOT_FOUND", "The requested user could not be found.");
        return ContractMapper.ToRefDto(user, AvatarUrlFor(user));
    }

    public async Task<IReadOnlyDictionary<string, UserRefDto>> GetManyAsync(
        IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
    {
        if (ids.Count == 0) return new Dictionary<string, UserRefDto>();
        var found = await users.GetManyByIdsAsync(ids, ct);
        return found.ToDictionary(u => u.Id.ToString(), u => ContractMapper.ToRefDto(u, AvatarUrlFor(u)));
    }

    private async Task<DomainUser> GetCurrentUserAsync(CancellationToken ct)
    {
        var id = currentUser.RequireUserId();
        return await users.GetByIdWithRolesAsync(id, ct)
            ?? throw new NotFoundException("USER_NOT_FOUND", "The account could not be found.");
    }

    private string AvatarUrlFor(DomainUser user) => user.AvatarUrl ?? avatarUrlBuilder.Build(user.Id, user.UpdatedAt);

    private static string BuildPatternSvg(string displayName, string style)
    {
        var initial = SecurityElement.Escape(displayName.Trim().FirstOrDefault().ToString().ToUpperInvariant());
        var (baseColor, accent, pattern) = style switch
        {
            "apex" => ("#1d4ed8", "#f8fafc", "<path d=\"M0 120 120 0h40L40 120z\" fill=\"#60a5fa\"/>"),
            "grid" => ("#7c2d12", "#fbbf24", "<path d=\"M0 0h160v160H0z\" fill=\"url(#grid)\"/>"),
            "speedline" => ("#0f766e", "#5eead4", "<path d=\"M-20 135 135-20h30L10 135z\" fill=\"#2dd4bf\"/>"),
            "curb" => ("#be123c", "#f8fafc", "<path d=\"M-30 40 40-30 190 120l-70 70z\" fill=\"#f8fafc\" opacity=\".9\"/>"),
            "pitlane" => ("#334155", "#fb923c", "<path d=\"M0 115h160v25H0z\" fill=\"#fb923c\"/><path d=\"M0 18h160v8H0z\" fill=\"#fb923c\"/>"),
            "night-race" => ("#312e81", "#c4b5fd", "<circle cx=\"126\" cy=\"34\" r=\"18\" fill=\"#fef3c7\"/>"),
            "finish-line" => ("#111827", "#f9fafb", "<path d=\"M0 0h160v160H0z\" fill=\"url(#check)\" opacity=\".35\"/>"),
            _ => ("#b91c1c", "#f8fafc", "<path d=\"M0 0h160v160H0z\" fill=\"url(#check)\" opacity=\".42\"/>")
        };
        return $"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 160 160\"><defs><pattern id=\"check\" width=\"32\" height=\"32\" patternUnits=\"userSpaceOnUse\"><path d=\"M0 0h16v16H0zM16 16h16v16H16z\" fill=\"{accent}\"/></pattern><pattern id=\"grid\" width=\"24\" height=\"24\" patternUnits=\"userSpaceOnUse\"><path d=\"M0 0h24v24H0z\" fill=\"none\" stroke=\"{accent}\" stroke-width=\"2\"/></pattern></defs><rect width=\"160\" height=\"160\" fill=\"{baseColor}\"/>{pattern}<text x=\"80\" y=\"100\" text-anchor=\"middle\" font-family=\"Arial,sans-serif\" font-weight=\"700\" font-size=\"76\" fill=\"{accent}\">{initial}</text></svg>";
    }
}
