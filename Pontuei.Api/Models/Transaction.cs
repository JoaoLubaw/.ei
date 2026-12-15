using System.ComponentModel.DataAnnotations.Schema;
using System.Runtime.Serialization;

using Pontuei.Api.Commons;
using Pontuei.Shared.Enums;

namespace Pontuei.Api.Models;

/// <summary>
/// Represents a transaction made by a user, including details about the purchase, associated loyalty program, 
/// and media files related to the transaction.
/// </summary>
[Table("transaction"), DataContract]
public class Transaction : BaseEntity
{
    [Column("transaction_id"), DataMember]
    public Guid TransactionId { get; set; }


    /// <summary>
    /// Unique identifier for the user who made the transaction.
    /// </summary>
    [Column("user_id"), DataMember]
    public Guid UserId { get; set; }

    [ForeignKey("UserId"), IgnoreDataMember]
    public virtual User? User { get; set; }

    /// <summary>
    /// Unique identifier for the loyalty program associated with the transaction.
    /// This field establishes a relationship between the transaction and the loyalty program, allowing for tracking of user-specific interactions and rewards within the context of that program.
    /// </summary>
    [Column("loyalty_program_id"), DataMember]
    public int LoyaltyProgramId { get; set; }

    [ForeignKey("LoyaltyProgramId"), IgnoreDataMember]
    public virtual LoyaltyProgram? LoyaltyProgram { get; set; }


    /// <summary>
    /// The description of the transaction, which is a required field and provides details about the purchase, such as items bought or services rendered.
    /// </summary>
    [Column("transaction_description"), DataMember]
    public required string TransactionDescription { get; set; }

    /// <summary>
    /// The store where the transaction took place, which is a required field and indicates the location or vendor associated with the purchase.   
    /// </summary>
    [Column("transaction_store"), DataMember]
    public required string TransactionStore { get; set; }


    /// <summary>
    /// The total value of the transaction, which is a required field and represents the monetary amount spent during the purchase. 
    /// This value is used to calculate loyalty points and track user spending within the loyalty program.
    /// </summary>
    [Column("transaction_total_value"), DataMember]
    public decimal TransactionTotalValue { get; set; }

    /// <summary>
    /// The number of loyalty points earned per unit of currency spent in the transaction, which is a required field and is used to calculate the total points awarded to the user based on their spending.
    /// </summary>
    [Column("transaction_points_per_real"), DataMember]
    public decimal TransactionPointsPerReal { get; set; }

    /// <summary>
    /// The estimated number of loyalty points earned from the transaction, which is a required field and provides users with an estimate of the rewards they will receive for their purchase.
    /// </summary>
    [Column("transaction_estimated_points"), DataMember]
    public decimal TransactionEstimatedPoints { get; set; }

    /// <summary>
    /// The actual number of loyalty points received from the transaction, which is an optional field (populated once the program confirms the credit) and indicates the final points awarded to the user after any adjustments or verifications.
    /// </summary>
    [Column("transaction_actual_received_points"), DataMember]
    public decimal? TransactionActualReceivedPoints { get; set; }


    /// <summary>
    /// The date of the transaction purchase, which is a required field and indicates when the purchase was made.
    /// </summary>
    [Column("transaction_purchase_date"), DataMember]
    public DateOnly TransactionPurchaseDate { get; set; }

    /// <summary>
    /// The date when the transaction item was received, which is an optional field and can be used to track the time taken for item processing or verification.
    /// </summary>
    [Column("transaction_item_receipt_date"), DataMember]
    public DateOnly? TransactionItemReceiptDate { get; set; }

    /// <summary>
    /// The number of days allowed for transaction receipt, which is a required field and determines the deadline for item verification.
    /// </summary>
    [Column("transaction_receipt_deadline_days"), DataMember]
    public short TransactionReceiptDeadlineDays { get; set; }


    /// <summary>
    /// The current status of the transaction, which is a required field and indicates whether the transaction is pending, approved, or rejected.
    /// </summary>
    [Column("transaction_status"), DataMember]
    public TransactionStatus TransactionStatus { get; set; }

    /// <summary>
    /// The date and time when the transaction status was last updated, which is an optional field and can be used to track changes in the transaction's approval or rejection process.
    /// </summary>
    [Column("transaction_status_updated_at"), DataMember]
    public DateOnly? TransactionStatusUpdatedAt { get; set; }

    /// <summary>
    /// When the status became Received or Disputed (server time). Starts the receipt retention period
    /// (<see cref="Commons.MediaRetention"/>); the status date above is chosen by the user and may be backdated.
    /// </summary>
    [Column("transaction_closed_at"), DataMember]
    public DateTime? TransactionClosedAt { get; set; }

    /// <summary>When the user was notified that the receipts will be deleted.</summary>
    [Column("transaction_media_purge_warned_at"), DataMember]
    public DateTime? TransactionMediaPurgeWarnedAt { get; set; }

    /// <summary>When the receipts were deleted at the end of the retention period.</summary>
    [Column("transaction_media_purged_at"), DataMember]
    public DateTime? TransactionMediaPurgedAt { get; set; }

    /// <summary>
    /// Date by which the points should have been credited:
    /// <c>(item receipt date, or purchase date when the item hasn't been received yet) + deadline days</c>.
    /// </summary>
    [IgnoreDataMember]
    public DateOnly Deadline => ComputeDeadline(TransactionPurchaseDate, TransactionItemReceiptDate, TransactionReceiptDeadlineDays);

    /// <summary>
    /// <c>true</c> when the transaction is already flagged as <see cref="TransactionStatus.Late"/>,
    /// or is still <see cref="TransactionStatus.Pending"/> and its deadline has passed (Brasília time).
    /// </summary>
    [IgnoreDataMember]
    public bool IsOverdue =>
        TransactionStatus == TransactionStatus.Late ||
        (TransactionStatus == TransactionStatus.Pending && BrazilTime.Today > Deadline);

    /// <summary>
    /// Shared deadline rule, so repositories and jobs compute it exactly like the entity does.
    /// </summary>
    public static DateOnly ComputeDeadline(DateOnly purchaseDate, DateOnly? itemReceiptDate, int deadlineDays) =>
        (itemReceiptDate ?? purchaseDate).AddDays(deadlineDays);

    [IgnoreDataMember]
    public virtual ICollection<TransactionMedia> TransactionMedias { get; set; } = new List<TransactionMedia>();
}