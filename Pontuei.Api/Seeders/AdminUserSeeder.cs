using Pontuei.Api.Data;
using Pontuei.Api.Interfaces.Repositories;
using Pontuei.Api.Models;
using Pontuei.Shared.Common;

public static class AdminUserSeeder
{
    public static async Task SeedAsync(IServiceProvider services, IConfiguration config)
    {
        using IServiceScope scope = services.CreateScope();
        PontueiDbContext dbContext = scope.ServiceProvider.GetRequiredService<PontueiDbContext>();
        IUserRepository userRepo = scope.ServiceProvider.GetRequiredService<IUserRepository>();
        IUnitOfWork unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        ILogger<Program> logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();

        string? adminEmail = config["AdminSeed:Email"];
        string? adminPassword = config["AdminSeed:Password"];

        if (string.IsNullOrWhiteSpace(adminEmail) || string.IsNullOrWhiteSpace(adminPassword))
        {
            logger.LogWarning("AdminSeed:Email/AdminSeed:Password not configured. Skipping admin seed.");
            return;
        }

        // Never create an admin with a weak/empty password (e.g. ADMIN_PASSWORD left blank in .env).
        if (!ValidationUtils.IsValidEmail(adminEmail) || !ValidationUtils.IsValidPassword(adminPassword))
        {
            logger.LogError("AdminSeed credentials are invalid or the password does not meet the password policy. Skipping admin seed.");
            return;
        }

        User? existing = await userRepo.GetByEmailAsync(adminEmail, verifyNotDeleted: false);
        if (existing != null)
        {
            logger.LogInformation("Admin user already exists.");
            return;
        }

        logger.LogInformation("Seeding admin user.");

        string passwordHash = BCrypt.Net.BCrypt.HashPassword(adminPassword);

        User admin = new()
        {
            UserName = "Admin",
            UserEmail = adminEmail,
            UserPasswordHash = passwordHash,
            UserIsAdmin = true,
            UserEmailVerified = true,
            UserEmailVerifiedAt = DateTime.UtcNow,
            UserEmailNotificationsEnabled = false,
            UserPushNotificationsEnabled = false,
            UserAcceptedTerms = true,
            UserAcceptedTermsAt = DateTime.UtcNow,
            UserAcceptedTermsVersion = Pontuei.Api.Commons.LegalTexts.CurrentTermsVersion,
            CreationTime = DateTime.UtcNow,
            CreationUser = "seed"
        };

        dbContext.Users.Add(admin);
        await unitOfWork.CommitAsync();

        logger.LogInformation("Admin user seeded successfully.");
    }
}