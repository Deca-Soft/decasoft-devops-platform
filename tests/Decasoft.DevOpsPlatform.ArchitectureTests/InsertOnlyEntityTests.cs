using System.Reflection;
using Decasoft.DevOpsPlatform.Domain.Conversations;

namespace Decasoft.DevOpsPlatform.ArchitectureTests;

/// <summary>
/// The insert-only tables of docs/23 §6 have no update or delete path in code: an entity with no method that changes it and
/// no setter outside itself can only be inserted. The runtime role's DENY holds the same line in the database.
/// </summary>
[TestClass]
public sealed class InsertOnlyEntityTests
{
    private static readonly Type[] InsertOnly = [typeof(ConversationMessage), typeof(AgentToolCallStart), typeof(AgentToolCallResult), typeof(AgentModelCall)];

    [TestMethod]
    public void AnInsertOnlyEntityHasNoMethodOrSetterThatChangesIt()
    {
        var offenders = InsertOnly.SelectMany(Mutators).ToArray();

        Assert.IsEmpty(offenders, $"Insert-only entities are written once: {string.Join(", ", offenders)}.");
    }

    [TestMethod]
    public void TheCheckFindsAMethodAndASetter() =>
        Assert.AreEqual("Changeable.Rename,Changeable.Name", string.Join(',', Mutators(typeof(Changeable))));

    private static IEnumerable<string> Mutators(Type type)
    {
        const BindingFlags Visible = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        var methods = type.GetMethods(Visible)
            .Where(m => !m.IsPrivate && !m.IsSpecialName)
            .Select(m => $"{type.Name}.{m.Name}");
        var setters = type.GetProperties(Visible)
            .Where(p => p.SetMethod is { IsPrivate: false })
            .Select(p => $"{type.Name}.{p.Name}");
        return methods.Concat(setters);
    }

    private sealed class Changeable
    {
        public string Name { get; set; } = string.Empty;

        public void Rename(string name) => Name = name;
    }
}
