using Decasoft.DevOpsPlatform.Application.Projects;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Web.UI.Projects;

namespace Decasoft.DevOpsPlatform.UnitTests.Projects;

[TestClass]
public sealed class ProjectsDialogFormTests
{
    private static readonly Guid Development = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid Production = Guid.Parse("00000000-0000-0000-0000-0000000000a2");

    private static readonly AzureScopesDto Scopes = new(
        [new SubscriptionDto(Development, "Decasoft Development"), new SubscriptionDto(Production, "Decasoft Production")],
        [
            new ResourceGroupDto(Production, "rg-app-prod"),
            new ResourceGroupDto(Development, "rg-billing"),
            new ResourceGroupDto(Development, "rg-sandbox"),
            new ResourceGroupDto(Production, "rg-sandbox"),
            new ResourceGroupDto(Development, "rg-test"),
        ],
        MoreThanListed: false);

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

    [TestMethod]
    public void TheKeyFollowsTheNameAsItIsTyped()
    {
        var form = NewProject();

        form.Change(form.Field(ProjectField.Name), "Ñandú Pagos");
        var first = form.Value(ProjectField.Key);
        form.Change(form.Field(ProjectField.Name), "Ñandú Pagos Europa");

        Assert.AreEqual("nandu-pagos", first);
        Assert.AreEqual("nandu-pagos-europa", form.Value(ProjectField.Key));
    }

    [TestMethod]
    public void OnceTheAdminEditsTheKeyTheNameNoLongerChangesIt()
    {
        var form = NewProject();
        form.Change(form.Field(ProjectField.Name), "Payments");

        form.Change(form.Field(ProjectField.Key), "pay");
        form.Change(form.Field(ProjectField.Name), "Payments Europe");

        Assert.AreEqual("pay", form.Value(ProjectField.Key));
    }

    [TestMethod]
    public void ANameWithNoLatinLettersEmptiesTheKeyItHadFilledIn()
    {
        var form = NewProject();
        form.Change(form.Field(ProjectField.Name), "Payments");

        form.Change(form.Field(ProjectField.Name), "Платежи");

        Assert.AreEqual(string.Empty, form.Value(ProjectField.Key));
    }

    [TestMethod]
    public void TheKeyShowsItsHintUntilAnErrorTakesItsPlaceAndAgainOnceFixed()
    {
        var form = NewProject();
        var key = form.Field(ProjectField.Key);
        var hint = key.Message;

        form.Change(form.Field(ProjectField.Name), "Платежи");
        form.Validate();
        var error = key.Message;
        form.Change(key, "payments");
        form.Validate();

        Assert.AreEqual("A short id used in URLs and scripts. It can't be changed later.", hint);
        Assert.AreEqual(ProjectsViewModelMapper.KeyInvalid, error);
        Assert.AreEqual(hint, key.Message);
    }

    [TestMethod]
    public void ADuplicateKeyRefusedAtSaveReplacesTheHintUnderTheKey()
    {
        var form = NewProject();
        form.Change(form.Field(ProjectField.Name), "Payments");

        form.Apply(DialogOutcome.Refused(ProjectField.Key, "A project with this key already exists."));

        Assert.AreEqual("A project with this key already exists.", form.Field(ProjectField.Key).Message);
    }

    [TestMethod]
    public void PickingASubscriptionNarrowsTheGroupsToThatSubscription()
    {
        var form = ScopedEnvironment();
        var subscription = form.Field(ProjectField.Subscription);
        var group = form.Field(ProjectField.ResourceGroup);

        form.OpenChoices(subscription);
        form.Pick(subscription, subscription.Choices!.Shown.Single(o => o.Name == "Decasoft Production"));
        form.OpenChoices(group);

        Assert.AreEqual(Production.ToString("D"), form.Value(ProjectField.Subscription));
        Assert.AreEqual("rg-app-prod|rg-sandbox", string.Join('|', group.Choices!.Shown.Select(o => o.Name)));
        Assert.IsTrue(group.Choices.Shown.All(o => o.Parent == Production.ToString("D")));
    }

    [TestMethod]
    public void EachSubscriptionIsOfferedByNameWithItsId()
    {
        var form = ScopedEnvironment();
        var subscription = form.Field(ProjectField.Subscription);

        form.OpenChoices(subscription);

        Assert.AreEqual(
            $"Decasoft Development|{Development:D}|{Development:D};Decasoft Production|{Production:D}|{Production:D}",
            string.Join(';', subscription.Choices!.Shown.Select(o => $"{o.Name}|{o.Detail}|{o.Value}")));
    }

