using System.Text;
using Pontuei.Shared.Enums;
using SkiaSharp;

namespace Pontuei.Api.Commons;

/// <summary>
/// Validates uploaded transaction media by content (not by file name or client-declared MIME type).
/// Only images Skia can decode and PDFs are accepted.
/// </summary>
public static class MediaFileInspector
{
    public const long MaxFileSizeBytes = 10 * 1024 * 1024;   // 10 MB per file
    public const int MaxMediaPerTransaction = 6;              // matches the app's media grid
    public const long MaxRequestBytes = MaxMediaPerTransaction * MaxFileSizeBytes + 1024 * 1024;

    /// <summary>
    /// Returns the detected media type, or <c>null</c> when the file is empty, too large,
    /// or neither a decodable image nor a PDF.
    /// </summary>
    public static async Task<TransactionMediaFileType?> DetectTypeAsync(IFormFile file, CancellationToken cancellationToken = default)
    {
        if (file.Length == 0 || file.Length > MaxFileSizeBytes)
            return null;

        await using (Stream headerStream = file.OpenReadStream())
        {
            byte[] header = new byte[5];
            int read = await headerStream.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, cancellationToken);

            if (read == header.Length && Encoding.ASCII.GetString(header) == "%PDF-")
                return TransactionMediaFileType.Pdf;
        }

        await using Stream imageStream = file.OpenReadStream();
        SKSizeI? size = ImageProcessor.Identify(imageStream);

        if (size == null || (long)size.Value.Width * size.Value.Height > ImageProcessor.MaxPixels)
            return null;

        return TransactionMediaFileType.Image;
    }
}
