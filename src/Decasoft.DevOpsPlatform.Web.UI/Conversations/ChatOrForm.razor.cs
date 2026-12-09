using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Domain.Common;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.Web.UI.Conversations;

/// <summary>
/// The New request page's choice between the assistant's chat and the form (DOP-165): the chat first while it is offered,
/// the form, which stays the manual path, otherwise or when the person picks it.
/// </summary>
public sealed partial class ChatOrForm
{
    private ChatOffer offer = ChatOffer.NotOffered;
    private bool useForm;

    /// <summary>The form, shown whenever the chat is not.</summary>
    [Parameter]
    public RenderFragment? ChildContent { get; set; }

    /// <summary>The page shows its access message: no choice is offered.</summary>
    [Parameter]
    public bool Blocked { get; set; }

    /// <summary>The assistant's conversation, kept in the address so a reload or a second tab opens it again.</summary>
    [SupplyParameterFromQuery(Name = "conversation")]
    public Guid? ConversationPublicId { get; set; }

    [Inject]
    private IOperationRunner Runner { get; set; } = default!;

    [Inject]
    private NavigationManager Navigation { get; set; } = default!;

    [Inject]
    private ILogger<ChatOrForm> Logger { get; set; } = default!;

    private bool ChatMode => offer == ChatOffer.Available && !useForm && !Blocked;

    protected override async Task OnInitializedAsync()
    {
        try
        {
            offer = await Runner.RunAsync<AgentChatOffers, ChatOffer>((s, ct) => Task.FromResult(s.Get()), CancellationToken.None);
        }
        catch (DomainException exception)
        {
            ChatLog.Refused(Logger, exception.Code);
        }
#pragma warning disable CA1031 // The form stays whatever happened to the chat's offer; an escaping exception would end the circuit.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            ChatLog.Failed(Logger, exception.GetType().Name);
        }
    }

    private Task ConversationChangedAsync(Guid? publicId)
    {
        Navigation.NavigateTo(publicId is { } id ? $"/requests/new?conversation={id}" : "/requests/new", replace: true);
        return Task.CompletedTask;
    }
}