    [TestMethod]
    public void ASubscriptionTypedInAnyCaseNarrowsTheGroupsToo()
    {
        var form = ScopedEnvironment();
        var group = form.Field(ProjectField.ResourceGroup);

        form.Type(form.Field(ProjectField.Subscription), Development.ToString("D").ToUpperInvariant());
        form.OpenChoices(group);

        Assert.AreEqual("rg-billing|rg-sandbox|rg-test", string.Join('|', group.Choices!.Shown.Select(o => o.Name)));
    }

    [TestMethod]
    public void WithNoSubscriptionEveryGroupIsOfferedAndPickingOneFillsInItsSubscription()
    {
        var form = ScopedEnvironment();
        var group = form.Field(ProjectField.ResourceGroup);

        form.OpenChoices(group);
        var shown = group.Choices!.Shown.Select(o => $"{o.Name} ({o.Detail})").ToList();
        form.Pick(group, group.Choices.Shown.Single(o => o.Name == "rg-app-prod"));

        Assert.AreEqual(
            "rg-app-prod (Decasoft Production)|rg-billing (Decasoft Development)|rg-sandbox (Decasoft Development)|rg-sandbox (Decasoft Production)|rg-test (Decasoft Development)",
            string.Join('|', shown));
        Assert.AreEqual("rg-app-prod", form.Value(ProjectField.ResourceGroup));
        Assert.AreEqual(Production.ToString("D"), form.Value(ProjectField.Subscription));
        Assert.IsFalse(group.Choices.IsOpen);
    }

    [TestMethod]
    public void TypingNarrowsTheListAndAValueNotListedIsKeptAsTyped()
    {
        var form = ScopedEnvironment();
        var group = form.Field(ProjectField.ResourceGroup);

        form.Type(group, "SAND");
        var narrowed = group.Choices!.Shown.Count;
        form.Type(group, "rg-somewhere-else");

        Assert.AreEqual(2, narrowed);
        Assert.IsTrue(group.Choices.IsOpen);
        Assert.IsEmpty(group.Choices.Shown);
        Assert.AreEqual("rg-somewhere-else", form.Value(ProjectField.ResourceGroup));
    }

    [TestMethod]
    public void TheArrowKeysMoveThroughTheListAndEnterPicksTheOptionMovedTo()
    {
        var form = ScopedEnvironment();
        var subscription = form.Field(ProjectField.Subscription);

        form.OpenChoices(subscription);
        subscription.Choices!.MoveNext();
        subscription.Choices.MoveNext();
        subscription.Choices.MoveNext();
        form.PickActive(subscription);

        Assert.AreEqual(Development.ToString("D"), form.Value(ProjectField.Subscription), "Down past the last option wraps to the first.");
    }

    [TestMethod]
    public void AListLongerThanTheDialogShowsIsCutAndSaysSo()
    {
        var groups = Enumerable.Range(0, FieldChoices.MaxShown + 5).Select(i => new ResourceGroupDto(Development, $"rg-{i:D3}")).ToList();
        var form = ScopedEnvironment(new AzureScopesDto([new SubscriptionDto(Development, "Decasoft Development")], groups, MoreThanListed: false));
        var group = form.Field(ProjectField.ResourceGroup);

        form.OpenChoices(group);

        Assert.HasCount(FieldChoices.MaxShown, group.Choices!.Shown);
        Assert.IsTrue(group.Choices.IsCapped);
    }

    [TestMethod]
    public void WhenTheListsCannotBeReadEachFieldFallsBackToTypingAndTheDialogSaysWhy()
    {
        var form = EnvironmentForm(name: null, subscriptionId: null, resourceGroup: null);

        form.OfferScopes(scopes: null);
        form.OpenChoices(form.Field(ProjectField.Subscription));

        Assert.AreEqual(ChoicesState.Unavailable, form.Field(ProjectField.Subscription).Choices!.State);
        Assert.AreEqual(ChoicesState.Unavailable, form.Field(ProjectField.ResourceGroup).Choices!.State);
        Assert.AreEqual(ProjectsViewModelMapper.ScopesUnavailable, form.ChoicesWarning);
        Assert.IsFalse(form.Field(ProjectField.Subscription).Choices!.IsOpen, "There is no list to open.");
    }

    [TestMethod]
    public void WhenTheIdentityCanReadNoSubscriptionEachFieldFallsBackToTypingAndTheDialogSaysWhy()
    {
        var form = ScopedEnvironment(new AzureScopesDto([], [], MoreThanListed: false));

        Assert.AreEqual(ChoicesState.Unavailable, form.Field(ProjectField.Subscription).Choices!.State);
        Assert.AreEqual(ChoicesState.Unavailable, form.Field(ProjectField.ResourceGroup).Choices!.State);
        Assert.AreEqual(ProjectsViewModelMapper.ScopesEmpty, form.ChoicesWarning);
    }

