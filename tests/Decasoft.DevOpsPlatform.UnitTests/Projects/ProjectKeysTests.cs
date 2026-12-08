using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Web.UI.Projects;

namespace Decasoft.DevOpsPlatform.UnitTests.Projects;

[TestClass]
public sealed class ProjectKeysTests
{
    [TestMethod]
    [DataRow("Payments", "payments")]
    [DataRow("Payments Europe 2", "payments-europe-2")]
    [DataRow("  Billing -- API (v2)!  ", "billing-api-v2")]
    public void AnAsciiNameBecomesLowerCaseWordsJoinedByOneHyphen(string name, string key) =>
        Assert.AreEqual(key, ProjectKeys.FromName(name));

    [TestMethod]
    [DataRow("Ñandú", "nandu")]
    [DataRow("Gestión de Pagos", "gestion-de-pagos")]
    [DataRow("Çà et là", "ca-et-la")]
    public void AccentsAreDroppedFromTheirLetters(string name, string key) =>
        Assert.AreEqual(key, ProjectKeys.FromName(name));

    [TestMethod]
    [DataRow("Платежи")]
    [DataRow("支付")]
    [DataRow("A")]
    [DataRow("é")]
    [DataRow("Платежи 7")]
    [DataRow("")]
    [DataRow("   ")]
    public void ANameThatLeavesFewerThanTwoCharactersLeavesTheKeyEmpty(string name) =>
        Assert.AreEqual(string.Empty, ProjectKeys.FromName(name));

    [TestMethod]
    public void ALongNameIsCutToTheKeysMaximumLength()
    {
        var key = ProjectKeys.FromName("Platform for the invoicing of every European payment");

        Assert.AreEqual("platform-for-the-invoicing-of-ev", key);
        Assert.AreEqual(Project.KeyMaxLength, key.Length);
    }

    [TestMethod]
    public void AHyphenLeftAtTheEndByTheCutIsDropped()
    {
        // The 33rd character is a letter and the 32nd the hyphen before it.
        var key = ProjectKeys.FromName("abcdefghijklmnopqrstuvwxyz01234 extra");

        Assert.AreEqual("abcdefghijklmnopqrstuvwxyz01234", key);
    }

    [TestMethod]
    public void AnUnpairedSurrogateIsTreatedAsAnyOtherCharacterOutsideTheKey() =>
        Assert.AreEqual("pay-ments", ProjectKeys.FromName("Pay\uD800ments"));

    [TestMethod]
    [DataRow("Payments")]
    [DataRow("Ñandú")]
    [DataRow("Platform for the invoicing of every European payment")]
    [DataRow("abcdefghijklmnopqrstuvwxyz01234 extra")]
    [DataRow("--x--y--")]
    public void EveryKeyMadeFromANameIsOneTheProjectAccepts(string name)
    {
        var key = ProjectKeys.FromName(name);

        var project = Project.Create(Guid.Parse("00000000-0000-0000-0000-0000000000c1"), key, name);

        Assert.AreEqual(key, project.Key);
    }
}
