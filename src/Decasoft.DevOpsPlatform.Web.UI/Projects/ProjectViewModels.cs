using System.Globalization;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Projects;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Projects;

namespace Decasoft.DevOpsPlatform.Web.UI.Projects;

/// <param name="SharedTitle">Null unless other projects map the same group.</param>
public sealed record EnvironmentViewModel(
    int EnvironmentId,
    int Version,
    string Name,
    string SubscriptionId,
    string ResourceGroup,
    EnvironmentKind Kind,
    bool IsProduction,
    bool Scanned,
    string? SharedTitle = null)
{
    public string KindLabel => IsProduction && Kind != EnvironmentKind.Prod ? $"{EnvironmentKindChoice.Label(Kind)}, treated as production" : EnvironmentKindChoice.Label(Kind);
}

/// <summary>
/// The kind and production box of the Add and Edit environment dialogs. Choosing a kind resets the box to that kind's
/// default; a Prod environment is always production, so it has no box to clear (docs/23 §5).
/// </summary>
public sealed class EnvironmentKindChoice(EnvironmentKind kind, bool isProduction)
{
    public const string ProductionLockedHint = "A production environment is always treated as production.";
    public const string ProductionHint = "Select this if changes here should be treated as changes to production.";

    public static IReadOnlyList<EnvironmentKind> Kinds { get; } = [EnvironmentKind.Dev, EnvironmentKind.Test, EnvironmentKind.Prod, EnvironmentKind.Other];

    /// <summary>A new environment starts as production: one left as it is errs on the side of more approval, not less.</summary>
    public static EnvironmentKindChoice ForNew() => new(EnvironmentKind.Prod, isProduction: true);

    public EnvironmentKind Kind { get; private set; } = kind;

    public bool IsProduction { get; private set; } = isProduction || ProjectEnvironment.IsProductionByDefault(kind);

    public bool ProductionLocked => Kind == EnvironmentKind.Prod;

    public static string Label(EnvironmentKind kind) => kind switch
    {
        EnvironmentKind.Dev => "Development",
        EnvironmentKind.Test => "Test",
        EnvironmentKind.Prod => "Production",
        EnvironmentKind.Other => "Other",
        _ => kind.ToString(),
    };

    public void Choose(EnvironmentKind kind)
    {
        Kind = kind;
        IsProduction = ProjectEnvironment.IsProductionByDefault(kind);
    }

    /// <summary>A kind's name from the native select; anything else, a number included, leaves the choice as it was.</summary>
    public void Choose(string? text)
    {
        var kind = Kinds.FirstOrDefault(listed => string.Equals(listed.ToString(), text, StringComparison.Ordinal));
        if (kind != default)
        {
            Choose(kind);
        }
    }

    public void MarkProduction(bool isProduction) => IsProduction = isProduction || ProductionLocked;
}

public sealed record MemberViewModel(int ProjectMemberId, int Version, string ObjectId, string? DisplayName = null, string? Email = null)
{
    public string Name => DisplayName ?? Email ?? ObjectId;

    public string? Detail => DisplayName is null ? null : Email;

    public bool IsNamed => Name != ObjectId;
}

/// <param name="SharedTitle">Null unless one of the project's groups is also another project's.</param>
public sealed record ProjectViewModel(
    int ProjectId,
    int Version,
    string Key,
    string Name,
    IReadOnlyList<EnvironmentViewModel> Environments,
    IReadOnlyList<MemberViewModel> Members,
    string? SharedTitle = null)
{
    /// <summary>Null when the key only repeats the name.</summary>
    public string? KeyCaption => string.Equals(Key, Name, StringComparison.OrdinalIgnoreCase) ? null : $"Key: {Key}";
}

public sealed record ProjectsViewModel(IReadOnlyList<ProjectViewModel> Projects, IReadOnlyList<string> UnmappedGroups, bool MoreThanListed, bool MoreUnmappedThanListed)
{
    public static ProjectsViewModel Empty { get; } = new([], [], MoreThanListed: false, MoreUnmappedThanListed: false);
}

public static class ProjectField
{
    public const string Key = "key";
    public const string Name = "name";
    public const string Subscription = "subscription";
    public const string ResourceGroup = "resourceGroup";
    public const string ObjectId = "objectId";
    public const string Person = "person";
}