    [TestMethod]
    public void WhenTheIdentityCanReadNoGroupOnlyTheGroupFallsBackToTyping()
    {
        var form = ScopedEnvironment(new AzureScopesDto([new SubscriptionDto(Development, "Decasoft Development")], [], MoreThanListed: false));

        Assert.AreEqual(ChoicesState.Ready, form.Field(ProjectField.Subscription).Choices!.State);
        Assert.AreEqual(ChoicesState.Unavailable, form.Field(ProjectField.ResourceGroup).Choices!.State);
        Assert.AreEqual(ProjectsViewModelMapper.GroupsEmpty, form.ChoicesWarning);
    }

    [TestMethod]
    public void ListsAzureCutShortSayThatMoreExistAndThatTypingStillWorks()
    {
        var form = ScopedEnvironment(Scopes with { MoreThanListed = true });

        Assert.AreEqual(ProjectsViewModelMapper.ScopesCapped, form.ChoicesInfo);
        Assert.IsNull(form.ChoicesWarning);
    }

    [TestMethod]
    public void AnEnvironmentsCurrentGroupThatIsNotListedStaysAsTypedWithANote()
    {
        var form = EnvironmentForm("Production", Development.ToString("D"), "rg-gone");

        form.OfferScopes(Scopes);

        Assert.AreEqual("rg-gone", form.Value(ProjectField.ResourceGroup));
        Assert.AreEqual("Not in the list the platform can read", form.Field(ProjectField.ResourceGroup).Note);
        Assert.IsNull(form.Field(ProjectField.Subscription).Note, "The subscription is listed.");
    }

    [TestMethod]
    public void AnEnvironmentsCurrentSubscriptionThatIsNotListedGetsTheNoteAndSoDoesItsGroup()
    {
        var unlisted = Guid.Parse("00000000-0000-0000-0000-0000000000f9");
        var form = EnvironmentForm("Production", unlisted.ToString("D"), "rg-test");

        form.OfferScopes(Scopes);

        Assert.AreEqual(ProjectsViewModelMapper.NotListed, form.Field(ProjectField.Subscription).Note);
        Assert.AreEqual(ProjectsViewModelMapper.NotListed, form.Field(ProjectField.ResourceGroup).Note, "rg-test is listed, but under another subscription.");
    }

    [TestMethod]
    public void AListedCurrentValueHasNoNoteAndTheNoteGoesOnceTheValueChanges()
    {
        var listed = EnvironmentForm("Production", Development.ToString("D"), "RG-TEST");
        var unlisted = EnvironmentForm("Production", Development.ToString("D"), "rg-gone");
        listed.OfferScopes(Scopes);
        unlisted.OfferScopes(Scopes);

        unlisted.Type(unlisted.Field(ProjectField.ResourceGroup), "rg-gone2");

        Assert.IsNull(listed.Field(ProjectField.ResourceGroup).Note, "Azure compares group names without case.");
        Assert.IsNull(unlisted.Field(ProjectField.ResourceGroup).Note, "The note is about the value the environment had.");
    }

    [TestMethod]
    public void TheEnvironmentPlaceholdersAreDevExamples()
    {
        var form = EnvironmentForm(name: null, subscriptionId: null, resourceGroup: null);

        Assert.AreEqual("dev|rg-app-dev", $"{form.Field(ProjectField.Name).Placeholder}|{form.Field(ProjectField.ResourceGroup).Placeholder}");
    }

    private static DialogForm ScopedEnvironment(AzureScopesDto? scopes = null)
    {
        var form = EnvironmentForm(name: null, subscriptionId: null, resourceGroup: null);
        form.OfferScopes(scopes ?? Scopes);
        return form;
    }

    private static DialogForm EnvironmentForm(string? name, string? subscriptionId, string? resourceGroup) => new()
    {
        Title = "Add an environment to billing",
        Fields = ProjectsViewModelMapper.EnvironmentFields(name, subscriptionId, resourceGroup),
        SaveAsync = _ => Task.FromResult(DialogOutcome.Closed),
    };

    private static DialogForm NewProject() => new()
    {
        Title = "New project",
        Fields = ProjectsViewModelMapper.NewProjectFields(),
        SaveAsync = _ => Task.FromResult(DialogOutcome.Closed),
    };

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
