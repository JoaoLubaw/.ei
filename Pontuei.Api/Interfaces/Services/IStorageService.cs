using Pontuei.Shared.Enums;

namespace Pontuei.Api.Interfaces.Services;

/// <summary>
/// Private storage for transaction media (receipts, screenshots, PDFs) on an S3-compatible server.
/// </summary>
public interface IStorageService
{
    /// <summary>
    /// Name of the private bucket that holds transaction media.
    /// </summary>
    string MediaBucket { get; }

    /// <summary>
    /// Uploads a transaction media file whose type was already validated by content
    /// (images are re-encoded to WebP, upright and downscaled; PDFs are stored as-is).
    /// Returns the storage path (<c>/{bucket}/{userId}/{transactionId}/{guid}.{ext}</c>).
    /// </summary>
    Task<string> UploadMediaAsync(IFormFile file, TransactionMediaFileType fileType, Guid userId, Guid transactionId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes a media file given the path returned by <see cref="UploadMediaAsync"/>.
    /// </summary>
    Task DeleteFileAsync(string fileUrl);

    /// <summary>
    /// Generates a time-limited URL for a private object, signed for the public storage endpoint.
    /// </summary>
    string GeneratePreSignedUrl(string bucketName, string objectKey, int expirationInMinutes = 60);
}
