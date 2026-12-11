using System.Collections.Concurrent;

using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;

using Pontuei.Api.Commons;
using Pontuei.Api.Interfaces.Services;
using Pontuei.Shared.Enums;

namespace Pontuei.Api.Services;

/// <summary>
/// Transaction media storage on any S3-compatible server (SeaweedFS in this project).
/// Uses only core S3 operations — create bucket, put, delete and pre-signed GET — so the
/// backend can be swapped without code changes. Registered as a singleton: the S3 clients
/// are thread-safe and costly to create.
/// </summary>
public class S3StorageService : IStorageService
{
    private readonly IAmazonS3 _s3Client;
    private readonly IAmazonS3 _signingClient;
    private readonly Protocol _signingProtocol;
    private readonly string _bucketMedia;
    private readonly ILogger<S3StorageService> _logger;
    private readonly ConcurrentDictionary<string, bool> _ensuredBuckets = new();

    public S3StorageService(IConfiguration configuration, ILogger<S3StorageService> logger)
    {
        _logger = logger;

        string accessKey = configuration["Storage:AccessKey"] ?? throw new ArgumentNullException("Storage:AccessKey is not configured.");
        string secretKey = configuration["Storage:SecretKey"] ?? throw new ArgumentNullException("Storage:SecretKey is not configured.");
        string serviceUrl = configuration["Storage:Endpoint"] ?? throw new ArgumentNullException("Storage:Endpoint is not configured.");
        _bucketMedia = configuration["Storage:BucketMedia"] ?? throw new ArgumentNullException("Storage:BucketMedia is not configured.");

        // Pre-signed URLs embed the host in the signature, so they must be generated with the
        // endpoint the *phone* will call (e.g. https://storage.pontuei.joaolubawaski.com.br), not the internal one.
        string? publicUrl = configuration["Storage:PublicEndpoint"];

        _s3Client = new AmazonS3Client(new BasicAWSCredentials(accessKey, secretKey), BuildConfig(serviceUrl));
        string signingUrl = string.IsNullOrWhiteSpace(publicUrl) ? serviceUrl : publicUrl;
        _signingClient = string.IsNullOrWhiteSpace(publicUrl)
            ? _s3Client
            : new AmazonS3Client(new BasicAWSCredentials(accessKey, secretKey), BuildConfig(publicUrl));

        // GetPreSignedURL defaults to HTTPS regardless of ServiceURL; follow the endpoint's scheme.
        _signingProtocol = new Uri(signingUrl).Scheme == Uri.UriSchemeHttp ? Protocol.HTTP : Protocol.HTTPS;
    }

    private static AmazonS3Config BuildConfig(string serviceUrl) => new AmazonS3Config
    {
        ServiceURL = serviceUrl,
        ForcePathStyle = true,
        AuthenticationRegion = "us-east-1",
        // AWS SDK v4 sends CRC checksums with "aws-chunked" uploads by default; many
        // S3-compatible servers don't support that. Only send/verify checksums when required.
        RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
        ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED
    };

    public string MediaBucket => _bucketMedia;

    public async Task<string> UploadMediaAsync(IFormFile file, TransactionMediaFileType fileType, Guid userId, Guid transactionId, CancellationToken cancellationToken = default)
    {
        await EnsureBucketExistsAsync(_bucketMedia, cancellationToken);

        byte[] content;
        string contentType;
        string extension;

        if (fileType == TransactionMediaFileType.Image)
        {
            await using Stream input = file.OpenReadStream();
            content = ImageProcessor.ToWebp(input);
            contentType = "image/webp";
            extension = ".webp";
        }
        else
        {
            await using Stream input = file.OpenReadStream();
            using MemoryStream buffer = new MemoryStream();
            await input.CopyToAsync(buffer, cancellationToken);
            content = buffer.ToArray();
            contentType = "application/pdf";
            extension = ".pdf";
        }

        string objectKey = $"{userId}/{transactionId}/{Guid.NewGuid()}{extension}";

        using MemoryStream uploadStream = new MemoryStream(content);
        await _s3Client.PutObjectAsync(new PutObjectRequest
        {
            BucketName = _bucketMedia,
            Key = objectKey,
            InputStream = uploadStream,
            ContentType = contentType,
            AutoCloseStream = false
        }, cancellationToken);

        _logger.LogInformation("Media uploaded to storage. Key: {ObjectKey} ({Bytes} bytes)", objectKey, content.Length);

        return $"/{_bucketMedia}/{objectKey}";
    }

    public async Task DeleteFileAsync(string fileUrl)
    {
        string prefix = $"/{_bucketMedia}/";
        string fileKey = fileUrl.StartsWith(prefix, StringComparison.Ordinal)
            ? fileUrl[prefix.Length..]
            : fileUrl.TrimStart('/');

        await _s3Client.DeleteObjectAsync(new DeleteObjectRequest
        {
            BucketName = _bucketMedia,
            Key = fileKey
        });

        _logger.LogInformation("File deleted from storage. Key: {FileKey}", fileKey);
    }

    public string GeneratePreSignedUrl(string bucketName, string objectKey, int expirationInMinutes = 60)
    {
        return _signingClient.GetPreSignedURL(new GetPreSignedUrlRequest
        {
            BucketName = bucketName,
            Key = objectKey,
            Verb = HttpVerb.GET,
            Protocol = _signingProtocol,
            Expires = DateTime.UtcNow.AddMinutes(expirationInMinutes)
        });
    }

    /// <summary>
    /// Creates the bucket on first use (ListBuckets + PutBucket: supported by every S3-compatible server).
    /// </summary>
    private async Task EnsureBucketExistsAsync(string bucketName, CancellationToken cancellationToken)
    {
        if (_ensuredBuckets.ContainsKey(bucketName))
            return;

        ListBucketsResponse buckets = await _s3Client.ListBucketsAsync(cancellationToken);

        if (buckets.Buckets?.Any(b => b.BucketName == bucketName) != true)
        {
            try
            {
                await _s3Client.PutBucketAsync(new PutBucketRequest { BucketName = bucketName }, cancellationToken);
                _logger.LogInformation("Bucket created: {BucketName}", bucketName);
            }
            catch (AmazonS3Exception ex) when (ex.ErrorCode is "BucketAlreadyOwnedByYou" or "BucketAlreadyExists")
            {
                // Created concurrently by another request — fine.
            }
        }

        _ensuredBuckets[bucketName] = true;
    }
}
