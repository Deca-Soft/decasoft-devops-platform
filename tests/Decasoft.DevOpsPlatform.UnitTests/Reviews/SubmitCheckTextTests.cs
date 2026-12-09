using Decasoft.DevOpsPlatform.Application.Reviews;

namespace Decasoft.DevOpsPlatform.UnitTests.Reviews;

// The tokenizer and token-bounded matching of the submit check (docs/23 §4.4).
[TestClass]
public sealed class SubmitCheckTextTests
{
    [TestMethod]
    [DataRow("10.0.0.0", "10.0.0.0/24")]
    [DataRow("10.0.0.0", "allow 10.0.0.0")]
    [DataRow("billing-api", "rg-billing-api-prod")]
    [DataRow("billing-api", "I need billing-api.")]
    [DataRow("asp-billing-test", "on the plan \"asp-billing-test\"")]
    [DataRow("billing-api", "BILLING-API please")]
    [DataRow("billing", "rg_billing:prod")]
    public void AValueBoundedBySeparatorsOrTheEndsAppearsInTheText(string value, string text) =>
        Assert.IsTrue(SubmitCheckText.AppearsIn(value, text), $"'{value}' should appear in '{text}'.");

    [TestMethod]
    [DataRow("bill", "rg-billing-api-prod")]
    [DataRow("bill", "billing-api")]
    [DataRow("10.0.0.0", "110.0.0.0")]
    [DataRow("billing-api", "billing-apiv2")]
    [DataRow("billing-api", "mybilling-api")]
    public void AValueGluedToALetterOrDigitDoesNotAppear(string value, string text) =>
        Assert.IsFalse(SubmitCheckText.AppearsIn(value, text), $"'{value}' should not appear in '{text}'.");

    [TestMethod]
    public void NormalizationFoldsCaseWidthAndDropsFormatCharacters()
    {
        Assert.IsTrue(SubmitCheckText.AppearsIn("billing-api", "ｂｉｌｌｉｎｇ-api"), "Full-width letters fold under NFKC.");
        Assert.IsTrue(SubmitCheckText.AppearsIn("billing-api", "bill\u200Bing-api"), "A zero-width space is removed before matching.");
        Assert.IsTrue(SubmitCheckText.AppearsIn("Billing-API", "billing-api"), "Case folds on both sides.");
    }

    [TestMethod]
    [DataRow("abc", false)]
    [DataRow("1234", false)]
    [DataRow("12.5", false)]
    [DataRow("true", false)]
    [DataRow("False", false)]
    [DataRow("abcd", true)]
    [DataRow("10.0.0.0", true)]
    [DataRow("10.0.0.0/24", true)]
    public void ShortValuesNumbersAndBooleansAreNotMatchable(string value, bool matchable) =>
        Assert.AreEqual(matchable, SubmitCheckText.IsMatchable(value), value);
}
