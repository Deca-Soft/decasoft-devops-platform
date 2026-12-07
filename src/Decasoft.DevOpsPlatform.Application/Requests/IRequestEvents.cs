namespace Decasoft.DevOpsPlatform.Application.Requests;

/// <summary>
/// Says only which request changed, never what changed: a request page or a request list reads again through its own operation
/// runner, with its user's authorization.
/// </summary>
public interface IRequestEvents
{
    /// <summary>
    /// <paramref name="onEvent"/> is called with every request event of this process, on the publisher's thread, and must
    /// return at once; a page marshals onto its circuit. Disposing the result unsubscribes.
    /// </summary>
    IDisposable Subscribe(Action<RequestEvent> onEvent);
}

/// <summary>The services' and the preview job's side of the request notifier; pages get only <see cref="IRequestEvents"/>.</summary>
public interface IRequestEventPublisher
{
    void PublishPreviewFinished(int changeRequestId);

    /// <param name="version">The request's <see cref="Domain.Common.AuditableEntity.Version"/> once the change committed.</param>
    void PublishRequestChanged(int changeRequestId, int version);
}

public enum RequestEventKind
{
    /// <summary>A preview of the request succeeded or failed and its result is stored.</summary>
    PreviewFinished = 1,

    /// <summary>A command on the request committed: created, a version added, submitted, approved, rejected or cancelled.</summary>
    RequestChanged = 2,
}

/// <param name="Version">The request's version after the change; null for <see cref="RequestEventKind.PreviewFinished"/>.</param>
public readonly record struct RequestEvent(RequestEventKind Kind, int ChangeRequestId, int? Version);
