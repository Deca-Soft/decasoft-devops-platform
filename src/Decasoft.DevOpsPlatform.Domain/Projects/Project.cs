using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;

namespace Decasoft.DevOpsPlatform.Domain.Projects;

public static class ProjectErrorCodes
{
    public const string VersionConflict = "projects.version_conflict";
    public const string CreationKeyRequired = "projects.creation_key_required";
    public const string CreationKeyInUse = "projects.creation_key_in_use";
    public const string KeyInvalid = "projects.key_invalid";
    public const string NameInvalid = "projects.name_invalid";
    public const string EnvironmentNameInvalid = "projects.environment_name_invalid";
    public const string EnvironmentKindInvalid = "projects.environment_kind_invalid";
    public const string SubscriptionInvalid = "projects.subscription_invalid";
    public const string ResourceGroupInvalid = "projects.resource_group_invalid";
    public const string MemberInvalid = "projects.member_invalid";
    public const string MemberSnapshotInvalid = "projects.member_snapshot_invalid";
    public const string ProjectNotEmpty = "projects.project_not_empty";
    public const string ProjectNotFound = "projects.project_not_found";
    public const string EnvironmentNotFound = "projects.environment_not_found";
    public const string EnvironmentHasChangeRequests = "projects.environment_has_change_requests";
    public const string EnvironmentHasOpenChangeRequests = "projects.environment_has_open_change_requests";
    public const string MemberNotFound = "projects.member_not_found";
    public const string NameTaken = "projects.name_taken";

    internal static DomainException Conflict() =>
        new(VersionConflict, DomainErrorKind.Conflict, "The project changed after it was read.");

    internal static void RequireKey(Guid creationKey)
    {
        if (creationKey == Guid.Empty)
        {
            throw new DomainException(CreationKeyRequired, DomainErrorKind.Validation, "A change to projects needs a creation key.");
        }
    }

    // Control and format characters (Cc, Cf: zero-width and bidi overrides among them) and letters of mixed scripts could
    // make two names look alike or reorder what is shown around them.
    internal static string RequireText(string? value, int maxLength, string code, string message) =>
        string.IsNullOrWhiteSpace(value) || value.Trim().Length > maxLength || value.EnumerateRunes().Any(IsControlOrFormat) || !NameScripts.IsSingleScript(value)
            ? throw new DomainException(code, DomainErrorKind.Validation, message)
            : value.Trim();

    internal static string? OptionalText(string? value, int maxLength, string code, string message) =>
        string.IsNullOrWhiteSpace(value) ? null
            : value.Trim().Length > maxLength || value.EnumerateRunes().Any(IsControlOrFormat)
                ? throw new DomainException(code, DomainErrorKind.Validation, message)
                : value.Trim();

    private static bool IsControlOrFormat(Rune rune) =>
        Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format;
}

/// <summary>
/// A group of environments and the people who may see their inventory. Adding an environment or a member changes the
/// project's <see cref="AuditableEntity.Version"/>, so a delete that read it empty can't race a new child.
/// </summary>
public sealed partial class Project : AuditableEntity
{
    public const int KeyMaxLength = 32;
    public const int NameMaxLength = 100;

    public const int ListMaxCount = 200;

    private Project()
    {
    }

    public Guid CreationKey { get; private set; }

    /// <summary>A short slug, unique; fixed once created.</summary>
    public string Key { get; private set; } = string.Empty;

    public string Name { get; private set; } = string.Empty;

    /// <summary>The name upper-cased invariantly: unique, compared with a binary collation, so names differ by more than case.</summary>
    public string NameKey { get; private set; } = string.Empty;

    public static string NameKeyOf(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.Trim().ToUpperInvariant();
    }

    public static Project Create(Guid creationKey, string key, string name)
    {
        ProjectErrorCodes.RequireKey(creationKey);
        if (string.IsNullOrEmpty(key) || !KeyPattern().IsMatch(key))
        {
            throw new DomainException(ProjectErrorCodes.KeyInvalid, DomainErrorKind.Validation, "A project key is 2 to 32 lower-case letters, digits or hyphens, starting and ending with a letter or digit.");
        }

        var validName = ValidName(name);
        return new Project
        {
            CreationKey = creationKey,
            Key = key,
            Name = validName,
            NameKey = NameKeyOf(validName),
        };
    }

    public void Rename(int expectedVersion, string name)
    {
        RequireVersion(expectedVersion);
        Name = ValidName(name);
        NameKey = NameKeyOf(Name);
        Touch();
    }

