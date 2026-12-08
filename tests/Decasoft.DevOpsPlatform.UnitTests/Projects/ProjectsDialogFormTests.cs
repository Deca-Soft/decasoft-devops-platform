using Decasoft.DevOpsPlatform.Application.Azure;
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
    public void AnEnvironmentKeptForItsChangeRequestsSaysWhy()
    {
        var refused = new DomainException(ProjectErrorCodes.EnvironmentHasChangeRequests, DomainErrorKind.Rule, "Refused.");

        var message = ProjectsViewModelMapper.Describe(refused, duplicate: "Duplicate.");

        Assert.AreEqual("This environment has change requests, which are kept for the record, so it can't be removed.", message);
        Assert.IsNull(ProjectsViewModelMapper.FieldOf(refused.Code));
    }

    [TestMethod]
    public void AnEnvironmentHeldByOpenChangeRequestsSaysWhatItKeeps()
    {
        var refused = new DomainException(ProjectErrorCodes.EnvironmentHasOpenChangeRequests, DomainErrorKind.Rule, "Refused.");

        var message = ProjectsViewModelMapper.Describe(refused, duplicate: "Duplicate.");

        Assert.AreEqual(
            "This environment has open change requests, so until they are closed it can't start or stop being production, or move to another subscription or resource group. Nothing was saved.",
            message);
        Assert.IsNull(ProjectsViewModelMapper.FieldOf(refused.Code), "The refusal is about the change as a whole, not one field.");
    }

    [TestMethod]
    public void ANewEnvironmentStartsAsProductionWithTheBoxLocked()
    {
        var choice = EnvironmentKindChoice.ForNew();

        Assert.AreEqual($"{EnvironmentKind.Prod}|True|True", $"{choice.Kind}|{choice.IsProduction}|{choice.ProductionLocked}");
    }

    [TestMethod]
    public void ChoosingAKindResetsTheProductionBoxToThatKindsDefault()
    {
        var choice = new EnvironmentKindChoice(EnvironmentKind.Test, isProduction: true);

        choice.Choose(nameof(EnvironmentKind.Dev));
        var dev = $"{choice.Kind}|{choice.IsProduction}|{choice.ProductionLocked}";
        choice.Choose(nameof(EnvironmentKind.Prod));
        var prod = $"{choice.Kind}|{choice.IsProduction}|{choice.ProductionLocked}";

        Assert.AreEqual($"{EnvironmentKind.Dev}|False|False", dev);
        Assert.AreEqual($"{EnvironmentKind.Prod}|True|True", prod);
    }

    [TestMethod]
    public void AnAdminMayMarkAnotherKindAsProductionButNeverClearAProdOne()
    {
        var test = new EnvironmentKindChoice(EnvironmentKind.Test, isProduction: false);
        var prod = new EnvironmentKindChoice(EnvironmentKind.Prod, isProduction: true);

        test.MarkProduction(true);
        prod.MarkProduction(false);

        Assert.AreEqual("True|True", $"{test.IsProduction}|{prod.IsProduction}");
    }

    [TestMethod]
    public void AnEditStartsFromTheEnvironmentsKindAndBox()
    {
        var choice = new EnvironmentKindChoice(EnvironmentKind.Other, isProduction: true);

        Assert.AreEqual($"{EnvironmentKind.Other}|True|False", $"{choice.Kind}|{choice.IsProduction}|{choice.ProductionLocked}");
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("prod")]
    [DataRow("0")]
    [DataRow("3")]
    [DataRow(null)]
    public void TextThatIsNotOneOfTheKindsLeavesTheChoiceAsItWas(string? text)
    {
        var choice = new EnvironmentKindChoice(EnvironmentKind.Test, isProduction: true);

        choice.Choose(text);

        Assert.AreEqual($"{EnvironmentKind.Test}|True", $"{choice.Kind}|{choice.IsProduction}");
    }

    [TestMethod]
    public void AKindRefusedByTheServiceSaysWhatToChooseAboveTheFields()
    {
        var refused = new DomainException(ProjectErrorCodes.EnvironmentKindInvalid, DomainErrorKind.Validation, "Refused.");

        Assert.AreEqual(ProjectsViewModelMapper.EnvironmentKindInvalid, ProjectsViewModelMapper.Describe(refused, duplicate: "Duplicate."));
        Assert.IsNull(ProjectsViewModelMapper.FieldOf(refused.Code));
    }

    [TestMethod]
    public void EachKindIsShownByItsName() =>
        Assert.AreEqual("Development, Test, Production, Other", string.Join(", ", EnvironmentKindChoice.Kinds.Select(EnvironmentKindChoice.Label)));

    [TestMethod]
    [DataRow("billing", "billing", null)]
    [DataRow("billing", "Billing", null)]
    [DataRow("payments-eu", "Payments Europe", "Key: payments-eu")]
    public void TheKeyIsShownOnlyWhenItSaysMoreThanTheName(string key, string name, string? caption) =>
        Assert.AreEqual(caption, new ProjectViewModel(1, 0, key, name, [], []).KeyCaption);

    [TestMethod]
    public void AKeyLeftEmptyIsTheKeyTheNameMakesAndNothingIsWrittenInItsBox()
    {
        var form = NewProject();
        var key = form.Field(ProjectField.Key);

        form.Change(form.Field(ProjectField.Name), "Ñandú Pagos");
        var first = form.Value(ProjectField.Key);
        form.Change(form.Field(ProjectField.Name), "Ñandú Pagos Europa");

        Assert.AreEqual("nandu-pagos", first);
        Assert.AreEqual("nandu-pagos-europa", form.Value(ProjectField.Key));
        Assert.IsNull(key.Value, "The box holds only what the person typed.");
    }

    [TestMethod]
    public void TypingTheNameNeverDrawsTheKeysBoxAnew()
    {
        var form = NewProject();
        var name = form.Field(ProjectField.Name);
        var key = form.Field(ProjectField.Key);

        form.Change(name, "Pagos");
        form.Change(name, "Pagos Europa");

        Assert.AreEqual(0, key.Drawn);
    }

    [TestMethod]
    public void TheKeysPlaceholderIsTheKeyTheNameMakesOrTheNamesExampleMadeIntoOne()
    {
        var form = NewProject();
        var key = form.Field(ProjectField.Key);
        var blank = form.PlaceholderOf(key);

        form.Change(form.Field(ProjectField.Name), "Ñandú Pagos");

        Assert.AreEqual("payments", blank);
        Assert.AreEqual("nandu-pagos", form.PlaceholderOf(key));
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
    [DataRow("")]
    [DataRow("  ")]
    [DataRow(null)]
    public void AKeyClearedIsTheKeyTheNameMakesAgain(string? cleared)
    {
        var form = NewProject();
        form.Change(form.Field(ProjectField.Name), "Pagos");
        form.Change(form.Field(ProjectField.Key), "core");

        form.Change(form.Field(ProjectField.Key), cleared);

        Assert.AreEqual("pagos", form.Value(ProjectField.Key));
    }

    [TestMethod]
    public void ANameWithNoLatinLettersMakesNoKeyAndNoPlaceholder()
    {
        var form = NewProject();
        form.Change(form.Field(ProjectField.Name), "Payments");

        form.Change(form.Field(ProjectField.Name), "Платежи");

        Assert.AreEqual(string.Empty, form.Value(ProjectField.Key));
        Assert.IsNull(form.PlaceholderOf(form.Field(ProjectField.Key)), "A placeholder would show a key that is not the one saved.");
    }

    [TestMethod]
    public void AnEmptyKeyWithANameThatMakesOneIsValid()
    {
        var form = NewProject();
        form.Change(form.Field(ProjectField.Name), "Pagos");

        Assert.IsTrue(form.Validate());
        Assert.IsNull(form.Field(ProjectField.Key).Value);
    }

    [TestMethod]
    [DataRow("Платежи")]
    [DataRow("Ø Æ ß Ł")]
    public void AnEmptyKeyWithANameThatMakesNoKeyIsAnErrorOnTheKeyThatSaysWhy(string name)
    {
        var form = NewProject();
        form.Change(form.Field(ProjectField.Name), name);

        var valid = form.Validate();

        Assert.IsFalse(valid);
        Assert.AreEqual(
            "The name has too few letters a to z or digits to make a key from (é counts as e). Type a key yourself: 2 to 32 characters of lower-case a to z, 0 to 9 or hyphens, with a letter or digit at each end.",
            form.Field(ProjectField.Key).Error);
        Assert.IsNull(form.Field(ProjectField.Name).Error, "The name itself is a valid one.");
    }

    [TestMethod]
    public void WithBothBoxesEmptyOnlyTheNameIsMarkedBecauseTheKeyComesFromIt()
    {
        var form = NewProject();

        var valid = form.Validate();

        Assert.IsFalse(valid);
        Assert.AreEqual($"{ProjectsViewModelMapper.NameInvalid}|", $"{form.Field(ProjectField.Name).Error}|{form.Field(ProjectField.Key).Error}");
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

        Assert.AreEqual("A short id used in URLs and scripts. Leave it empty to use the one made from the name. It can't be changed later.", hint);
        Assert.AreEqual(ProjectsViewModelMapper.KeyNotFromName, error);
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
    public void PickingAGroupDrawsItsBoxAndTheSubscriptionItFillsAnewAndTypingInTheNewBoxDrawsNothing()
    {
        var form = ScopedEnvironment();
        var subscription = form.Field(ProjectField.Subscription);
        var group = form.Field(ProjectField.ResourceGroup);

        form.OpenChoices(group);
        form.Pick(group, group.Choices!.Shown.Single(o => o.Name == "rg-app-prod"));
        var picked = $"{subscription.Drawn}|{group.Drawn}";
        form.Type(group, group.Drawn, "rg-app-prod-2");

        Assert.AreEqual("1|1", picked);
        Assert.AreEqual("1|1", $"{subscription.Drawn}|{group.Drawn}");
        Assert.AreEqual("rg-app-prod-2", form.Value(ProjectField.ResourceGroup));
    }

    [TestMethod]
    public void PickingAGroupUnderTheSubscriptionAlreadyTypedLeavesThatBoxAsItIs()
    {
        var form = ScopedEnvironment();
        var subscription = form.Field(ProjectField.Subscription);
        var group = form.Field(ProjectField.ResourceGroup);
        form.Type(subscription, subscription.Drawn, Production.ToString("D"));

        form.OpenChoices(group);
        form.Pick(group, group.Choices!.Shown.Single(o => o.Name == "rg-app-prod"));

        Assert.AreEqual("0|1", $"{subscription.Drawn}|{group.Drawn}");
    }

    [TestMethod]
    public void TextTypedInABoxAlreadyDrawnAnewIsKeptAndDrawnInAnotherBox()
    {
        var form = ScopedEnvironment();
        var group = form.Field(ProjectField.ResourceGroup);
        form.Type(group, group.Drawn, "rg-app");
        var typedIn = group.Drawn;
        form.OpenChoices(group);
        form.Pick(group, group.Choices!.Shown.Single(o => o.Name == "rg-app-prod"));

        form.Type(group, typedIn, "rg-ap");

        Assert.AreEqual("rg-ap|2", $"{form.Value(ProjectField.ResourceGroup)}|{group.Drawn}");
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

    [TestMethod]
    public void WhenTheNameMakesAnotherKeyTheOldKeysErrorGoes()
    {
        var form = NewProject();
        var key = form.Field(ProjectField.Key);
        form.Change(form.Field(ProjectField.Name), "Payments");
        form.Apply(DialogOutcome.Refused(ProjectField.Key, "A project with this key already exists."));

        form.Change(form.Field(ProjectField.Name), "Payments Europe");

        Assert.AreEqual("payments-europe", form.Value(ProjectField.Key));
        Assert.IsNull(key.Error);
        Assert.AreEqual(ProjectKeys.Hint, key.Message);
    }

    [TestMethod]
    public void ANameEditKeepsTheErrorOfAKeyTheAdminTyped()
    {
        var form = NewProject();
        form.Change(form.Field(ProjectField.Name), "Payments");
        form.Change(form.Field(ProjectField.Key), "payments");
        form.Apply(DialogOutcome.Refused(ProjectField.Key, "A project with this key already exists."));

        form.Change(form.Field(ProjectField.Name), "Payments Europe");

        Assert.AreEqual("A project with this key already exists.", form.Field(ProjectField.Key).Error, "The key saved is still the one refused.");
    }

    [TestMethod]
    public void ANameEditThatMakesTheSameKeyKeepsTheKeysError()
    {
        var form = NewProject();
        form.Change(form.Field(ProjectField.Name), "Payments");
        form.Apply(DialogOutcome.Refused(ProjectField.Key, "A project with this key already exists."));

        form.Change(form.Field(ProjectField.Name), "Payments!");

        Assert.AreEqual("A project with this key already exists.", form.Field(ProjectField.Key).Error, "The key is still the one refused.");
    }

    [TestMethod]
    public void GroupsUnderSubscriptionsThatShareANameShowTheSubscriptionIdBesideIt()
    {
        var twin = Guid.Parse("00000000-0000-0000-0000-0000000000a3");
        var form = ScopedEnvironment(new AzureScopesDto(
            [new SubscriptionDto(Development, "Azure subscription 1"), new SubscriptionDto(twin, "Azure subscription 1"), new SubscriptionDto(Production, "Decasoft Production")],
            [new ResourceGroupDto(Development, "rg-app"), new ResourceGroupDto(twin, "rg-app"), new ResourceGroupDto(Production, "rg-app-prod")],
            MoreThanListed: false));
        var group = form.Field(ProjectField.ResourceGroup);

        form.OpenChoices(group);

        Assert.AreEqual(
            $"rg-app (Azure subscription 1 · {Development:D})|rg-app (Azure subscription 1 · {twin:D})|rg-app-prod (Decasoft Production)",
            string.Join('|', group.Choices!.Shown.Select(o => $"{o.Name} ({o.Detail})")));
    }

    [TestMethod]
    public void GroupsReadWithoutTheirSubscriptionsAreOfferedUnderTheSubscriptionIds()
    {
        var form = ScopedEnvironment(new AzureScopesDto(
            [],
            [new ResourceGroupDto(Development, "rg-app-dev"), new ResourceGroupDto(Production, "rg-app-prod")],
            MoreThanListed: false));
        var subscription = form.Field(ProjectField.Subscription);
        var group = form.Field(ProjectField.ResourceGroup);

        form.OpenChoices(subscription);
        var subscriptions = string.Join('|', subscription.Choices!.Shown.Select(o => o.Name));
        form.OpenChoices(group);
        var groups = string.Join('|', group.Choices!.Shown.Select(o => $"{o.Name} ({o.Detail})"));
        form.Pick(group, group.Choices.Shown[1]);

        Assert.IsNull(form.ChoicesWarning, "Reader on the groups alone is enough to pick them.");
        Assert.AreEqual($"{Development:D}|{Production:D}", subscriptions);
        Assert.AreEqual($"rg-app-dev ({Development:D})|rg-app-prod ({Production:D})", groups);
        Assert.AreEqual(Production.ToString("D"), form.Value(ProjectField.Subscription));
    }

    [TestMethod]
    public void WhenTheCutLeavesNoGroupTheDialogSaysTheListsAreCutNotThatNoneCanBeRead()
    {
        var form = ScopedEnvironment(new AzureScopesDto([new SubscriptionDto(Development, "Decasoft Development")], [], MoreThanListed: true));

        Assert.AreEqual(ProjectsViewModelMapper.ScopesCapped, form.ChoicesInfo);
        Assert.IsNull(form.ChoicesWarning, "Groups may exist past the cut.");
        Assert.AreEqual(ChoicesState.Unavailable, form.Field(ProjectField.ResourceGroup).Choices!.State, "No group to pick; it is typed.");
    }

    [TestMethod]
    public void ACurrentValueMissingFromListsCutShortMayBePastTheCut()
    {
        var form = EnvironmentForm("Production", Development.ToString("D"), "rg-gone");

        form.OfferScopes(Scopes with { MoreThanListed = true });

        Assert.AreEqual(ProjectsViewModelMapper.NotListedCapped, form.Field(ProjectField.ResourceGroup).Note);
    }

    [TestMethod]
    public void AGroupNameThatDiffersOnlyInTheCaseOfANonAsciiLetterIsAnotherGroup()
    {
        var form = EnvironmentForm("Production", Development.ToString("D"), "rg-Ärzte");

        form.OfferScopes(Scopes with { ResourceGroups = [new ResourceGroupDto(Development, "rg-ärzte")] });

        Assert.AreEqual(ProjectsViewModelMapper.NotListed, form.Field(ProjectField.ResourceGroup).Note, "ResourceGroupNames folds ASCII letters only.");
    }

    [TestMethod]
    public void OpeningTheListAgainKeepsItNarrowedToWhatWasTyped()
    {
        var form = ScopedEnvironment();
        var group = form.Field(ProjectField.ResourceGroup);
        form.Type(group, "sand");
        group.Choices!.Close();

        form.OpenChoices(group);

        Assert.AreEqual("rg-sandbox|rg-sandbox", string.Join('|', group.Choices.Shown.Select(o => o.Name)));
    }

    [TestMethod]
    public async Task ClosingTheDialogWhileTheListsAreReadEndsTheReadAndLeavesTheFormAsItWas()
    {
        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var form = LoadingEnvironment(async (f, ct) =>
        {
            reading.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            f.OfferScopes(Scopes);
        });
        using var closing = new CancellationTokenSource();
        var load = form.ReadChoicesAsync(closing.Token);
        await reading.Task;

        await closing.CancelAsync();
        await load;

        Assert.AreEqual(ChoicesState.Loading, form.Field(ProjectField.Subscription).Choices!.State);
        Assert.IsNull(form.ChoicesWarning);
    }

    [TestMethod]
    public async Task ACancellationTheDialogDidNotAskForIsNotHidden()
    {
        using var other = new CancellationTokenSource();
        await other.CancelAsync();
        var form = LoadingEnvironment((_, _) => Task.FromCanceled(other.Token));
        using var closing = new CancellationTokenSource();

        await Assert.ThrowsAsync<OperationCanceledException>(() => form.ReadChoicesAsync(closing.Token));
    }

    [TestMethod]
    [DataRow(AzureScopeFailure.ErrorStatus, 403, "ErrorStatus 403")]
    [DataRow(AzureScopeFailure.NoAnswer, null, "NoAnswer")]
    [DataRow(AzureScopeFailure.Truncated, null, "Truncated")]
    [DataRow(AzureScopeFailure.UnreadableAnswer, null, "UnreadableAnswer")]
    public void AFailedReadOfTheListsIsLoggedWithItsKindAndStatus(AzureScopeFailure failure, int? status, string logged) =>
        Assert.AreEqual(logged, ProjectsViewModelMapper.ScopesFailureOf(new AzureScopeDirectoryException(failure, status)));

    [TestMethod]
    public void AFailureOutsideTheDirectoryIsLoggedAsNoKind() =>
        Assert.AreEqual("none", ProjectsViewModelMapper.ScopesFailureOf(new InvalidOperationException("Azure credential is not configured.")));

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

    private static DialogForm LoadingEnvironment(Func<DialogForm, CancellationToken, Task> load) => new()
    {
        Title = "Add an environment to billing",
        Fields = ProjectsViewModelMapper.EnvironmentFields(name: null, subscriptionId: null, resourceGroup: null),
        LoadChoicesAsync = load,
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
