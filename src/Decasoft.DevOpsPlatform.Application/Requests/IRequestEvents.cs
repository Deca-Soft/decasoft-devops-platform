namespace Decasoft.DevOpsPlatform.Application.Requests;

/// <summary>
/// Says only which request changed, or whose notifications did, never what changed: a request page, a request list or a bell
/// reads again through its own operation runner, with its user's authorization.
/// </summary>
public interface IRequestEvents
{
    /// <summary>
    /// <paramref name="onEvent"/> is called with every request event of this process, on the publisher's thread, and must
    /// return at once; a page marshals onto its circuit. Disposing the result unsubscribes.
    /// </summary>
    IDisposable Subscribe(Action<RequestEvent> onEvent);

    /// <summary>
    /// <paramref name="onChanged"/> is called with whose notifications were added or marked read, once that committed, on the
    /// publisher's thread, and must return at once. Disposing the result unsubscribes.
    /// </summary>
    IDisposable SubscribeToNotifications(Action<IReadOnlyList<int>> onChanged);
}

/// <summary>The services' and the preview job's side of the request notifier; pages get only <see cref="IRequestEvents"/>.</summary>
public interface IRequestEventPublisher
{
    void PublishPreviewFinished(int changeRequestId);

    /// <summary>A verification of the request was queued, taken, or finished with or without a result; or the job took, sent or ended its platform run.</summary>
    void PublishVerificationChanged(int changeRequestId);

    /// <param name="version">The request's <see cref="Domain.Common.AuditableEntity.Version"/> once the change committed.</param>
    /// <param name="requesterUserId">Who made the request, which no change alters.</param>
    void PublishRequestChanged(int changeRequestId, int version, int requesterUserId);

    /// <summary>Publishes nothing for an empty list.</summary>
    /// <param name="recipientUserIds">Whose notifications were added or marked read, once that committed.</param>
    void PublishNotificationsChanged(IReadOnlyCollection<int> recipientUserIds);
}

public enum RequestEventKind
{
    /// <summary>A preview of the request succeeded or failed and its result is stored.</summary>
    PreviewFinished = 1,

    /// <summary>
    /// A command on the request committed: created, a version added, submitted, approved, rejected, cancelled or marked as run; or
    /// a verification marked it verified or failed.
    /// </summary>
    RequestChanged = 2,

    /// <summary>A verification of the request was queued, taken, or finished, or a platform run of it moved on: the page reads it again.</summary>
    VerificationChanged = 3,
}

/// <param name="Version">The request's version after the change; null for <see cref="RequestEventKind.PreviewFinished"/> and <see cref="RequestEventKind.VerificationChanged"/>.</param>
/// <param name="RequesterUserId">
/// Who made the request, so a list of a person's own requests tells their new request from another person's; null for
/// <see cref="RequestEventKind.PreviewFinished"/> and <see cref="RequestEventKind.VerificationChanged"/>.
/// </param>
public readonly record struct RequestEvent(RequestEventKind Kind, int ChangeRequestId, int? Version, int? RequesterUserId);
