using System.Net;
using System.Net.Mail;
using System.Net.Mime;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using Pontuei.Api.Interfaces.Services;
using Pontuei.Api.Models.Settings;

namespace Pontuei.Api.Services;

/// <summary>
/// Transactional e-mails of the .ei app. Every message uses the same layout as the app:
/// beige background, the .ei logo, a white card and the app's green / late-red accents.
/// E-mail clients only reliably support inline styles and tables, so that's all the template uses.
/// </summary>
public partial class EmailService : IEmailService
{
    // App palette (Pontuei.App): background, text, green and the late-card red.
    private const string Beige = "#EDE8E8";
    private const string Ink = "#1A1A1A";
    private const string Body = "#3F3838";
    private const string Muted = "#7A7272";
    private const string Green = "#3A6B4A";
    private const string GreenLight = "#4E8A61";
    private const string Slate = "#343A46";
    private const string LateRed = "#C8102E";
    // No single quotes here: it goes inside style='...' attributes.
    private const string FontStack = "Poppins, \"Segoe UI\", Helvetica, Arial, sans-serif";

    private readonly EmailSettings _settings;
    private readonly ILogger<EmailService> _logger;

    public EmailService(IOptions<EmailSettings> settings, ILogger<EmailService> logger)
    {
        _settings = settings.Value;
        _logger = logger;
    }

    public async Task SendVerificationEmailAsync(string toEmail, string userName, string verificationCode)
    {
        string subject = "Só mais um ponto! Confirme seu e-mail no .ei";
        userName = WebUtility.HtmlEncode(userName);

        string content = $@"
            {Title($"Olá, {userName}!")}
            {Paragraph("Estamos quase lá! Falta só confirmar seu e-mail, ele é muito importante pra gente (assim como você).")}
            {Paragraph("Use o código abaixo no aplicativo para concluir a criação da sua conta:")}
            {CodeBox(verificationCode)}
            {Note("Se você não se cadastrou no .ei, pode ignorar este e-mail. (Mas, se quiser, a gente também quer você por aqui.)")}";

        await SendEmailAsync(toEmail, subject, $"Seu código de confirmação: {verificationCode}", content);
    }

    public async Task SendResetPasswordToken(string toEmail, string userName, string code)
    {
        string subject = "Seu código para redefinir a senha · .ei";
        userName = WebUtility.HtmlEncode(userName);

        string content = $@"
            {Title($"Esqueceu a senha, {userName}?")}
            {Paragraph("Relaxa, a gente super te entende! Vamos resolver isso agora mesmo.")}
            {Paragraph("Para redefinir sua senha, digite este código no aplicativo:")}
            {CodeBox(code)}
            {Note("O código vale por 15 minutos. Se não foi você quem pediu, ignore este e-mail: sua senha continua a mesma.")}";

        await SendEmailAsync(toEmail, subject, $"Seu código para redefinir a senha: {code}", content);
    }

    public async Task SendEmailChangeNotificationAsync(string toEmail, string completeName, string newEmail)
    {
        string subject = "Alerta de segurança: pedido de troca de e-mail · .ei";
        completeName = WebUtility.HtmlEncode(completeName);
        newEmail = WebUtility.HtmlEncode(newEmail);

        string content = $@"
            {Title($"Olá, {completeName}.")}
            {Paragraph("Recebemos um pedido para trocar o e-mail de acesso da sua conta no .ei para:")}
            <p style='margin: 20px 0; text-align: center; font-family: {FontStack}; font-size: 17px; font-weight: 600; color: {Ink};'>{newEmail}</p>
            {Paragraph("A troca só acontece depois que o código enviado para o novo endereço for confirmado no app.")}
            {Callout("<strong>Não foi você?</strong> Troque sua senha agora mesmo no aplicativo.", "#FFF6E0", "#D99A00", "#6B4E00")}";

        await SendEmailAsync(toEmail, subject, $"Pedido para trocar o e-mail da sua conta para {newEmail}", content);
    }

    public async Task SendEmailChangeCodeAsync(string toEmail, string completeName, string code)
    {
        string subject = "Código para confirmar seu novo e-mail · .ei";
        completeName = WebUtility.HtmlEncode(completeName);

        string content = $@"
            {Title($"Olá, {completeName}.")}
            {Paragraph("Recebemos um pedido para usar este e-mail na sua conta do .ei.")}
            {Paragraph("Para confirmar, digite este código no aplicativo:")}
            {CodeBox(code)}
            {Note("O código vale por 15 minutos. Se você não pediu essa troca, ignore esta mensagem.")}";

        await SendEmailAsync(toEmail, subject, $"Seu código para confirmar o novo e-mail: {code}", content);
    }

