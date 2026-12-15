using Pontuei.Api.Models;
using Pontuei.Shared.Enums;

namespace Pontuei.Api.Commons;

/// <summary>
/// How long receipts (transaction media) are kept after a transaction is closed. They only matter
/// while the points can still be questioned, and they carry personal data (name, CPF, address on
/// the invoice), so they are deleted afterwards (LGPD data minimisation). The public privacy policy
/// and terms (joaolubawaski.com.br/projetos/pontuei) state these same periods: keep them in sync.
/// </summary>
public static class MediaRetention
{
    /// <summary>Days after "Received".</summary>
    public const int ReceivedDays = 60;

    /// <summary>Days after "Disputed": a complaint with the program (or Procon) takes longer.</summary>
    public const int DisputedDays = 180;

    /// <summary>The user is notified this many days before, and never gets less notice than this.</summary>
    public const int NoticeDays = 7;

    /// <summary>
    /// Last day (Brasília) the receipts are available; they are deleted on the first daily run after it.
    /// Null while the transaction is open or once the receipts were deleted.
    /// </summary>
    public static DateOnly? AvailableUntil(Transaction transaction)
    {
        if (transaction.TransactionMediaPurgedAt != null
            || transaction.TransactionClosedAt is not DateTime closedAt
            || transaction.TransactionStatus is not (TransactionStatus.Received or TransactionStatus.Disputed))
        {
            return null;
        }

        int days = transaction.TransactionStatus == TransactionStatus.Disputed ? DisputedDays : ReceivedDays;
        DateOnly end = ToBrazilDate(closedAt).AddDays(days);

        // A notice sent late (job offline, transactions closed before this rule existed) pushes the end.
        if (transaction.TransactionMediaPurgeWarnedAt is DateTime warnedAt)
        {
            DateOnly minimumEnd = ToBrazilDate(warnedAt).AddDays(NoticeDays);
            if (minimumEnd > end) end = minimumEnd;
        }

        return end;
    }

    private static DateOnly ToBrazilDate(DateTime utc) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), BrazilTime.TimeZone));
}
