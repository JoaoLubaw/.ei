using SkiaSharp;

namespace Pontuei.Api.Commons;

/// <summary>
/// Image handling for uploaded media (SkiaSharp, MIT).
/// Decodes the upload, applies the EXIF orientation (phone photos are often stored sideways),
/// downscales to <see cref="MaxDimension"/> and re-encodes as WebP.
/// Re-encoding also strips metadata such as GPS coordinates from the stored file.
/// </summary>
public static class ImageProcessor
{
    public const int MaxDimension = 2560;
    public const int WebpQuality = 80;

    /// <summary>Guards against decompression bombs (tiny files that expand to huge bitmaps).</summary>
    public const long MaxPixels = 50_000_000;

    /// <summary>
    /// Returns the image dimensions if <paramref name="stream"/> holds an image Skia can decode, otherwise <c>null</c>.
    /// Reads only the header — the pixels are not decoded.
    /// </summary>
    public static SKSizeI? Identify(Stream stream)
    {
        using SKCodec? codec = SKCodec.Create(stream);
        return codec == null ? null : new SKSizeI(codec.Info.Width, codec.Info.Height);
    }

    /// <summary>
    /// Decodes <paramref name="input"/>, fixes orientation, downscales and returns the WebP bytes.
    /// Throws <see cref="InvalidDataException"/> when the image can't be decoded.
    /// </summary>
    public static byte[] ToWebp(Stream input)
    {
        using SKCodec codec = SKCodec.Create(input) ?? throw new InvalidDataException("Unsupported image format.");

        if ((long)codec.Info.Width * codec.Info.Height > MaxPixels)
            throw new InvalidDataException("Image is too large.");

        SKImageInfo decodeInfo = codec.Info.WithColorType(SKColorType.Rgba8888).WithAlphaType(SKAlphaType.Premul);

        using SKBitmap decoded = new SKBitmap(decodeInfo);
        SKCodecResult result = codec.GetPixels(decodeInfo, decoded.GetPixels());

        if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
            throw new InvalidDataException($"Image could not be decoded ({result}).");

        using SKBitmap oriented = ApplyOrigin(decoded, codec.EncodedOrigin);
        using SKBitmap resized = Downscale(oriented);
        using SKImage image = SKImage.FromBitmap(resized);
        using SKData data = image.Encode(SKEncodedImageFormat.Webp, WebpQuality)
            ?? throw new InvalidDataException("Image could not be encoded as WebP.");

        return data.ToArray();
    }

    /// <summary>
    /// Returns a bitmap no larger than <see cref="MaxDimension"/> on its longest side (a copy, or the same pixels re-wrapped).
    /// </summary>
    private static SKBitmap Downscale(SKBitmap source)
    {
        int longest = Math.Max(source.Width, source.Height);

        if (longest <= MaxDimension)
            return source.Copy();

        float scale = (float)MaxDimension / longest;
        SKImageInfo target = new SKImageInfo(
            Math.Max(1, (int)Math.Round(source.Width * scale)),
            Math.Max(1, (int)Math.Round(source.Height * scale)),
            source.ColorType,
            source.AlphaType);

        return source.Resize(target, new SKSamplingOptions(SKCubicResampler.Mitchell))
            ?? throw new InvalidDataException("Image could not be resized.");
    }

    /// <summary>
    /// Draws <paramref name="source"/> into a new bitmap so that it is displayed upright,
    /// according to the EXIF orientation (<see cref="SKEncodedOrigin"/>).
    /// </summary>
    private static SKBitmap ApplyOrigin(SKBitmap source, SKEncodedOrigin origin)
    {
        if (origin == SKEncodedOrigin.TopLeft)
            return source.Copy();

        float w = source.Width;
        float h = source.Height;

        // Point mapping (x, y) → (x', y'), expressed as SKMatrix(scaleX, skewX, transX, skewY, scaleY, transY, 0, 0, 1):
        //   x' = scaleX·x + skewX·y + transX ;  y' = skewY·x + scaleY·y + transY
        SKMatrix matrix = origin switch
        {
            SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),     // mirror horizontally
            SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1), // rotate 180°
            SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),   // mirror vertically
            SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),       // transpose
            SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),     // rotate 90° clockwise
            SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1), // transverse
            SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1),   // rotate 90° counter-clockwise
            _ => SKMatrix.Identity
        };

        bool swapsAxes = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop
            or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;

        SKBitmap target = new SKBitmap(new SKImageInfo(
            swapsAxes ? source.Height : source.Width,
            swapsAxes ? source.Width : source.Height,
            source.ColorType,
            source.AlphaType));

        using SKCanvas canvas = new SKCanvas(target);
        canvas.SetMatrix(matrix);

        // Rotations by 90° and mirrors map pixels 1:1, so nearest-neighbour sampling is lossless.
        using SKImage sourceImage = SKImage.FromBitmap(source);
        canvas.DrawImage(sourceImage, 0, 0, new SKSamplingOptions(SKFilterMode.Nearest));
        canvas.Flush();

        return target;
    }
}
