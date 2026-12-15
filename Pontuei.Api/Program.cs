using System.Text;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using FirebaseAdmin;
using Google.Apis.Auth.OAuth2;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using Pontuei.Api.Commons;
using Pontuei.Api.Data;
using Pontuei.Api.Interfaces.Jobs;
using Pontuei.Api.Interfaces.Repositories;
using Pontuei.Api.Interfaces.Services;
using Pontuei.Api.Jobs;
using Pontuei.Api.Models.Settings;
using Pontuei.Api.Repositories;
using Pontuei.Api.Services;
using Pontuei.Shared.Dtos.Objects;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((context, configuration) =>
    configuration.ReadFrom.Configuration(context.Configuration));

Console.WriteLine("=== STARTING ===");
Console.Out.Flush();

try
{
    // =========================================================
    // FIREBASE ADMIN SDK
    // Used for sending push notifications via FCM (Firebase Cloud Messaging)
    // and to login users via Google OAuth.
    // =========================================================
    string? base64Str = Environment.GetEnvironmentVariable("FIREBASE_CREDENTIALS_BASE64");

    if (!string.IsNullOrEmpty(base64Str))
    {
        byte[] jsonBytes = Convert.FromBase64String(base64Str);
        string jsonString = System.Text.Encoding.UTF8.GetString(jsonBytes);

        GoogleCredential credential = CredentialFactory
            .FromJson<ServiceAccountCredential>(jsonString)
            .ToGoogleCredential()
            .CreateScoped("https://www.googleapis.com/auth/firebase.messaging");

        FirebaseApp.Create(new AppOptions
        {
            Credential = credential
        });

        Log.Information("Firebase Admin SDK successfully initialized via Base64 (CredentialFactory).");
    }
    else
    {
        throw new InvalidOperationException("The environment variable FIREBASE_CREDENTIALS_BASE64 is not configured.");
    }

    // =========================================================
    // DATABASE — Entity Framework Core + PostgreSQL
    // =========================================================
    // Kerberos/GSS isn't used; disabling it avoids Npgsql probing for libgssapi_krb5 on Linux.
    Npgsql.NpgsqlConnectionStringBuilder dbConnection = new(builder.Configuration.GetConnectionString("PontueiDb"))
    {
        GssEncryptionMode = Npgsql.GssEncryptionMode.Disable
    };

    builder.Services.AddDbContext<PontueiDbContext>(options =>
        options.UseNpgsql(dbConnection.ConnectionString));

    // =========================================================
    // CACHE — Redis (StackExchange)
    // =========================================================
    builder.Services.AddStackExchangeRedisCache(options =>
    {
        options.Configuration = builder.Configuration.GetConnectionString("Redis");
    });

    Pontuei.Api.Common.MapsterConfig.RegisterMappings();

    // =========================================================
    // AUTHENTICATION — JWT Bearer
    // =========================================================
    IConfigurationSection jwtSettings = builder.Configuration.GetSection("JWT");
    string jwtSecret = jwtSettings["Secret"] ?? string.Empty;

    // Fail fast outside Development if the secret is missing, weak, or still the sample value from appsettings.json.
    const string SampleJwtSecret = "UmaChaveSuperSecretaMuitoLongaParaOJWT123!";
    if (!builder.Environment.IsDevelopment() &&
        (Encoding.UTF8.GetByteCount(jwtSecret) < 32 || jwtSecret == SampleJwtSecret))
    {
        throw new InvalidOperationException("JWT:Secret must be configured with at least 32 bytes and must not be the sample value outside Development.");
    }

    byte[] secretKey = Encoding.UTF8.GetBytes(jwtSecret);

    builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
        .AddJwtBearer(options =>
        {
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
                ValidIssuer = jwtSettings["Issuer"],
                ValidAudience = jwtSettings["Audience"],
                IssuerSigningKey = new SymmetricSecurityKey(secretKey)
            };
        });

    builder.Services.AddAuthorization();

    // =========================================================
    // SETTINGS 
    // =========================================================
    builder.Services.Configure<EmailSettings>(
        builder.Configuration.GetSection("EmailSettings"));

    // =========================================================
    // FORWARDED HEADERS
    // The API only receives traffic through the Caddy reverse proxy (its port is not
    // published in production), so X-Forwarded-For/Proto are trusted from any source on
    // the Docker network. Without this, every client shares Caddy's IP: rate limits become
    // global and session IPs are meaningless.
    // =========================================================
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
        options.ForwardLimit = 1;
    });

    // =========================================================
    // RATE LIMITING 
    // =========================================================
    builder.Services.AddRateLimiter(options =>
    {
        // Politic 1: Global / Generic
        options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(httpContext =>
        {
            string ipAddress = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            return RateLimitPartition.GetFixedWindowLimiter(ipAddress, partition => new FixedWindowRateLimiterOptions
            {
                AutoReplenishment = true,
                PermitLimit = 100,
                Window = TimeSpan.FromMinutes(1)
            });
        });

        // Politic 2: To sensitive routes
        options.AddPolicy("StrictAuthLimit", httpContext =>
        {
            string ipAddress = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            string path = httpContext.Request.Path.ToString().ToLowerInvariant();

            string partitionKey = $"{ipAddress}_{path}";

            return RateLimitPartition.GetFixedWindowLimiter(
                partitionKey: partitionKey,
                factory: partition => new FixedWindowRateLimiterOptions
                {
                    AutoReplenishment = true,
                    PermitLimit = 10,
                    Window = TimeSpan.FromMinutes(1)
                });
        });

        options.OnRejected = async (context, token) =>
        {
            context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;

            // Same body shape as every other API error (ErrorApiResult: code + message).
            ErrorApiResult errorResponse = new ErrorApiResult(
                InternalResultCode.TOO_MANY_REQUESTS,
                StatusCodes.Status429TooManyRequests,
                ErrorMessages.Get(InternalResultCode.TOO_MANY_REQUESTS));

            System.Text.Json.JsonSerializerOptions jsonOptions = new(System.Text.Json.JsonSerializerDefaults.Web);
            jsonOptions.Converters.Add(new JsonStringEnumConverter());

            await context.HttpContext.Response.WriteAsJsonAsync(errorResponse, jsonOptions, token);
        };
    });

    // =========================================================
    // REPOSITORIES
    // =========================================================
    builder.Services.AddScoped<IUnitOfWork, UnitOfWork>();
    builder.Services.AddScoped<IUserRepository, UserRepository>();
    builder.Services.AddScoped<IUserSessionRepository, UserSessionRepository>();
    builder.Services.AddScoped<IVerificationCodeRepository, VerificationCodeRepository>();
    builder.Services.AddScoped<ILoyaltyProgramRepository, LoyaltyProgramRepository>();
    builder.Services.AddScoped<IUserLoyaltyProgramRepository, UserLoyaltyProgramRepository>();
    builder.Services.AddScoped<ITransactionRepository, TransactionRepository>();
    builder.Services.AddScoped<ITransactionMediaRepository, TransactionMediaRepository>();
    builder.Services.AddScoped<INotificationRepository, NotificationRepository>();
    builder.Services.AddScoped<IConfigurationRepository, ConfigurationRepository>();
    builder.Services.AddScoped<IMetadataRepository, MetadataRepository>();

    // =========================================================
    // SERVICES
    // =========================================================
    builder.Services.AddScoped<IAuthService, AuthService>();
    builder.Services.AddScoped<IUserService, UserService>();
    builder.Services.AddScoped<ITokenService, TokenService>();
    builder.Services.AddScoped<IEmailService, EmailService>();
    builder.Services.AddScoped<ILoyaltyProgramService, LoyaltyProgramService>();
    builder.Services.AddScoped<IUserLoyaltyProgramService, UserLoyaltyProgramService>();
    builder.Services.AddScoped<ITransactionService, TransactionService>();
    builder.Services.AddScoped<INotificationService, NotificationService>();
    // Singleton: S3 clients are thread-safe and costly to build per request.
    builder.Services.AddSingleton<IStorageService, S3StorageService>();
    builder.Services.AddScoped<IConfigurationService, ConfigurationService>();
    builder.Services.AddScoped<IMetadataService, MetadataService>();

    // Push notifications — singleton, FirebaseMessaging.DefaultInstance is already a singleton
    builder.Services.AddSingleton<IPushNotificationService, FcmPushNotificationService>();

    // =========================================================
    // BACKGROUND JOB — Overdue Transaction Checker
    // =========================================================
    builder.Services.AddScoped<IOverdueTransactionJob, OverdueTransactionJob>();
    builder.Services.AddScoped<IMediaRetentionJob, MediaRetentionJob>();
    builder.Services.AddHostedService<OverdueTransactionHostedService>();

    // =========================================================
    // CONTROLLERS + SWAGGER
    // =========================================================
    builder.Services.AddControllers()
        .AddJsonOptions(options =>
        {
            options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
        })
    ;
    builder.Services.AddHealthChecks();
    builder.Services.AddEndpointsApiExplorer();
    builder.Services.AddSwaggerGen(options =>
    {
        options.SwaggerDoc("v1", new OpenApiInfo
        {
            Title = ".Ei.Api",
            Version = "v1",
            Description = "Nunca foi tão fácil colocar os pontos nos i's"
        });

        options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
        {
            Name = "Authorization",
            Type = SecuritySchemeType.Http,
            Scheme = "Bearer",
            BearerFormat = "JWT",
            In = ParameterLocation.Header,
            Description = "Informe o token JWT no formato: Bearer {token}"
        });

        options.AddSecurityRequirement(new OpenApiSecurityRequirement
        {
            {
                new OpenApiSecurityScheme
                {
                    Reference = new OpenApiReference
                    {
                        Type = ReferenceType.SecurityScheme,
                        Id = "Bearer"
                    }
                },
                Array.Empty<string>()
            }
        });

        string xmlFile = $"{System.Reflection.Assembly.GetExecutingAssembly().GetName().Name}.xml";
        string xmlPath = Path.Combine(AppContext.BaseDirectory, xmlFile);
        if (File.Exists(xmlPath))
            options.IncludeXmlComments(xmlPath);
    });

    // =========================================================
    // CORS 
    // =========================================================
    builder.Services.AddCors(options =>
    {
        options.AddPolicy("AllowAll", policy =>
            policy.AllowAnyOrigin()
                  .AllowAnyMethod()
                  .AllowAnyHeader());
    });

    // =========================================================
    // BUILD
    // =========================================================
    WebApplication app = builder.Build();

    // =========================================================
    // MIDDLEWARE PIPELINE
    // =========================================================
    // Must run first so logging, rate limiting and session IPs see the real client address.
    app.UseForwardedHeaders();

    app.UseSerilogRequestLogging();

    if (app.Environment.IsDevelopment())
    {
        app.UseStaticFiles();
        app.UseSwagger();
        app.MapGet("/swagger/favicon-32x32.png", () => Results.Redirect("/swagger-ui/favicon.ico"));
        app.MapGet("/swagger/favicon-16x16.png", () => Results.Redirect("/swagger-ui/favicon.ico"));
        app.UseSwaggerUI(options =>
        {
            options.InjectStylesheet("/css/custom.css");
            options.InjectJavascript("/js/custom.js", "text/javascript");
            options.SwaggerEndpoint("/swagger/v1/swagger.json", ".Ei.Api");
            options.RoutePrefix = string.Empty;
            options.DocumentTitle = ".Ei.Api - Swagger UI";
        });
    }

    // Loyalty program logos (static brand assets from the repo, publicly cacheable).
    string? logosDirectory = LoyaltyProgramLogos.FindDirectory(app.Environment.ContentRootPath);
    if (logosDirectory != null)
    {
        app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = new PhysicalFileProvider(logosDirectory),
            RequestPath = LoyaltyProgramLogos.RequestPath,
            OnPrepareResponse = context =>
                context.Context.Response.Headers.CacheControl = "public,max-age=604800"
        });
    }

    // .ei brand assets (e.g. the logo loaded by the e-mails), same caching as the program logos.
    string? brandDirectory = BrandAssets.FindDirectory(app.Environment.ContentRootPath);
    if (brandDirectory != null)
    {
        app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = new PhysicalFileProvider(brandDirectory),
            RequestPath = BrandAssets.RequestPath,
            OnPrepareResponse = context =>
                context.Context.Response.Headers.CacheControl = "public,max-age=604800"
        });
    }

    app.UseCors("AllowAll");

    app.UseAuthentication();
    app.UseAuthorization();

    app.UseRateLimiter();

    app.MapControllers();
    app.MapHealthChecks("/health").DisableRateLimiting();

    Log.Information(".EI API Ready. Environment: {Environment}", app.Environment.EnvironmentName);

    await AdminUserSeeder.SeedAsync(app.Services, app.Configuration);

    try
    {
        await LoyaltyProgramLogoSeeder.SeedAsync(app.Services, app.Environment);
    }
    catch (Exception ex)
    {
        // Logos are cosmetic: a failure here must not take the whole API down.
        Log.Error(ex, "Loyalty program logo seed failed. The API will start without it.");
    }

    app.Run();
}
catch (Exception ex)
{
    Console.WriteLine($"=== FATAL EXCEPTION: {ex.GetType().Name}: {ex.Message} ===");
    Console.Out.Flush();
    Log.Fatal(ex, "Failed to start the application.");
    Environment.ExitCode = 1;
}
finally
{
    Log.CloseAndFlush();
}