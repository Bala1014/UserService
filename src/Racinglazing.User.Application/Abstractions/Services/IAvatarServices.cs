namespace Racinglazing.User.Application.Abstractions.Services;

public sealed record ProcessedAvatar(byte[] Bytes, string ContentType);
public sealed record StoredAvatar(Stream Content, string ContentType);

public interface IAvatarImageProcessor
{
    Task<ProcessedAvatar> ProcessAsync(Stream source, string? declaredContentType, CancellationToken ct = default);
}

public interface IAvatarStorage
{
    Task SaveAsync(string key, ReadOnlyMemory<byte> content, string contentType, CancellationToken ct = default);
    Task<StoredAvatar?> OpenReadAsync(string key, CancellationToken ct = default);
    Task DeleteAsync(string key, CancellationToken ct = default);
}

public interface IAvatarUrlBuilder
{
    string Build(Guid userId, DateTimeOffset version);
}