    public async Task SendOverdueTransactionEmailAsync(
        string toEmail, string userName, string store,
        string programName, DateOnly deadline, int estimatedPoints)
    {
        string subject = "Eii, um prazo de pontos venceu · .ei";
        userName = WebUtility.HtmlEncode(userName);
        store = WebUtility.HtmlEncode(store);
        programName = WebUtility.HtmlEncode(programName);

        string details = $@"
            {DetailRow("Loja", store)}
            {DetailRow("Programa", programName)}
            {DetailRow("Prazo", deadline.ToString("dd/MM/yyyy"))}
            {DetailRow("Pontos esperados", $"{estimatedPoints:N0} pts")}";

        string content = $@"
            {Title($"Atenção, {userName}!")}
            {Paragraph("O prazo para os pontos desta compra caírem já passou, e ela ainda não foi marcada como recebida:")}
            {Callout($"<table role='presentation' width='100%' cellpadding='0' cellspacing='0' border='0'>{details}</table>", "#FCEDEF", LateRed, Ink)}
            {Paragraph($"Abra o app e confira se os pontos já entraram. Se não, pode ser a hora de falar com a {programName}.")}
            {Note("Você recebeu este e-mail porque as notificações por e-mail estão ativas no .ei.")}";

        await SendEmailAsync(toEmail, subject, $"O prazo dos pontos da sua compra em {store} venceu em {deadline:dd/MM/yyyy}", content);
    }

    // ── Building blocks (inline styles only: e-mail clients drop <style> and most CSS) ──

    private static string Title(string text) =>
        $"<h1 style='margin: 0 0 16px 0; font-family: {FontStack}; font-size: 22px; line-height: 1.3; font-weight: 600; color: {Ink};'>{text}</h1>";

    private static string Paragraph(string text) =>
        $"<p style='margin: 0 0 14px 0; font-family: {FontStack}; font-size: 15px; line-height: 1.6; color: {Body};'>{text}</p>";

    private static string Note(string text) =>
        $"<p style='margin: 24px 0 0 0; font-family: {FontStack}; font-size: 13px; line-height: 1.6; color: {Muted};'>{text}</p>";

    private static string CodeBox(string code) => $@"
        <table role='presentation' cellpadding='0' cellspacing='0' border='0' align='center' style='margin: 26px auto;'>
            <tr>
                <td style='background-color: #E8F1EB; border: 1px solid #CFE3D6; border-radius: 14px; padding: 16px 30px;
                           font-family: {FontStack}; font-size: 30px; font-weight: 700; letter-spacing: 8px; color: {Green}; text-align: center;'>
                    {WebUtility.HtmlEncode(code)}
                </td>
            </tr>
        </table>";

    private static string Callout(string innerHtml, string background, string accent, string textColor) => $@"
        <table role='presentation' width='100%' cellpadding='0' cellspacing='0' border='0' style='margin: 20px 0;'>
            <tr>
                <td style='background-color: {background}; border-left: 5px solid {accent}; border-radius: 10px; padding: 16px 18px;
                           font-family: {FontStack}; font-size: 14px; line-height: 1.6; color: {textColor};'>
                    {innerHtml}
                </td>
            </tr>
        </table>";

    private static string DetailRow(string label, string value) => $@"
        <tr>
            <td style='padding: 4px 0; font-family: {FontStack}; font-size: 14px; color: {Muted};'>{label}</td>
            <td style='padding: 4px 0; font-family: {FontStack}; font-size: 14px; font-weight: 600; color: {Ink}; text-align: right;'>{value}</td>
        </tr>";

    /// <summary>
    /// Sends the e-mail: the content wrapped in the .ei layout (HTML) plus a plain-text version,
    /// which text-only clients show and which helps spam filters.
    /// </summary>
    private async Task SendEmailAsync(string toEmail, string subject, string preheader, string innerHtmlContent)
    {
        try
        {
            string html = BuildHtmlTemplate(subject, preheader, innerHtmlContent);

            using MailMessage mail = new MailMessage
            {
                From = new MailAddress(_settings.From, _settings.FromName),
                Subject = subject
            };
            mail.To.Add(toEmail);

            if (!string.IsNullOrWhiteSpace(_settings.ReplyTo))
                mail.ReplyToList.Add(new MailAddress(_settings.ReplyTo, _settings.FromName));

            mail.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(ToPlainText(innerHtmlContent), null, MediaTypeNames.Text.Plain));
            mail.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(html, null, MediaTypeNames.Text.Html));

            using SmtpClient smtp = new SmtpClient(_settings.Host, _settings.Port)
            {
                Credentials = new NetworkCredential(_settings.Username, _settings.Password),
                EnableSsl = true
            };