/// <summary>One text box of a dialog; <see cref="Invalid"/> is shown when it is left blank or, for a GUID, isn't one.</summary>
public sealed class DialogField(string name, string label, int maxLength, string invalid)
{
    public string Name { get; } = name;

    public string Label { get; } = label;

    public int MaxLength { get; } = maxLength;

    public string Invalid { get; } = invalid;

    public string? Placeholder { get; init; }

    public bool IsGuid { get; init; }

    public string? Value { get; set; }

    public string? Error { get; set; }

    /// <summary>Shown under the field while it has no error.</summary>
    public string? Hint { get; init; }

    public string? Message => Error ?? Hint;

    /// <summary>
    /// The field this one's value is made from, through <see cref="Derive"/>, while this one is left empty. The value made is
    /// shown as the placeholder, never written into the box: a value the server writes could land on keys typed meanwhile (DOP-181).
    /// </summary>
    public string? DerivedFrom { get; init; }

    public Func<string?, string>? Derive { get; init; }

    /// <summary>The error when this field is left empty and the field it is made from, filled in, makes nothing.</summary>
    public string? NothingDerived { get; init; }

    public bool Edited { get; internal set; }

    /// <summary>Null for a field that is only typed.</summary>
    public FieldChoices? Choices { get; init; }

    /// <summary>Said of the value the dialog opened with, until it changes.</summary>
    public string? Note { get; internal set; }

    /// <summary>
    /// Counts the times the dialog drew this field's box anew: whenever it sets the value itself (a pick) and when
    /// text comes from a box already replaced, so a value on its way to the browser never lands in a box the person is typing in.
    /// </summary>
    public int Drawn { get; private set; }

    internal void Redraw() => Drawn++;
}

/// <param name="Close">The dialog closes: saved, or the page now shows why not.</param>
/// <param name="Field">The field the message belongs to; null for a message about the whole change.</param>
public sealed record DialogOutcome(bool Close, string? Field, string? Message)
{
    public static DialogOutcome Closed { get; } = new(Close: true, Field: null, Message: null);

    public static DialogOutcome Refused(string? field, string message) => new(Close: false, field, message);
}

/// <summary>What a Projects dialog asks for and what its primary action does. No fields makes it a confirmation.</summary>
public sealed class DialogForm
{
    public required string Title { get; init; }

    /// <summary>A short line under the title, such as the project's key.</summary>
    public string? Caption { get; init; }

    public string? Message { get; init; }

    public IReadOnlyList<DialogField> Fields { get; init; } = [];

    public required Func<DialogForm, Task<DialogOutcome>> SaveAsync { get; init; }

    public string? Error { get; private set; }

    /// <summary>Why the fields with a list fell back to typing; null while they have one.</summary>
    public string? ChoicesWarning { get; internal set; }

    /// <summary>That the lists are cut short; null when they hold everything.</summary>
    public string? ChoicesInfo { get; internal set; }

    /// <summary>Set on the Add and Edit environment dialogs only.</summary>
    public EnvironmentKindChoice? Environment { get; init; }

    /// <summary>Reads what the fields' lists offer, once, when the dialog opens; null for a dialog without lists.</summary>
    public Func<DialogForm, CancellationToken, Task>? LoadChoicesAsync { get; init; }

