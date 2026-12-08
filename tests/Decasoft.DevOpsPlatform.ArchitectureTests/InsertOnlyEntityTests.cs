using System.Reflection;

namespace Decasoft.DevOpsPlatform.ArchitectureTests;

// The runtime role's DENY holds the same line in the database; AgentConversationStorageTests ties the two lists.
[TestClass]
public sealed class InsertOnlyEntityTests
{
    [TestMethod]
    public void AnInsertOnlyEntityHasNoMethodOrSetterThatChangesIt()
    {
        var offenders = InsertOnlyEntities.Types.SelectMany(Mutators).ToArray();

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
