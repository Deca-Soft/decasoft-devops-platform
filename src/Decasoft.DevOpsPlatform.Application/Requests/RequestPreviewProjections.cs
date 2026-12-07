using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Previews;

namespace Decasoft.DevOpsPlatform.Application.Requests;

/// <summary>A version's latest preview as submitting reads it.</summary>
internal sealed record PreviewOutcome(PreviewRunStatus Status, DateTimeOffset ExpiresAtUtc, string BundleHash);

/// <summary>A version's latest preview as approving reads it: the stored deployment the bundle is rebuilt from.</summary>
internal sealed record PreviewedDeployment(PreviewRunStatus Status, DateTimeOffset ExpiresAtUtc, string BundleHash, string Deployment);

// Property access and constructors only: the repository translates these to SQL.
internal static class RequestPreviewProjections
{
    public static readonly Expression<Func<PreviewRun, PreviewOutcome>> Outcome = r => new PreviewOutcome(r.Status, r.ExpiresAtUtc, r.BundleHash);

    public static readonly Expression<Func<PreviewRun, PreviewedDeployment>> Deployment = r => new PreviewedDeployment(r.Status, r.ExpiresAtUtc, r.BundleHash, r.Deployment);
}
