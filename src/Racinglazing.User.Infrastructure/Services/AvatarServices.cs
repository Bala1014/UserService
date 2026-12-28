using Google.Cloud.Storage.V1;
using ImageMagick;
using Microsoft.Extensions.Options;
using Racinglazing.User.Application.Abstractions.Services;
using Racinglazing.User.Domain.Common;

namespace Racinglazing.User.Infrastructure.Services;

public sealed class AvatarOptions
{
    public const string SectionName = "Avatar";
    public string? BucketName { get; init; }
    public string? PublicBaseUrl { get; init; }
    public string LocalStoragePath { get; init; } = "avatar-storage";
}

public sealed class AvatarUrlBuilder(IOptions<AvatarOptions> options) : IAvatarUrlBuilder
{
    public string Build(Guid userId, DateTimeOffset version)
    {
        var baseUrl = options.Value.PublicBaseUrl?.TrimEnd('/');
        if (string.IsNullOrWhiteSpace(baseUrl))
            throw new InvalidOperationException("Avatar:PublicBaseUrl must be configured for avatar updates.");
        return $"{baseUrl}/api/v1/users/{userId}/avatar?v={version.ToUnixTimeMilliseconds()}";
    }
}

public sealed class MagickAvatarImageProcessor : IAvatarImageProcessor
{
    private static readonly HashSet<string> AllowedTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/jpeg", "image/png", "image/webp", "image/gif"
    };

    public Task<ProcessedAvatar> ProcessAsync(Stream source, string? declaredContentType, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(declaredContentType) || !AllowedTypes.Contains(declaredContentType))
            throw new ValidationFailedException("INVALID_AVATAR", "Use a JPEG, PNG, WebP, or GIF image for your avatar.");
        try
        {
            using var image = new MagickImage(source);
            if (image.Format is not (MagickFormat.Jpeg or MagickFormat.Png or MagickFormat.WebP or MagickFormat.Gif))
                throw new ValidationFailedException("INVALID_AVATAR", "The selected file is not a supported image.");
            if (image.Width < 32 || image.Height < 32)
                throw new ValidationFailedException("INVALID_AVATAR", "Avatar images must be at least 32 by 32 pixels.");
            // Fill the 512px square without distorting the source, then crop the
            // overflow around its centre. Magick.NET's Resize(width, height)
            // alone fits *inside* the box, so it can leave a non-square result.
            image.Resize(new MagickGeometry(512, 512) { FillArea = true });
            image.Crop(512, 512, Gravity.Center);
            image.ResetPage();
            image.Format = MagickFormat.WebP;
            image.Quality = 85;
            return Task.FromResult(new ProcessedAvatar(image.ToByteArray(), "image/webp"));
        }
        catch (ValidationFailedException) { throw; }
        catch (MagickException)
        {
            throw new ValidationFailedException("INVALID_AVATAR", "The selected file is not a valid image.");
        }
    }
}

public sealed class GoogleCloudAvatarStorage(IOptions<AvatarOptions> options) : IAvatarStorage
{
    private readonly string _bucket = options.Value.BucketName ?? throw new InvalidOperationException("Avatar:BucketName is required.");
    private readonly StorageClient _client = StorageClient.Create();

    public async Task SaveAsync(string key, ReadOnlyMemory<byte> content, string contentType, CancellationToken ct = default)
    {
        await using var stream = new MemoryStream(content.ToArray());
        await _client.UploadObjectAsync(_bucket, key, contentType, stream, cancellationToken: ct);
    }

    public async Task<StoredAvatar?> OpenReadAsync(string key, CancellationToken ct = default)
    {
        try
        {
            var stream = new MemoryStream();
            var obj = await _client.DownloadObjectAsync(_bucket, key, stream, cancellationToken: ct);
            stream.Position = 0;
            return new StoredAvatar(stream, obj.ContentType ?? "image/webp");
        }
        catch (Google.GoogleApiException exception) when (exception.Error?.Code == 404) { return null; }
    }

    public async Task DeleteAsync(string key, CancellationToken ct = default)
    {
        try { await _client.DeleteObjectAsync(_bucket, key, cancellationToken: ct); }
        catch (Google.GoogleApiException exception) when (exception.Error?.Code == 404) { }
    }
}

public sealed class FileSystemAvatarStorage(IOptions<AvatarOptions> options) : IAvatarStorage
{
    private readonly string _root = Path.GetFullPath(options.Value.LocalStoragePath);

    public async Task SaveAsync(string key, ReadOnlyMemory<byte> content, string contentType, CancellationToken ct = default)
    {
        var path = GetPath(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, content.ToArray(), ct);
    }

    public Task<StoredAvatar?> OpenReadAsync(string key, CancellationToken ct = default)
    {
        var path = GetPath(key);
        return Task.FromResult<StoredAvatar?>(File.Exists(path)
            ? new StoredAvatar(File.OpenRead(path), "image/webp") : null);
    }

    public Task DeleteAsync(string key, CancellationToken ct = default)
    {
        var path = GetPath(key);
        if (File.Exists(path)) File.Delete(path);
        return Task.CompletedTask;
    }

    private string GetPath(string key)
    {
        var path = Path.GetFullPath(Path.Combine(_root, key));
        if (!path.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidOperationException("Invalid avatar storage key.");
        return path;
    }
}
