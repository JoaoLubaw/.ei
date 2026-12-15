using Android.Graphics;
using Android.Media;
using Path = System.IO.Path;

namespace Pontuei.App.Services;

/// <summary>
/// Prepares picked photos for upload, on the device: applies the EXIF orientation (otherwise the
/// photo would come out rotated, since re-encoding drops the EXIF tag), scales the longest side down
/// to <see cref="MaxDimension"/> and re-encodes as JPEG. A 3–5 MB camera photo becomes a few hundred KB,
/// and formats the API can't read (HEIC/HEIF from Samsung/iPhone cameras) arrive as JPEG.
/// The API still processes the image (WebP, metadata stripped), so this is only about size and format.
/// </summary>
public static class UploadImagePreparer
{
    /// <summary>Same limit the API applies to stored images.</summary>
    public const int MaxDimension = 2560;

    /// <summary>Larger sources are refused before decoding (they would only waste memory and time).</summary>
    public const long MaxSourceBytes = 50L * 1024 * 1024;

    private const int JpegQuality = 85;
    private const string PreparedFilePrefix = "upload_";

    /// <summary>True when the file starts with the PDF signature (the API checks the same way).</summary>
    public static bool IsPdf(string path)
    {
        try
        {
            using FileStream stream = File.OpenRead(path);
            Span<byte> header = stackalloc byte[5];
            return stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) == header.Length
                && header.SequenceEqual("%PDF-"u8);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Returns the path of a JPEG ready to upload (in the cache folder), or <c>null</c> when the file
    /// isn't an image this device can decode. Runs off the UI thread.
    /// </summary>
    public static Task<string?> PrepareAsync(string sourcePath) => Task.Run(() => Prepare(sourcePath));

    /// <summary>Removes a file created by <see cref="PrepareAsync"/> (never the user's original).</summary>
    public static void DeletePrepared(string? path)
    {
        if (string.IsNullOrEmpty(path) || !Path.GetFileName(path).StartsWith(PreparedFilePrefix, StringComparison.Ordinal))
            return;

        try { File.Delete(path); } catch { /* cache folder: Android cleans it eventually */ }
    }

    private static string? Prepare(string sourcePath)
    {
        try
        {
            BitmapFactory.Options bounds = new() { InJustDecodeBounds = true };
            BitmapFactory.DecodeFile(sourcePath, bounds);
            if (bounds.OutWidth <= 0 || bounds.OutHeight <= 0)
                return null;

            // Decode already reduced by a power of two (cheap), keeping at least MaxDimension.
            int sampleSize = 1;
            while (Math.Max(bounds.OutWidth, bounds.OutHeight) / (sampleSize * 2) >= MaxDimension)
                sampleSize *= 2;

            using Bitmap? decoded = BitmapFactory.DecodeFile(sourcePath, new BitmapFactory.Options { InSampleSize = sampleSize });
            if (decoded == null)
                return null;

            using Matrix matrix = new();
            ApplyExifOrientation(sourcePath, matrix);

            float scale = Math.Min(1f, (float)MaxDimension / Math.Max(decoded.Width, decoded.Height));
            if (scale < 1f)
                matrix.PostScale(scale, scale);

            Bitmap output = matrix.IsIdentity
                ? decoded
                : Bitmap.CreateBitmap(decoded, 0, 0, decoded.Width, decoded.Height, matrix, filter: true);

            try
            {
                // JPEG has no transparency: transparent areas (PNG screenshots, stickers) would turn black.
                if (output.HasAlpha)
                {
                    Bitmap flat = Bitmap.CreateBitmap(output.Width, output.Height, Bitmap.Config.Argb8888!);
                    using (Canvas canvas = new(flat))
                    {
                        canvas.DrawColor(Android.Graphics.Color.White);
                        canvas.DrawBitmap(output, 0, 0, null);
                    }
                    if (!ReferenceEquals(output, decoded)) output.Recycle();
                    output = flat;
                }

                string target = Path.Combine(FileSystem.CacheDirectory, $"{PreparedFilePrefix}{Guid.NewGuid():N}.jpg");
                using (FileStream file = File.Create(target))
                {
                    if (!output.Compress(Bitmap.CompressFormat.Jpeg!, JpegQuality, file))
                        return null;
                }
                return target;
            }
            finally
            {
                if (!ReferenceEquals(output, decoded))
                {
                    output.Recycle();
                    output.Dispose();
                }
                decoded.Recycle();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[UploadImagePreparer] {sourcePath}: {ex.Message}");
            return null;
        }
    }

    /// <summary>EXIF orientation (1–8) as a rotation/mirror; HEIF EXIF is read on Android 9+.</summary>
    private static void ApplyExifOrientation(string path, Matrix matrix)
    {
        int orientation;
        try
        {
            orientation = new ExifInterface(path).GetAttributeInt(ExifInterface.TagOrientation, 1);
        }
        catch
        {
            return;
        }

        switch (orientation)
        {
            case 2: matrix.SetScale(-1, 1); break;                      // mirrored
            case 3: matrix.SetRotate(180); break;
            case 4: matrix.SetRotate(180); matrix.PostScale(-1, 1); break; // mirrored vertically
            case 5: matrix.SetRotate(90); matrix.PostScale(-1, 1); break;  // transpose
            case 6: matrix.SetRotate(90); break;
            case 7: matrix.SetRotate(-90); matrix.PostScale(-1, 1); break; // transverse
            case 8: matrix.SetRotate(-90); break;
        }
    }
}
