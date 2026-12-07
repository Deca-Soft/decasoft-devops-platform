using Decasoft.DevOpsPlatform.Web.UI;

namespace Decasoft.DevOpsPlatform.UnitTests.Shell;

[TestClass]
public sealed class PersonaInitialsTests
{
    [TestMethod]
    [DataRow("Local Admin", "LA")]
    [DataRow("sebastián rojo", "SR")]
    [DataRow("Martina Ríos Pérez", "MP")]
    [DataRow("Cher", "C")]
    [DataRow("  Local   Admin  ", "LA")]
    public void TheInitialsAreTheFirstAndLastWordsFirstLetters(string name, string initials)
    {
        Assert.AreEqual(initials, PersonaInitials.Of(name));
    }

    [TestMethod]
    public void AnEmojiStaysWholeInsteadOfBecomingHalfASurrogatePair()
    {
        var initials = PersonaInitials.Of("\U0001F600 Smith");

        Assert.AreEqual("\U0001F600S", initials);
    }

    [TestMethod]
    public void AnAccentWrittenAsTwoCodePointsKeepsItsMark()
    {
        var initials = PersonaInitials.Of("E\u0301mile Zola");

        Assert.AreEqual("E\u0301Z", initials);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("   ")]
    public void NoNameGivesAQuestionMark(string? name)
    {
        Assert.AreEqual("?", PersonaInitials.Of(name));
    }
}
