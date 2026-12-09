using Bunit;
using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Web.UI.Time;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.FluentUI.AspNetCore.Components;

namespace Decasoft.DevOpsPlatform.ComponentTests;

public abstract class ComponentTest
{
    protected static readonly DateTimeOffset Now = new(2026, 12, 7, 10, 0, 0, TimeSpan.Zero);

    private protected FakeOperationRunner Runner { get; } = new();

    private protected RequestEventNotifier RequestEvents { get; } = new(NullLogger<RequestEventNotifier>.Instance);

    private protected AgentConversationNotifier ChatEvents { get; } = new(NullLogger<AgentConversationNotifier>.Instance);

    [TestCleanup]
    public void EveryCallTheTestMadeWasAnswered() =>
        Assert.IsEmpty(Runner.Unanswered, string.Join(", ", Runner.Unanswered.Select(call => $"{call.Service.Name} -> {call.Result.Name}")));

    // A click, an event or a timer tick reaches the page through its dispatcher, which may still be busy: a WaitFor releases the test from
    // inside it. This returns once everything sent so far has run; it can't wait for work that is itself waiting, such as a held read.
    private protected static void WaitForTheDispatcher<TComponent>(IRenderedComponent<TComponent> page)
        where TComponent : IComponent =>
        Assert.IsTrue(page.InvokeAsync(() => { }).Wait(BunitContext.DefaultWaitTimeout), "The page's dispatcher did not finish what the test sent it.");

    private protected BunitContext CreateContext()
    {
        var context = new BunitContext();
        // Fluent's web components and the page's own modules call JS that no test browser answers; Loose answers each with default.
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddFluentUIComponents();
        context.Services.AddSingleton<IOperationRunner>(Runner);
        context.Services.AddScoped<IUserTimeZone, UserTimeZone>();
        context.Services.AddSingleton(new InventoryRunNotifier(NullLogger<InventoryRunNotifier>.Instance).Events);
        context.Services.AddSingleton(RequestEvents.Events);
        context.Services.AddSingleton(ChatEvents.Events);
        // The New request page asks whether to offer the chat; a test about the chat answers otherwise.
        Runner.Answer<AgentChatOffers, ChatOffer>(ChatOffer.Unavailable);
        context.Services.AddSingleton<TimeProvider>(new FakeTimeProvider(Now));
        return context;
    }
}
