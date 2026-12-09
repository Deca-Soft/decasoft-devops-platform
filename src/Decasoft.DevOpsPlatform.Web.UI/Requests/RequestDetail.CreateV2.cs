using Decasoft.DevOpsPlatform.Application.Conversations;

namespace Decasoft.DevOpsPlatform.Web.UI.Requests;

/// <summary><b>Create v2 with the assistant</b> (docs/23 §13): the requester continues the request in the assistant's chat.</summary>
public partial class RequestDetail
{
    private bool chatOffered;

    private bool MayCreateV2 => chatOffered && !editing && page is { IsMine: true } && ChatDraftStarts.Offered(page.Request.Summary);

    private Task CreateV2Async()
    {
        var command = new StartDraftForRequestCommand(Guid.NewGuid(), ChangeRequestId, page!.Request.Summary.VersionCount);
        return SendAsync(
            async () =>
            {
                var conversation = await Runner.RunAsync<ChatDraftViews, Guid>((s, ct) => s.StartForRequestAsync(command, ct), CancellationToken.None);
                Navigation.NavigateTo($"/requests/new?conversation={conversation}");
            },
            notice: null,
            reload: false,
            changesRequest: false);
    }
}
