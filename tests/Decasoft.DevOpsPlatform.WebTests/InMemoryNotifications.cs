using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Notifications;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Decasoft.DevOpsPlatform.WebTests;

/// <summary>
/// The notifications table for a host without a database, beside <see cref="InMemoryRequests"/>: rows are kept as added, as the
/// immediate unit of work commits, the unique key the SQL schema holds is checked on add, and reads see a request by the same
/// scope the request store applies.
/// </summary>
internal sealed class InMemoryNotifications(InMemoryRequests requests) : INotificationRepository
{
    private readonly Lock _lock = new();
    private readonly List<Notification> _rows = [];
    private int _lastId;

    public IReadOnlyList<Notification> Rows
    {
        get
        {
            lock (_lock)
            {
                return [.. _rows];
            }
        }
    }

    public void ReplaceRepository(IServiceCollection services)
    {
        services.RemoveAll<INotificationRepository>();
        services.AddSingleton<INotificationRepository>(this);
    }

    public void Add(Notification notification)
    {
        ArgumentNullException.ThrowIfNull(notification);
        lock (_lock)
        {
            if (_rows.Any(n => n.SourceKind == notification.SourceKind && n.SourceId == notification.SourceId
                && n.RecipientUserId == notification.RecipientUserId && n.Type == notification.Type))
            {
                throw new DomainException(PersistenceErrorCodes.DuplicateKey, DomainErrorKind.Conflict, "The row already exists.");
            }

            typeof(Notification).GetProperty(nameof(Notification.Id))!.SetValue(notification, ++_lastId);
            _rows.Add(notification);
        }
    }

    public Task<IReadOnlyList<TResult>> ListLatestVisibleAsync<TResult>(
        int recipientUserId, RequestScope scope, bool withApprovalItems, Expression<Func<Notification, TResult>> selector, CancellationToken cancellationToken)
    {
        var visible = requests.VisibleTo(scope).Select(r => r.Id).ToHashSet();
        lock (_lock)
        {
            return Task.FromResult<IReadOnlyList<TResult>>([.. _rows
                .Where(n => n.RecipientUserId == recipientUserId && (withApprovalItems || n.Type != NotificationType.ApprovalNeeded) && visible.Contains(n.ChangeRequestId))
                .OrderByDescending(n => n.Id).Take(Notification.ListMaxCount + 1).AsQueryable().Select(selector)]);
        }
    }

    public Task<int> CountUnreadVisibleAsync(int recipientUserId, RequestScope scope, bool withApprovalItems, int upTo, CancellationToken cancellationToken)
    {
        var visible = requests.VisibleTo(scope).ToDictionary(r => r.Id);
        lock (_lock)
        {
            return Task.FromResult(_rows
                .Where(n => n.RecipientUserId == recipientUserId && n.ReadAtUtc is null && visible.TryGetValue(n.ChangeRequestId, out var r)
                    && (n.Type != NotificationType.ApprovalNeeded
                        || (withApprovalItems && r.Status == ChangeRequestStatus.Submitted && r.RequesterUserId != recipientUserId && r.FirstApproverUserId != recipientUserId))
                    && (n.Type != NotificationType.ApprovalNeeded
                        || !_rows.Any(newer => newer.RecipientUserId == recipientUserId && newer.Id > n.Id && newer.ChangeRequestId == n.ChangeRequestId
                            && newer.Type == NotificationType.ApprovalNeeded)))
                .Take(upTo)
                .Count());
        }
    }

    public Task<int> MarkReadAsync(int notificationId, int recipientUserId, DateTimeOffset readAtUtc, CancellationToken cancellationToken) =>
        Task.FromResult(MarkRead(n => n.Id == notificationId && n.RecipientUserId == recipientUserId, readAtUtc));

    public Task<int> MarkAllReadAsync(int recipientUserId, int upToNotificationId, DateTimeOffset readAtUtc, CancellationToken cancellationToken) =>
        Task.FromResult(MarkRead(n => n.RecipientUserId == recipientUserId && n.Id <= upToNotificationId, readAtUtc));

    public Task<int> DeleteExpiredAsync(DateTimeOffset readBeforeUtc, DateTimeOffset createdBeforeUtc, int maxCount, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            var expired = _rows
                .Where(n => (n.ReadAtUtc is { } read && read < readBeforeUtc) || (n.ReadAtUtc is null && n.CreatedAtUtc < createdBeforeUtc))
                .OrderBy(n => n.Id)
                .Take(maxCount)
                .ToList();
            _rows.RemoveAll(expired.Contains);
            return Task.FromResult(expired.Count);
        }
    }

    public Task<IReadOnlyList<int>> ListRecipientsOfSourceAsync(NotificationSource sourceKind, int sourceId, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            return Task.FromResult<IReadOnlyList<int>>([.. _rows.Where(n => n.SourceKind == sourceKind && n.SourceId == sourceId)
                .Select(n => n.RecipientUserId).Distinct().Order().Take(Notification.MaxRecipientsPerSource)]);
        }
    }

    public Task<IReadOnlyList<int>> ListRecipientsOfRequestAsync(int changeRequestId, NotificationType type, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            return Task.FromResult<IReadOnlyList<int>>([.. _rows.Where(n => n.ChangeRequestId == changeRequestId && n.Type == type)
                .Select(n => n.RecipientUserId).Distinct().Order().Take(Notification.MaxRecipientsPerSource)]);
        }
    }

    private int MarkRead(Func<Notification, bool> rows, DateTimeOffset readAtUtc)
    {
        lock (_lock)
        {
            var marked = _rows.Where(n => (n.ReadAtUtc is null || n.ReadAtUtc == readAtUtc) && rows(n)).ToList();
            foreach (var notification in marked)
            {
                typeof(Notification).GetProperty(nameof(Notification.ReadAtUtc))!.SetValue(notification, readAtUtc);
            }

            return marked.Count;
        }
    }
}
