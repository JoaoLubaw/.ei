namespace Pontuei.Api.Models.Settings;

public class EmailSettings
{
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; }
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public string From { get; set; } = string.Empty;
    public string FromName { get; set; } = ".ei - Pontuei";

    /// <summary>
    /// Where replies go (e.g. pontuei@joaolubawaski.com.br, forwarded to a real inbox).
    /// Empty: the e-mails say they are automatic and shouldn't be answered.
    /// </summary>
    public string ReplyTo { get; set; } = string.Empty;

    /// <summary>
    /// Public HTTPS URL of the logo in the e-mail header (the API serves it at
    /// /static/brand/email-logo.png). Empty: the header shows ".ei" as text.
    /// </summary>
    public string LogoUrl { get; set; } = string.Empty;

    /// <summary>Project page linked in the footer (site, privacy policy, terms).</summary>
    public string SiteUrl { get; set; } = "https://joaolubawaski.com.br/projetos/pontuei";
}