    public ProjectEnvironment AddEnvironment(
        int expectedVersion, Guid creationKey, string name, Guid subscriptionId, string resourceGroup, EnvironmentKind kind, bool isProduction)
    {
        RequireVersion(expectedVersion);
        var environment = ProjectEnvironment.Create(Id, creationKey, name, subscriptionId, resourceGroup, kind, isProduction);
        Touch();
        return environment;
    }

    public ProjectMember AddMember(int expectedVersion, Guid creationKey, Guid memberObjectId, string? displayName = null, string? email = null)
    {
        RequireVersion(expectedVersion);
        var member = ProjectMember.Create(Id, creationKey, memberObjectId, displayName, email);
        Touch();
        return member;
    }

    /// <summary>The counts come from the same transaction as the delete; a child added since changes the version.</summary>
    public void ConfirmDelete(int expectedVersion, int environments, int members)
    {
        RequireVersion(expectedVersion);
        if (environments > 0 || members > 0)
        {
            throw new DomainException(ProjectErrorCodes.ProjectNotEmpty, DomainErrorKind.Rule, "Remove the project's environments and members before deleting it.");
        }
    }

    private void RequireVersion(int expectedVersion)
    {
        if (expectedVersion != Version)
        {
            throw ProjectErrorCodes.Conflict();
        }
    }

    private static string ValidName(string name) =>
        ProjectErrorCodes.RequireText(name, NameMaxLength, ProjectErrorCodes.NameInvalid, "A project name is 1 to 100 characters, with no control or formatting characters and letters of one script.");

    [GeneratedRegex(@"\A[a-z0-9][a-z0-9-]{0,30}[a-z0-9]\z", RegexOptions.CultureInvariant)]
    private static partial Regex KeyPattern();
}

/// <summary>
/// One Azure resource group of a project. A project maps a (subscription, group) pair once, compared by
/// <see cref="ResourceGroupNames"/>; other projects may map the same pair, which makes it a shared group (DOP-85). The
/// inventory sync scans every environment's group (DOP-86); once no environment maps a group that Inventory:ResourceGroups
/// doesn't list either, a later run removes its rows, unless nothing is left to scan, the group list is cut at its cap or
/// the removal guard refuses (docs/17 "What a run scans").
/// </summary>
public sealed class ProjectEnvironment : AuditableEntity
{
    public const int NameMaxLength = 64;
    public const int ResourceGroupMaxLength = InventoryItem.ResourceGroupMaxLength;

    public const int ListMaxCount = 1000;

    private ProjectEnvironment()
    {
    }

    public int ProjectId { get; private set; }

