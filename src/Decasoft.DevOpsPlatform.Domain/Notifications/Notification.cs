using Decasoft.DevOpsPlatform.Domain.Common;

namespace Decasoft.DevOpsPlatform.Domain.Notifications;

public enum NotificationType
{
    /// <summary>To an approver: a request waits for a decision, the first or a production change's second.</summary>
    ApprovalNeeded = 1,

    Approved = 2,

    /// <summary>The reason stays in the decision's audit entry; the row holds only its id.</summary>
    Rejected = 3,

    /// <summary>To the requester: a production change has its first approval and waits for a second approver.</summary>
    SecondApprovalNeeded = 4,

    PreviewSucceeded = 5,

    /// <summary>A failure the preview job recorded, a timeout of its own call included.</summary>
    PreviewFailed = 6,

    CancelledByAdmin = 7,

    /// <summary>A preview that expired before any pass finished it: nothing was checked, and nothing failed.</summary>
    PreviewNotFinished = 8,
}

/// <summary>What made the notification: the id in <see cref="Notification.SourceId"/> is that row's.</summary>
public enum NotificationSource
{
    AuditEntry = 1,
    PreviewRun = 2,
}

/// <summary>
/// One person's notice that a request changed. Ids only, never text: the bell reads the request, and a rejection's reason, at
/// read time with the reader's own scope. No <c>Version</c>: it is inserted once with the command that made it, and the only
/// change, marking it read, sets <see cref="ReadAtUtc"/> once and is the same however often it repeats (docs/17 "Concurrency").
/// </summary>
public sealed class Notification
{
    public const int ListMaxCount = 50;

    /// <summary>The badge counts up to this and then shows "99+".</summary>
    public const int BadgeMaxCount = 99;

    /// <summary>Approvers named by one "approval needed": far above the team that decides on requests.</summary>
    public const int MaxApproversNotified = 500;

    /// <summary>People one source names: the approvers of one "approval needed" and the requester's item of the same command.</summary>
    public const int MaxRecipientsPerSource = MaxApproversNotified + 1;

    public static readonly TimeSpan KeepAfterRead = TimeSpan.FromDays(30);

    public static readonly TimeSpan KeepUnread = TimeSpan.FromDays(90);

    private Notification()
    {
    }

    public int Id { get; private set; }

    public int RecipientUserId { get; private set; }

    public NotificationType Type { get; private set; }

    public int ChangeRequestId { get; private set; }

    public NotificationSource SourceKind { get; private set; }

    public int SourceId { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset? ReadAtUtc { get; private set; }

    /// <param name="sourceId">The saved audit entry's or preview run's id: with the kind, the recipient and the type, the row's idempotency key.</param>
    public static Notification Create(int recipientUserId, NotificationType type, int changeRequestId, NotificationSource sourceKind, int sourceId, DateTimeOffset createdAtUtc)
    {
        if (recipientUserId < 1 || changeRequestId < 1 || sourceId < 1 || !Enum.IsDefined(type) || !Enum.IsDefined(sourceKind))
        {
            throw new DomainException("notifications.reference_invalid", DomainErrorKind.Validation, "A notification needs a recipient, a request and the saved row that made it.");
        }

        return new Notification
        {
            RecipientUserId = recipientUserId,
            Type = type,
            ChangeRequestId = changeRequestId,
            SourceKind = sourceKind,
            SourceId = sourceId,
            CreatedAtUtc = createdAtUtc.ToUniversalTime(),
        };
    }
}
