using Decasoft.DevOpsPlatform.Domain.Common;

namespace Decasoft.DevOpsPlatform.UnitTests.Domain;

[TestClass]
public sealed class AuditableEntityTests
{
    [TestMethod]
    public void EveryChangeRaisesTheVersion()
    {
        var entity = new SampleEntity();

        entity.Change();
        entity.Change();

        Assert.AreEqual(2, entity.Version);
    }

    [TestMethod]
    public void StamperSetsCreationAndModification()
    {
        var entity = new SampleEntity();
        var created = new DateTimeOffset(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);
        var modified = created.AddHours(1);

        AuditStamper.MarkCreated(entity, userId: 7, created);
        AuditStamper.MarkModified(entity, userId: 9, modified);

        Assert.AreEqual(7, entity.CreatedByUserId);
        Assert.AreEqual(created, entity.CreatedAtUtc);
        Assert.AreEqual(9, entity.ModifiedByUserId);
        Assert.AreEqual(modified, entity.ModifiedAtUtc);
    }

    [TestMethod]
    public void DomainExceptionKeepsCodeAndKind()
    {
        var exception = new DomainException("request.not-in-review", DomainErrorKind.Rule, "Only a request in review can be approved.");

        Assert.AreEqual("request.not-in-review", exception.Code);
        Assert.AreEqual(DomainErrorKind.Rule, exception.Kind);
    }

    private sealed class SampleEntity : AuditableEntity
    {
        public void Change() => Touch();
    }
}