    /// <param name="cancellationToken">Cancelled when the dialog closes: the read ends and the form is left as it was.</param>
    public async Task ReadChoicesAsync(CancellationToken cancellationToken)
    {
        if (LoadChoicesAsync is not { } load)
        {
            return;
        }

        try
        {
            await load(this, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>The trimmed value; for a field left empty that is made from another, the value made from that one.</summary>
    public string Value(string name)
    {
        var field = Field(name);
        var value = field.Value?.Trim() ?? string.Empty;
        return value.Length == 0 && field is { DerivedFrom: { } source, Derive: { } derive } ? derive(Value(source)) : value;
    }

    public DialogField Field(string name) => Fields.Single(field => field.Name == name);

    /// <summary>Whether another field is made from this one, so it must report each keystroke for that field's placeholder.</summary>
    public bool IsDerivedFrom(DialogField field) => Fields.Any(other => other.DerivedFrom == field?.Name);

    /// <summary>
    /// For a field made from another, the value it would take, made from that field's value or, while that one is blank, from
    /// its placeholder; null when nothing is made.
    /// </summary>
    public string? PlaceholderOf(DialogField field)
    {
        ArgumentNullException.ThrowIfNull(field);
        if (field is not { DerivedFrom: { } source, Derive: { } derive })
        {
            return field.Placeholder;
        }

        var from = Field(source);
        var made = derive(string.IsNullOrWhiteSpace(from.Value) ? from.Placeholder : from.Value);
        return made.Length == 0 ? null : made;
    }

    /// <summary>A value the user typed: it counts as edited. An empty field made from this one loses its error once the value made changes.</summary>
    public void Change(DialogField field, string? value)
    {
        ArgumentNullException.ThrowIfNull(field);
        var derived = Fields.Where(other => other.DerivedFrom == field.Name).Select(other => (Field: other, Before: Value(other.Name))).ToList();
        field.Value = value;
        field.Edited = true;
        field.Note = null;
        foreach (var (other, before) in derived)
        {
            if (!string.Equals(before, Value(other.Name), StringComparison.Ordinal))
            {
                other.Error = null;
            }
        }
    }

    public void Type(DialogField field, string? text)
    {
        Change(field, text);
        field.Choices?.Open(text, NarrowingValue(field));
    }

    /// <param name="drawn">The <see cref="DialogField.Drawn"/> of the box typed in: text from a box already replaced is kept, in a new box.</param>
    public void Type(DialogField field, int drawn, string? text)
    {
        Type(field, text);
        if (drawn != field.Drawn)
        {
            field.Redraw();
        }
    }

    public void OpenChoices(DialogField field)
    {
        ArgumentNullException.ThrowIfNull(field);
        field.Choices?.Open(field.Value, NarrowingValue(field));
    }

    /// <summary>A group picked under no subscription brings its subscription with it, so the pair saved is one Azure has.</summary>
    public void Pick(DialogField field, FieldOption option)
    {
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(option);
        Change(field, option.Value);
        field.Choices?.Close();
        field.Redraw();
        if (option.Parent is { } parent && field.Choices?.NarrowedBy is { } narrowing
            && !string.Equals(Value(narrowing), parent, StringComparison.OrdinalIgnoreCase))
        {
            Change(Field(narrowing), parent);
            Field(narrowing).Redraw();
        }
    }

    public void PickActive(DialogField field)
    {
        ArgumentNullException.ThrowIfNull(field);
        if (field.Choices?.ActiveOption is { } option)
        {
            Pick(field, option);
        }
    }

    private string? NarrowingValue(DialogField field) =>
        field.Choices?.NarrowedBy is { } narrowing ? Value(narrowing) : null;

    /// <summary>
    /// Marks every blank or malformed field at once; the service checks the rest. A field left empty that is made from another
    /// is an error only when that one is filled in and makes nothing: a blank source has its own error.
    /// </summary>
    public bool Validate()
    {
        Error = null;
        foreach (var field in Fields)
        {
            field.Error = ErrorOf(field);
        }

        return Fields.All(field => field.Error is null);
    }

    private string? ErrorOf(DialogField field)
    {
        var value = field.Value?.Trim();
        if (!string.IsNullOrEmpty(value))
        {
            return field.IsGuid && !Guid.TryParse(value, out _) ? field.Invalid : null;
        }

        if (field.DerivedFrom is not { } source)
        {
            return field.Invalid;
        }

        return Value(source).Length == 0 || Value(field.Name).Length > 0 ? null : field.NothingDerived ?? field.Invalid;
    }

    /// <returns>Whether the dialog closes.</returns>
    public bool Apply(DialogOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        if (outcome.Close)
        {
            return true;
        }

        var field = Fields.FirstOrDefault(f => f.Name == outcome.Field);
        if (field is null)
        {
            Error = outcome.Message;
        }
        else
        {
            field.Error = outcome.Message;
        }

        return false;
    }
}

public static class ProjectsViewModelMapper
{
    public const string KeyInvalid = "Enter a key of 2 to 32 lower-case letters, digits or hyphens, starting and ending with a letter or digit.";
    public const string KeyNotFromName = "The name has too few letters a to z or digits to make a key from (é counts as e). Type a key yourself: 2 to 32 characters of lower-case a to z, 0 to 9 or hyphens, with a letter or digit at each end.";
    public const string NameInvalid = "Enter a project name of 1 to 100 characters, with no control or formatting characters and letters of one script (not Latin mixed with Cyrillic, for example).";
    public const string EnvironmentNameInvalid = "Enter an environment name of 1 to 64 characters, with no control or formatting characters and letters of one script (not Latin mixed with Cyrillic, for example).";
    public const string EnvironmentKindInvalid = "Choose the environment's kind. A production environment is always treated as production.";
    public const string SubscriptionInvalid = "Enter the subscription ID, a GUID such as 00000000-0000-0000-0000-000000000000.";
    public const string ResourceGroupInvalid = "Enter a resource group name of 1 to 90 letters, digits, underscores, hyphens, periods or parentheses, not ending in a period.";
    public const string MemberInvalid = "Enter the person's Microsoft Entra object ID, a GUID.";
    public const string PersonRequired = "Search for a person and pick one from the list, or paste their object ID.";
    public const string MemberSnapshotInvalid = "This person's name or email has characters the platform doesn't show. Paste their object ID instead.";
    public const string SearchUnavailable = "Directory search is unavailable. Paste the person's object ID instead.";
    public const string NameTaken = "Another project has this name. Choose a name that differs by more than upper and lower case.";
    public const string NotListed = "Not in the list the platform can read";
    public const string NotListedCapped = "Not in the lists, which hold only the first ones the platform can read";
    public const string ScopesUnavailable = "The subscriptions and resource groups couldn't be read. Type the subscription ID and the group's name.";
    public const string ScopesEmpty = "The platform can't read any subscription. Type the subscription ID and the group's name.";
    public const string GroupsEmpty = "The platform can't read any resource group. Type the group's name.";

    public static string ScopesCapped { get; } = string.Create(
        CultureInfo.InvariantCulture,
        $"The lists hold the first {IAzureScopeDirectory.MaxSubscriptions:N0} subscriptions and {IAzureScopeDirectory.MaxResourceGroups:N0} resource groups the platform can read. You can type any other one.");

    public static ProjectsViewModel ToViewModel(this ProjectsOverviewDto dto)
    {
        ArgumentNullException.ThrowIfNull(dto);
        var environments = dto.Environments.ToLookup(e => e.ProjectId);
        var members = dto.Members.ToLookup(m => m.ProjectId);
        var repeated = dto.UnmappedGroups.GroupBy(g => g.ResourceGroup, ResourceGroupNames.Comparer).Where(g => g.Count() > 1)
            .Select(g => g.Key).ToHashSet(ResourceGroupNames.Comparer);
        return new ProjectsViewModel(
            [.. dto.Projects.Select(p => new ProjectViewModel(
                p.ProjectId,
                p.Version,
                p.Key,
                p.Name,
                [.. environments[p.ProjectId].Select(e => new EnvironmentViewModel(
                    e.EnvironmentId, e.Version, e.Name, e.SubscriptionId.ToString("D"), e.ResourceGroup, e.Kind, e.IsProduction, e.Scanned,
                    e.Sharing is { } sharing ? SharedGroupText.ForEnvironment(sharing) : null))],
                [.. members[p.ProjectId].Select(m => new MemberViewModel(m.ProjectMemberId, m.Version, m.MemberObjectId.ToString("D"), m.DisplayName, m.Email))],
                environments[p.ProjectId].Select(e => e.Sharing).OfType<SharedGroupDto>().ToList() is { Count: > 0 } shared
                    ? SharedGroupText.ForProject(shared)
                    : null))],
            [.. dto.UnmappedGroups.Select(g => repeated.Contains(g.ResourceGroup) ? $"{g.ResourceGroup} (subscription {g.SubscriptionId:D})" : g.ResourceGroup)],
            dto.MoreThanListed,
            dto.MoreUnmappedThanListed);
    }

    /// <param name="duplicate">What a duplicate key means for this command.</param>
    /// <returns>Null for the refusals the shared translator words (session, permission, account).</returns>
    public static string? Describe(DomainException error, string duplicate)
    {
        ArgumentNullException.ThrowIfNull(error);
        if (DomainErrorTranslator.Translate(error) is not null)
        {
            return null;
        }

        return error.Code switch
        {
            ProjectErrorCodes.VersionConflict or PersistenceErrorCodes.ConcurrencyConflict =>
                "This changed after the page loaded it, so nothing was saved. The page now shows it as it is.",
            PersistenceErrorCodes.DuplicateKey => duplicate,
            ProjectErrorCodes.ProjectNotEmpty => "Remove the project's environments and members before you delete it.",
            ProjectErrorCodes.EnvironmentHasChangeRequests => "This environment has change requests, which are kept for the record, so it can't be removed.",
            ProjectErrorCodes.EnvironmentHasOpenChangeRequests =>
                "This environment has open change requests, so until they are closed it can't start or stop being production, or move to another subscription or resource group. Nothing was saved.",
            ProjectErrorCodes.ProjectNotFound or ProjectErrorCodes.EnvironmentNotFound or ProjectErrorCodes.MemberNotFound =>
                "It was deleted after the page loaded it. The page now shows what is left.",
            ProjectErrorCodes.KeyInvalid => KeyInvalid,
            ProjectErrorCodes.NameInvalid => NameInvalid,
            ProjectErrorCodes.NameTaken => NameTaken,
            ProjectErrorCodes.EnvironmentNameInvalid => EnvironmentNameInvalid,
            ProjectErrorCodes.EnvironmentKindInvalid => EnvironmentKindInvalid,
            ProjectErrorCodes.SubscriptionInvalid or "scope.subscription_required" => SubscriptionInvalid,
            ProjectErrorCodes.ResourceGroupInvalid or "scope.resource_group_invalid" => ResourceGroupInvalid,
            ProjectErrorCodes.MemberInvalid => MemberInvalid,
            ProjectErrorCodes.MemberSnapshotInvalid => MemberSnapshotInvalid,
            AuthErrorCodes.AccountUnverified => "Microsoft Entra ID couldn't confirm your account, so nothing was saved. Try again in a moment.",
            _ => "The change couldn't be saved. Try again in a moment.",
        };
    }

    /// <returns>The dialog field a refusal is about; null when it is about the change as a whole.</returns>
    public static string? FieldOf(string code) => code switch
    {
        ProjectErrorCodes.KeyInvalid => ProjectField.Key,
        ProjectErrorCodes.NameInvalid or ProjectErrorCodes.NameTaken or ProjectErrorCodes.EnvironmentNameInvalid => ProjectField.Name,
        ProjectErrorCodes.SubscriptionInvalid or "scope.subscription_required" => ProjectField.Subscription,
        ProjectErrorCodes.ResourceGroupInvalid or "scope.resource_group_invalid" => ProjectField.ResourceGroup,
        ProjectErrorCodes.MemberInvalid => ProjectField.ObjectId,
        ProjectErrorCodes.MemberSnapshotInvalid => ProjectField.Person,
        _ => null,
    };

    /// <returns>The kind and status a failed read of the lists is logged with; never Azure's message.</returns>
    public static string ScopesFailureOf(Exception exception) => exception switch
    {
        AzureScopeDirectoryException { StatusCode: { } status } failed => string.Create(CultureInfo.InvariantCulture, $"{failed.Failure} {status}"),
        AzureScopeDirectoryException failed => failed.Failure.ToString(),
        _ => "none",
    };

    public static Guid ParseGuid(string? text) => Guid.TryParse(text?.Trim(), out var value) ? value : Guid.Empty;

    public static DialogField[] NewProjectFields() =>
    [
        new(ProjectField.Name, "Name", Project.NameMaxLength, NameInvalid) { Placeholder = "Payments" },
        new(ProjectField.Key, "Key", Project.KeyMaxLength, KeyInvalid)
        {
            Hint = ProjectKeys.Hint,
            DerivedFrom = ProjectField.Name,
            Derive = ProjectKeys.FromName,
            NothingDerived = KeyNotFromName,
        },
    ];

    public static DialogField[] EnvironmentFields(string? name, string? subscriptionId, string? resourceGroup) =>
    [
        new(ProjectField.Name, "Environment name", ProjectEnvironment.NameMaxLength, EnvironmentNameInvalid) { Placeholder = "dev", Value = name },
        new(ProjectField.Subscription, "Subscription ID", 36, SubscriptionInvalid)
        {
            Placeholder = "00000000-0000-0000-0000-000000000000",
            IsGuid = true,
            Value = subscriptionId,
            Choices = new(),
        },
        new(ProjectField.ResourceGroup, "Resource group", ProjectEnvironment.ResourceGroupMaxLength, ResourceGroupInvalid)
        {
            Placeholder = "rg-app-dev",
            Value = resourceGroup,
            Choices = new() { NarrowedBy = ProjectField.Subscription, ValueComparer = ResourceGroupNames.Comparer },
        },
    ];

    /// <summary>
    /// Fills the subscription and group lists, or, with no lists (null when they couldn't be read), leaves both to be typed
    /// and says why. A subscription seen only through its groups (Reader on the groups alone) is listed by its ID. A current
    /// value missing from its list stays as it is, with <see cref="NotListed"/>, or <see cref="NotListedCapped"/> when the
    /// lists are cut short.
    /// </summary>
    public static void OfferScopes(this DialogForm form, AzureScopesDto? scopes)
    {
        ArgumentNullException.ThrowIfNull(form);
        var subscription = form.Field(ProjectField.Subscription);
        var group = form.Field(ProjectField.ResourceGroup);
        if (scopes is null)
        {
            subscription.Choices?.Withdraw();
            group.Choices?.Withdraw();
            form.ChoicesWarning = ScopesUnavailable;
            return;
        }

        var names = scopes.Subscriptions.DistinctBy(s => s.SubscriptionId).ToDictionary(s => s.SubscriptionId, s => s.Name);
        // Display names aren't unique ("Azure subscription 1" is a default), so a group under a repeated one shows the ID too.
        var repeated = names.Values.GroupBy(name => name, StringComparer.OrdinalIgnoreCase).Where(same => same.Count() > 1)
            .Select(same => same.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        FieldOption[] subscriptions =
        [
            .. scopes.Subscriptions.Select(s => new FieldOption(s.SubscriptionId.ToString("D"), s.Name, Detail: s.SubscriptionId.ToString("D"))),
            .. scopes.ResourceGroups.Select(g => g.SubscriptionId).Where(id => !names.ContainsKey(id)).Distinct()
                .Select(id => id.ToString("D")).Order(StringComparer.Ordinal).Select(id => new FieldOption(id, id)),
        ];
        Offer(subscription, subscriptions);
        Offer(group, [.. scopes.ResourceGroups.Select(g => new FieldOption(
            g.Name, g.Name, Detail: SubscriptionDetail(g.SubscriptionId, names, repeated), Parent: g.SubscriptionId.ToString("D")))]);

        form.ChoicesInfo = scopes.MoreThanListed ? ScopesCapped : null;
        form.ChoicesWarning = scopes.MoreThanListed ? null
            : subscriptions.Length == 0 ? ScopesEmpty
            : scopes.ResourceGroups.Count == 0 ? GroupsEmpty
            : null;
        MarkUnlisted(form, subscription, scopes.MoreThanListed);
        MarkUnlisted(form, group, scopes.MoreThanListed);
    }

    private static void Offer(DialogField field, FieldOption[] options)
    {
        if (options.Length == 0)
        {
            field.Choices?.Withdraw();
        }
        else
        {
            field.Choices?.Offer(options);
        }
    }

    private static string SubscriptionDetail(Guid subscriptionId, Dictionary<Guid, string> names, HashSet<string> repeated) =>
        names.TryGetValue(subscriptionId, out var name)
            ? repeated.Contains(name) ? $"{name} · {subscriptionId:D}" : name
            : subscriptionId.ToString("D");

    private static void MarkUnlisted(DialogForm form, DialogField field, bool capped)
    {
        if (field.Choices is { State: ChoicesState.Ready } choices && !field.Edited && !string.IsNullOrWhiteSpace(field.Value)
            && !choices.Lists(field.Value, choices.NarrowedBy is { } narrowing ? form.Value(narrowing) : null))
        {
            field.Note = capped ? NotListedCapped : NotListed;
        }
    }
}
