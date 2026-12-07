using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Projects;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Projects;

namespace Decasoft.DevOpsPlatform.Web.UI.Projects;

/// <param name="SharedTitle">Null unless other projects map the same group.</param>
public sealed record EnvironmentViewModel(int EnvironmentId, int Version, string Name, string SubscriptionId, string ResourceGroup, bool Inventoried, string? SharedTitle = null);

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

    public string Value(string name) => Fields.Single(field => field.Name == name).Value?.Trim() ?? string.Empty;

    /// <summary>Marks every blank or malformed field at once; the service checks the rest.</summary>
    public bool Validate()
    {
        Error = null;
        foreach (var field in Fields)
        {
            var value = field.Value?.Trim();
            field.Error = string.IsNullOrEmpty(value) || (field.IsGuid && !Guid.TryParse(value, out _)) ? field.Invalid : null;
        }

        return Fields.All(field => field.Error is null);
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
    public const string NameInvalid = "Enter a project name of 1 to 100 characters, with no control or formatting characters and letters of one script (not Latin mixed with Cyrillic, for example).";
    public const string EnvironmentNameInvalid = "Enter an environment name of 1 to 64 characters, with no control or formatting characters and letters of one script (not Latin mixed with Cyrillic, for example).";
    public const string SubscriptionInvalid = "Enter the subscription ID, a GUID such as 00000000-0000-0000-0000-000000000000.";
    public const string ResourceGroupInvalid = "Enter a resource group name of 1 to 90 letters, digits, underscores, hyphens, periods or parentheses, not ending in a period.";
    public const string MemberInvalid = "Enter the person's Microsoft Entra object ID, a GUID.";
    public const string PersonRequired = "Search for a person and pick one from the list, or paste their object ID.";
    public const string MemberSnapshotInvalid = "This person's name or email has characters the platform doesn't show. Paste their object ID instead.";
    public const string SearchUnavailable = "Directory search is unavailable. Paste the person's object ID instead.";
    public const string NameTaken = "Another project has this name. Choose a name that differs by more than upper and lower case.";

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
                    e.EnvironmentId, e.Version, e.Name, e.SubscriptionId.ToString("D"), e.ResourceGroup, e.Inventoried,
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
            ProjectErrorCodes.ProjectNotFound or ProjectErrorCodes.EnvironmentNotFound or ProjectErrorCodes.MemberNotFound =>
                "It was deleted after the page loaded it. The page now shows what is left.",
            ProjectErrorCodes.KeyInvalid => KeyInvalid,
            ProjectErrorCodes.NameInvalid => NameInvalid,
            ProjectErrorCodes.NameTaken => NameTaken,
            ProjectErrorCodes.EnvironmentNameInvalid => EnvironmentNameInvalid,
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

    public static Guid ParseGuid(string? text) => Guid.TryParse(text?.Trim(), out var value) ? value : Guid.Empty;
}
