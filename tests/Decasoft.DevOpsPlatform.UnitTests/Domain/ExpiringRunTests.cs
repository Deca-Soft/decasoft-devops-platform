using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Verifications;

namespace Decasoft.DevOpsPlatform.UnitTests.Domain;

// The expiry rule previews and run verifications share (DOP-139, DOP-191): one helper, so the two can't drift apart.
[TestClass]
public sealed class ExpiringRunTests
{
    private static readonly DateTimeOffset Expires = new(2026, 12, 8, 9, 15, 0, TimeSpan.Zero);

    public static IEnumerable<object[]> Rules =>
    [
        [PreviewRun.Expiry, "previews"],
        [RunVerification.Expiry, "verifications"],
    ];

    [TestMethod]
    public void PreviewsAndVerificationsReadAnOpenRunAsNotFinishedFromItsExpiryOn()
    {
        Assert.AreEqual(PreviewRunStatus.Running, PreviewRun.Expiry.StatusAt(PreviewRunStatus.Running, Expires, Expires.AddTicks(-1)));
        Assert.AreEqual(PreviewRunStatus.NotFinished, PreviewRun.Expiry.StatusAt(PreviewRunStatus.Queued, Expires, Expires));
        Assert.AreEqual(PreviewRunStatus.Failed, PreviewRun.Expiry.StatusAt(PreviewRunStatus.Failed, Expires, Expires.AddDays(1)));
        Assert.AreEqual(VerificationStatus.Queued, RunVerification.Expiry.StatusAt(VerificationStatus.Queued, Expires, Expires.AddTicks(-1)));
        Assert.AreEqual(VerificationStatus.NotFinished, RunVerification.Expiry.StatusAt(VerificationStatus.Running, Expires, Expires));
        Assert.AreEqual(VerificationStatus.CouldNotVerify, RunVerification.Expiry.StatusAt(VerificationStatus.CouldNotVerify, Expires, Expires.AddDays(1)));
    }

    [TestMethod]
    [DynamicData(nameof(Rules))]
    public void WhyARunDidNotFinishDependsOnlyOnWhetherAPassTookIt<TStatus>(ExpiringRun<TStatus> rule, string prefix)
        where TStatus : struct, Enum
    {
        Assert.AreEqual($"{prefix}.not_started", rule.NotFinishedReason(startedAtUtc: null));
        Assert.AreEqual($"{prefix}.interrupted", rule.NotFinishedReason(Expires.AddMinutes(-10)));
    }

    [TestMethod]
    [DynamicData(nameof(Rules))]
    public void ARunWithLessThanAMinuteLeftIsNotTaken<TStatus>(ExpiringRun<TStatus> rule, string prefix)
        where TStatus : struct, Enum
    {
        rule.RequireTimeToStart(Expires, Expires.AddMinutes(-1));

        var error = Assert.ThrowsExactly<DomainException>(() => rule.RequireTimeToStart(Expires, Expires.AddMinutes(-1).AddTicks(1)));

        Assert.AreEqual($"{prefix}.not_allowed_in_status", error.Code);
    }

    [TestMethod]
    [DynamicData(nameof(Rules))]
    public void ARunIsExpiredOnlyFromItsExpiryOn<TStatus>(ExpiringRun<TStatus> rule, string prefix)
        where TStatus : struct, Enum
    {
        var error = Assert.ThrowsExactly<DomainException>(() => rule.ExpiredReason(startedAtUtc: null, Expires, Expires.AddTicks(-1)));

        Assert.AreEqual($"{prefix}.not_allowed_in_status", error.Code);
        Assert.AreEqual($"{prefix}.interrupted", rule.ExpiredReason(Expires.AddMinutes(-3), Expires, Expires));
    }
}
