using System.Globalization;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Microsoft.FluentUI.AspNetCore.Components;

namespace Decasoft.DevOpsPlatform.Web.UI.Requests;

/// <summary>What the request page says about a request's approvals and versions.</summary>
internal static class RequestDetailText
{
    public static string? ProductionLine(ChangeRequestPageDto page)
    {
        if (page is not { Target.IsProduction: true })
        {
            return null;
        }

        var request = page.Request.Summary;
        return request.Status switch
        {
            ChangeRequestStatus.Submitted when request.AwaitingSecondApproval =>
                "Production change: 1 of 2 approvals. A second approver, not the first and not the requester, completes it.",
            ChangeRequestStatus.Submitted => "Production change: 0 of 2 approvals. It needs two approvers, neither of them the requester.",
            ChangeRequestStatus.Draft => "Production change: once submitted, it needs two approvals.",
            ChangeRequestStatus.Approved => "Production change: 2 of 2 approvals.",
            _ => null,
        };
    }

    public static string? SupersededLine(IReadOnlyList<ChangeRequestVersionDto> versions)
    {
        var superseded = versions.LastOrDefault(v => v.SupersededAtUtc is not null);
        return superseded is null
            ? null
            : string.Create(
                CultureInfo.InvariantCulture,
                $"Version {superseded.Number} was approved, then replaced by version {superseded.Number + 1}: that approval no longer applies.");
    }

    public static string Approval(bool production, bool awaitingSecondApproval, int version) =>
        production && awaitingSecondApproval
            ? $"Your approval is the second this production change needs: version {version} becomes approved."
            : production
                ? "Your approval is the first of two this production change needs. Another approver, not you and not the requester, gives the second."
                : $"You approve version {version} exactly as previewed. A new version would need a new approval.";

    public static MessageBarIntent ProductionIntent(ChangeRequestStatus status) => status switch
    {
        ChangeRequestStatus.Submitted => MessageBarIntent.Warning,
        ChangeRequestStatus.Approved => MessageBarIntent.Success,
        _ => MessageBarIntent.Info,
    };

    public static string VersionLabel(ChangeRequestVersionDto version, bool current) =>
        RequestText.Version(version.Number) + (current ? " · current" : version.SupersededAtUtc is null ? string.Empty : " · superseded");
}