    public Guid CreationKey { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public Guid SubscriptionId { get; private set; }

    public string ResourceGroup { get; private set; } = string.Empty;

    /// <summary><see cref="ResourceGroupNames.KeyOf"/> of <see cref="ResourceGroup"/>: unique per project and subscription, and what visibility matches.</summary>
    public string ResourceGroupKey { get; private set; } = string.Empty;

    public EnvironmentKind Kind { get; private set; }

    /// <summary>
    /// Whether a change here is a change to production. A Prod environment always is; an Admin may mark one of another kind
    /// as production too, never the reverse (docs/23 §5). It doesn't change while the environment has an open change request.
    /// </summary>
    public bool IsProduction { get; private set; }

    public static bool IsProductionByDefault(EnvironmentKind kind) => kind == EnvironmentKind.Prod;

    internal static ProjectEnvironment Create(
        int projectId, Guid creationKey, string name, Guid subscriptionId, string resourceGroup, EnvironmentKind kind, bool isProduction)
    {
        ProjectErrorCodes.RequireKey(creationKey);
        var environment = new ProjectEnvironment { ProjectId = projectId, CreationKey = creationKey };
        environment.Set(name, subscriptionId, resourceGroup, kind, isProduction);
        return environment;
    }

    public void Change(int expectedVersion, string name, Guid subscriptionId, string resourceGroup, EnvironmentKind kind, bool isProduction, bool hasOpenChangeRequests)
    {
        ConfirmVersion(expectedVersion);

        // An open request keeps the group it was made for and the approval rule it was decided under: a request approved once
        // outside production must not end up approved in production (DOP-100).
        if (hasOpenChangeRequests && (IsProduction != isProduction || subscriptionId != SubscriptionId || !ResourceGroupNames.Same(resourceGroup, ResourceGroup)))
        {
            throw new DomainException(
                ProjectErrorCodes.EnvironmentHasOpenChangeRequests,
                DomainErrorKind.Rule,
                "An environment with open change requests can't start or stop being production, or move to another subscription or resource group.");
        }

        Set(name, subscriptionId, resourceGroup, kind, isProduction);
        Touch();
    }

    public void ConfirmVersion(int expectedVersion)
    {
        if (expectedVersion != Version)
        {
            throw ProjectErrorCodes.Conflict();
        }
    }

    /// <summary>
    /// Raises <see cref="AuditableEntity.Version"/> in the transaction that opens a change request here, so an edit that checked
    /// for open requests before that commit fails on its version instead of moving the environment under the new request.
    /// </summary>
    public void HoldForNewChangeRequest() => Touch();

    /// <summary>Change request rows are never deleted and their foreign key to the environment restricts, so an environment that has any is kept.</summary>
    public void ConfirmRemove(int expectedVersion, bool hasChangeRequests)
    {
        ConfirmVersion(expectedVersion);
        if (hasChangeRequests)
        {
            throw RemovalRefusedForChangeRequests();
        }
    }

    public static DomainException RemovalRefusedForChangeRequests() =>
        new(ProjectErrorCodes.EnvironmentHasChangeRequests, DomainErrorKind.Rule, "An environment that has change requests can't be removed.");

    private void Set(string name, Guid subscriptionId, string resourceGroup, EnvironmentKind kind, bool isProduction)
    {
        if (!Enum.IsDefined(kind) || (kind == EnvironmentKind.Prod && !isProduction))
        {
            throw new DomainException(ProjectErrorCodes.EnvironmentKindInvalid, DomainErrorKind.Validation, "An environment is Dev, Test, Prod or Other, and a Prod environment is always production.");
        }

        var validName = ProjectErrorCodes.RequireText(name, NameMaxLength, ProjectErrorCodes.EnvironmentNameInvalid, "An environment name is 1 to 64 characters, with no control or formatting characters and letters of one script.");
        if (subscriptionId == Guid.Empty)
        {
            throw new DomainException(ProjectErrorCodes.SubscriptionInvalid, DomainErrorKind.Validation, "An environment needs a subscription ID.");
        }

        if (string.IsNullOrWhiteSpace(resourceGroup) || resourceGroup.Length > ResourceGroupMaxLength)
        {
            throw new DomainException(ProjectErrorCodes.ResourceGroupInvalid, DomainErrorKind.Validation, "A resource group name is 1 to 90 characters.");
        }

        Name = validName;
        SubscriptionId = subscriptionId;
        ResourceGroup = resourceGroup;
        ResourceGroupKey = ResourceGroupNames.KeyOf(resourceGroup);
        Kind = kind;
        IsProduction = isProduction;
    }
}

/// <summary>
/// A person who may see a project's inventory, by Entra object ID, so a member can be added before a first sign-in. The name
/// and email are what Entra ID said when the person was picked, kept for display only and never updated.
/// </summary>
public sealed class ProjectMember : AuditableEntity
{
    public const int ListMaxCount = 1000;
    public const int DisplayNameMaxLength = 256;
    public const int EmailMaxLength = 320;

    private ProjectMember()
    {
    }

    public int ProjectId { get; private set; }

    public Guid CreationKey { get; private set; }

    public Guid MemberObjectId { get; private set; }

    public string? DisplayName { get; private set; }

    public string? Email { get; private set; }

    internal static ProjectMember Create(int projectId, Guid creationKey, Guid memberObjectId, string? displayName, string? email)
    {
        ProjectErrorCodes.RequireKey(creationKey);
        if (memberObjectId == Guid.Empty)
        {
            throw new DomainException(ProjectErrorCodes.MemberInvalid, DomainErrorKind.Validation, "A member is the Entra object ID of a person.");
        }

        const string unsafeSnapshot = "A member's name is up to 256 characters and their email up to 320, with no control or formatting characters.";
        return new ProjectMember
        {
            ProjectId = projectId,
            CreationKey = creationKey,
            MemberObjectId = memberObjectId,
            DisplayName = ProjectErrorCodes.OptionalText(displayName, DisplayNameMaxLength, ProjectErrorCodes.MemberSnapshotInvalid, unsafeSnapshot),
            Email = ProjectErrorCodes.OptionalText(email, EmailMaxLength, ProjectErrorCodes.MemberSnapshotInvalid, unsafeSnapshot),
        };
    }

    public void ConfirmVersion(int expectedVersion)
    {
        if (expectedVersion != Version)
        {
            throw ProjectErrorCodes.Conflict();
        }
    }
}
