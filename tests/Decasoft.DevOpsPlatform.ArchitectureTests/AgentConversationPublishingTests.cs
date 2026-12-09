using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.ArchitectureTests.Probes;

namespace Decasoft.DevOpsPlatform.ArchitectureTests;

/// <summary>
/// A conversation change makes every open chat of that conversation read it again: only the Internal Agent API's endpoints and
/// the chat's own Stop may publish one. Pages get <see cref="IAgentConversationEvents"/>, an object with no publish method; the
/// UI must not name the notifier, which has one.
/// </summary>
[TestClass]
public sealed class AgentConversationPublishingTests
{
    private static readonly string Publisher = typeof(AgentConversationNotifier).FullName!;

    [TestMethod]
    public void TheUiAssemblyDoesNotReferenceTheConversationNotifier()
    {
        Assert.IsFalse(References(typeof(Web.UI.Conversations.AssistantChat).Assembly.Location), "Chats hear conversation changes through IAgentConversationEvents only.");
    }

    [TestMethod]
    public void NoPageOrComponentNamesTheConversationNotifier()
    {
        var offenders = UiSources.Files()
            .Where(file => File.ReadAllText(file).Contains(nameof(AgentConversationNotifier), StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .ToArray();

        Assert.IsEmpty(offenders, $"Chats hear conversation changes through IAgentConversationEvents only; found in: {string.Join(", ", offenders)}.");
    }

    // The Application assembly defines the notifier, so it has no reference to it; this assembly's probe names it.
    [TestMethod]
    public void TheCheckFindsTheNotifierWhereAComponentNamesIt() =>
        Assert.IsTrue(References(typeof(ChatNotifierProbe).Assembly.Location));

    private static bool References(string assemblyPath)
    {
        using var stream = File.OpenRead(assemblyPath);
        using var image = new PEReader(stream);
        var metadata = image.GetMetadataReader();
        return metadata.TypeReferences
            .Select(handle => metadata.GetTypeReference(handle))
            .Any(reference => $"{metadata.GetString(reference.Namespace)}.{metadata.GetString(reference.Name)}" == Publisher);
    }
}
