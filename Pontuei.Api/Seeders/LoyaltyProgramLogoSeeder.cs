using Pontuei.Api.Commons;
using Pontuei.Api.Data;
using Pontuei.Api.Interfaces.Repositories;
using Pontuei.Api.Models;

/// <summary>
/// Points each catalogue program to its static logo (<c>/static/logos/{file}</c>).
/// Only fills programs without a logo, or still pointing to the old public storage bucket
/// (<c>/pontuei-programs/...</c>, from when logos were uploaded to MinIO); custom URLs set by
/// an admin are left alone.
/// </summary>
public static class LoyaltyProgramLogoSeeder
{
    private const string LegacyBucketPrefix = "/pontuei-programs/";

    private static readonly Dictionary<string, string> LogoMap = new()
    {
        { "Esfera",           "Esfera.webp" },
        { "Dotz",             "Dotz.webp" },
        { "Livelo",           "Livelo.webp" },
        { "Inter Loop",       "InterLoop.webp" },
        { "XP Investimentos", "XPInvestimentos.webp" },
        { "Átomos",           "Atomos.webp" },
        { "Smiles",           "Smiles.webp" },
        { "Latam Pass",       "LatamPass.webp" },
        { "Azul Fidelidade",  "Azul.webp" },
        { "Itaú",             "Itau.webp" },
        { "Caixa",            "Caixa.webp" },
        { "Stix",             "Stix.webp" },
    };

    public static async Task SeedAsync(IServiceProvider services, IWebHostEnvironment environment)
    {
        using IServiceScope scope = services.CreateScope();

        PontueiDbContext dbContext = scope.ServiceProvider.GetRequiredService<PontueiDbContext>();
        IUnitOfWork unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        ILogger<Program> logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();

        string? logosDirectory = LoyaltyProgramLogos.FindDirectory(environment.ContentRootPath);

        if (logosDirectory == null)
        {
            logger.LogWarning("Logos directory (assets/LoyaltyPrograms) not found. Skipping logo seed.");
            return;
        }

        List<LoyaltyProgram> programs = dbContext.LoyaltyPrograms.Where(p => !p.IsDeleted).ToList();
        int updated = 0;

        foreach (LoyaltyProgram program in programs)
        {
            bool needsLogo = string.IsNullOrEmpty(program.LoyaltyProgramLogoUrl)
                || program.LoyaltyProgramLogoUrl.StartsWith(LegacyBucketPrefix, StringComparison.Ordinal);

            if (!needsLogo || !LogoMap.TryGetValue(program.LoyaltyProgramName, out string? fileName))
                continue;

            if (!File.Exists(Path.Combine(logosDirectory, fileName)))
            {
                logger.LogWarning("Logo file not found for {Program}: {FileName}", program.LoyaltyProgramName, fileName);
                continue;
            }

            program.LoyaltyProgramLogoUrl = LoyaltyProgramLogos.UrlFor(fileName);
            updated++;
        }

        if (updated > 0)
            await unitOfWork.CommitAsync();

        logger.LogInformation("Logo seed completed. {Count} program(s) updated.", updated);
    }
}