            await smtp.SendMailAsync(mail);

            _logger.LogInformation("Email '{Subject}' successfully sent.", subject);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send email '{Subject}'.", subject);
            throw;
        }
    }

    /// <summary>The .ei layout: logo on the app's beige, a white card with a green top strip, footer.</summary>
    private string BuildHtmlTemplate(string title, string preheader, string content)
    {
        string logo = string.IsNullOrWhiteSpace(_settings.LogoUrl)
            ? $"<span style='font-family: {FontStack}; font-size: 40px; font-weight: 800; letter-spacing: -1px; color: {Ink};'>.ei</span>"
            : $"<img src='{WebUtility.HtmlEncode(_settings.LogoUrl)}' width='120' alt='.ei' style='display: block; margin: 0 auto; width: 120px; height: auto; border: 0;'>";

        string replyLine = string.IsNullOrWhiteSpace(_settings.ReplyTo)
            ? "Este é um e-mail automático, não é preciso respondê-lo."
            : "Ficou com alguma dúvida? É só responder este e-mail.";

        string siteLink = string.IsNullOrWhiteSpace(_settings.SiteUrl)
            ? string.Empty
            : $" · <a href='{WebUtility.HtmlEncode(_settings.SiteUrl)}' style='color: {Green}; text-decoration: underline;'>Conheça o .ei</a>";

        return $@"<!DOCTYPE html>
<html lang='pt-BR'>
<head>
    <meta charset='UTF-8'>
    <meta name='viewport' content='width=device-width, initial-scale=1.0'>
    <meta name='color-scheme' content='light'>
    <title>{WebUtility.HtmlEncode(title)}</title>
    <link href='https://fonts.googleapis.com/css2?family=Poppins:wght@400;600;700;800&amp;display=swap' rel='stylesheet'>
</head>
<body style='margin: 0; padding: 0; background-color: {Beige};'>
    <!-- Preview text shown next to the subject in the inbox -->
    <div style='display: none; max-height: 0; overflow: hidden; opacity: 0; color: {Beige};'>{WebUtility.HtmlEncode(preheader)}</div>

    <table role='presentation' width='100%' cellpadding='0' cellspacing='0' border='0' style='background-color: {Beige};'>
        <tr>
            <td align='center' style='padding: 32px 12px 40px 12px;'>
                <table role='presentation' width='100%' cellpadding='0' cellspacing='0' border='0' style='max-width: 560px;'>

                    <tr>
                        <td align='center' style='padding: 0 0 24px 0;'>{logo}</td>
                    </tr>

                    <tr>
                        <td style='background-color: #FFFFFF; border-radius: 20px; overflow: hidden; box-shadow: 0 10px 24px rgba(0,0,0,0.08);'>
                            <table role='presentation' width='100%' cellpadding='0' cellspacing='0' border='0'>
                                <tr>
                                    <td height='6' style='height: 6px; line-height: 6px; font-size: 0; background-color: {Green};
                                                          background-image: linear-gradient(90deg, {Slate}, {GreenLight}, {Slate});'>&nbsp;</td>
                                </tr>
                                <tr>
                                    <td style='padding: 34px 32px 32px 32px;'>
                                        {content}
                                    </td>
                                </tr>
                            </table>
                        </td>
                    </tr>

                    <tr>
                        <td align='center' style='padding: 26px 20px 0 20px; font-family: {FontStack}; font-size: 12px; line-height: 1.7; color: {Muted};'>
                            Nunca foi tão fácil colocar os pontos nos I's.<br>
                            {replyLine}<br>
                            &copy; {DateTime.UtcNow.Year} .ei · Pontuei{siteLink}
                        </td>
                    </tr>

                </table>
            </td>
        </tr>
    </table>
</body>
</html>";
    }

    /// <summary>Plain-text version of the content: tags stripped, entities decoded, blank lines collapsed.</summary>
    private static string ToPlainText(string html)
    {
        string text = BlockEndRegex().Replace(html, "\n");
        text = TagRegex().Replace(text, string.Empty);
        text = WebUtility.HtmlDecode(text);
        text = SpacesRegex().Replace(text, " ");
        text = BlankLinesRegex().Replace(text, "\n\n");
        return text.Trim() + "\n\n—\n.ei · Pontuei";
    }

    [GeneratedRegex(@"</(p|h1|tr|table|div)>|<br\s*/?>", RegexOptions.IgnoreCase)]
    private static partial Regex BlockEndRegex();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex TagRegex();

    [GeneratedRegex(@"[ \t]+")]
    private static partial Regex SpacesRegex();

    [GeneratedRegex(@"\s*\n\s*(\n\s*)+")]
    private static partial Regex BlankLinesRegex();
}
