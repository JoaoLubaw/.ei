namespace Pontuei.Api.Commons;

/// <summary>
/// Versions of the public legal texts (joaolubawaski.com.br/projetos/pontuei/termos and /privacidade,
/// in the Portfolio repository). New accounts record the terms version they accepted: bump it here
/// whenever the published terms/privacy version changes.
/// </summary>
public static class LegalTexts
{
    /// <summary>1.1.0 (2026-12-15): receipts deleted 60/180 days after the transaction is closed.</summary>
    public const string CurrentTermsVersion = "1.1.0";
}
