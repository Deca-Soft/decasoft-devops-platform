using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Web.UI.Projects;

namespace Decasoft.DevOpsPlatform.UnitTests.Projects;

[TestClass]
public sealed class ProjectsDialogFormTests
{
    [TestMethod]
    public void EveryBlankOrMalformedFieldIsMarkedAtOnce()
    {
        var form = Environment(name: " ", subscription: "not-a-guid", group: "rg-test");

        var valid = form.Validate();

        Assert.IsFalse(valid);
        Assert.AreEqual(
            $"{ProjectsViewModelMapper.EnvironmentNameInvalid}|{ProjectsViewModelMapper.SubscriptionInvalid}|",
            string.Join('|', form.Fields.Select(f => f.Error)));
    }

    [TestMethod]
    public void AFormFilledInIsValidAndItsValuesAreTrimmed()
    {
        var form = Environment(name: " Production ", subscription: "00000000-0000-0000-0000-0000000000a1", group: " rg-test ");

        Assert.IsTrue(form.Validate());
        Assert.AreEqual("Production|rg-test", $"{form.Value(ProjectField.Name)}|{form.Value(ProjectField.ResourceGroup)}");
    }

    [TestMethod]
    public void ARefusalAboutAFieldKeepsTheDialogOpenWithTheMessageUnderThatField()
    {
        var form = Environment(name: "Production", subscription: "00000000-0000-0000-0000-0000000000a1", group: "rg-test");

        var closes = form.Apply(DialogOutcome.Refused(ProjectField.ResourceGroup, "That resource group already belongs to an environment."));

        Assert.IsFalse(closes);
        Assert.AreEqual("That resource group already belongs to an environment.", form.Fields.Single(f => f.Name == ProjectField.ResourceGroup).Error);
        Assert.IsNull(form.Error);
    }

    [TestMethod]
    public void ARefusalAboutTheWholeChangeIsShownAboveTheFields()
    {
        var form = Environment(name: "Production", subscription: "00000000-0000-0000-0000-0000000000a1", group: "rg-test");

        var closes = form.Apply(DialogOutcome.Refused(field: null, "The change couldn't be saved. Try again in a moment."));

        Assert.IsFalse(closes);
        Assert.AreEqual("The change couldn't be saved. Try again in a moment.", form.Error);
        Assert.IsTrue(form.Fields.All(f => f.Error is null));
    }

    [TestMethod]
    public void ASavedChangeClosesTheDialog() =>
        Assert.IsTrue(Environment("Production", "00000000-0000-0000-0000-0000000000a1", "rg-test").Apply(DialogOutcome.Closed));

    [TestMethod]
    [DataRow(ProjectErrorCodes.KeyInvalid, ProjectField.Key)]
    [DataRow(ProjectErrorCodes.NameInvalid, ProjectField.Name)]
    [DataRow(ProjectErrorCodes.EnvironmentNameInvalid, ProjectField.Name)]
    [DataRow(ProjectErrorCodes.SubscriptionInvalid, ProjectField.Subscription)]
    [DataRow("scope.resource_group_invalid", ProjectField.ResourceGroup)]
    [DataRow(ProjectErrorCodes.MemberInvalid, ProjectField.ObjectId)]
    [DataRow(ProjectErrorCodes.VersionConflict, null)]
    [DataRow(PersistenceErrorCodes.DuplicateKey, null)]
    public void EachValidationRefusalBelongsToItsField(string code, string? field) =>
        Assert.AreEqual(field, ProjectsViewModelMapper.FieldOf(code));

    [TestMethod]
    [DataRow("billing", "billing", null)]
    [DataRow("billing", "Billing", null)]
    [DataRow("payments-eu", "Payments Europe", "Key: payments-eu")]
    public void TheKeyIsShownOnlyWhenItSaysMoreThanTheName(string key, string name, string? caption) =>
        Assert.AreEqual(caption, new ProjectViewModel(1, 0, key, name, [], []).KeyCaption);

    private static DialogForm Environment(string? name, string? subscription, string? group) => new()
    {
        Title = "Add an environment to billing",
        Fields =
        [
            new DialogField(ProjectField.Name, "Environment name", 64, ProjectsViewModelMapper.EnvironmentNameInvalid) { Value = name },
            new DialogField(ProjectField.Subscription, "Subscription ID", 36, ProjectsViewModelMapper.SubscriptionInvalid) { Value = subscription, IsGuid = true },
            new DialogField(ProjectField.ResourceGroup, "Resource group", 90, ProjectsViewModelMapper.ResourceGroupInvalid) { Value = group },
        ],
        SaveAsync = _ => Task.FromResult(DialogOutcome.Closed),
    };
}
