using Bunit;
using Decasoft.DevOpsPlatform.Web.UI;
using Decasoft.DevOpsPlatform.Web.UI.Conversations;

namespace Decasoft.DevOpsPlatform.ComponentTests;

/// <summary>The assistant column's header (DOP-234).</summary>
[TestClass]
public sealed class AssistantChatTests : ComponentTest
{
    [TestMethod]
    public void TheHeaderSaysTheAssistantDraftsARequestThePersonSavesAndNeverChangesAzure()
    {
        using var context = CreateContext();

        var chat = context.Render<AssistantChat>();

        Assert.AreEqual(
            "Reads your projects, blueprints and inventory, and drafts a request you save yourself. It never changes Azure.",
            chat.Find($"[data-testid={TestIds.ChatColumn}] .chat-head .caption").TextContent.Trim());
    }
}
