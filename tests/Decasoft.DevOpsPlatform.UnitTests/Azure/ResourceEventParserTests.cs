using Decasoft.DevOpsPlatform.Application.Azure.Changes;
using Decasoft.DevOpsPlatform.Infrastructure.Azure.Changes;

namespace Decasoft.DevOpsPlatform.UnitTests.Azure;

[TestClass]
public sealed class ResourceEventParserTests
{
    // Shape copied from a real event on the test queue (2026-12-05), with every value replaced by fake data.
    private const string WriteEvent = """
        {
          "subject": "/subscriptions/00000000-0000-0000-0000-000000000001/resourceGroups/rg-test/providers/Microsoft.Storage/storageAccounts/st1",
          "eventType": "Microsoft.Resources.ResourceWriteSuccess",
          "id": "5f0c7d2e-1111-2222-3333-444455556666",
          "data": {
            "authorization": {
              "scope": "/subscriptions/00000000-0000-0000-0000-000000000001/resourceGroups/rg-test",
              "action": "Microsoft.Storage/storageAccounts/write",
              "evidence": { "role": "Owner", "principalId": "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee", "principalType": "User" }
            },
            "claims": { "name": "Fake Person", "http://schemas.xmlsoap.org/ws/2005/05/identity/claims/upn": "fake@example.test" },
            "correlationId": "c0000000-0000-0000-0000-000000000000",
            "httpRequest": { "clientIpAddress": "203.0.113.7", "method": "PATCH" },
            "resourceProvider": "Microsoft.Storage",
            "resourceUri": "/subscriptions/00000000-0000-0000-0000-000000000001/resourceGroups/rg-test/providers/Microsoft.Storage/storageAccounts/st1",
            "operationName": "Microsoft.Storage/storageAccounts/write",
            "status": "Succeeded",
            "subscriptionId": "00000000-0000-0000-0000-000000000001",
            "tenantId": "00000000-0000-0000-0000-000000000002"
          },
          "dataVersion": "2",
          "metadataVersion": "1",
          "eventTime": "2026-12-05T07:40:12.1234567Z",
          "topic": "/subscriptions/00000000-0000-0000-0000-000000000001/resourceGroups/rg-test"
        }
        """;

    [TestMethod]
    public void ReadsTheFieldsThePlatformKeeps()
    {
        var change = ResourceEventParser.TryParse(BinaryData.FromString(WriteEvent));

        Assert.IsNotNull(change);
        Assert.AreEqual("/subscriptions/00000000-0000-0000-0000-000000000001/resourceGroups/rg-test", change.EventSource);
        Assert.AreEqual("5f0c7d2e-1111-2222-3333-444455556666", change.EventId);
        Assert.AreEqual("Microsoft.Resources.ResourceWriteSuccess", change.EventType);
        Assert.AreEqual("Microsoft.Storage/storageAccounts/write", change.OperationName);
        Assert.AreEqual("Succeeded", change.Status);
        Assert.AreEqual(new DateTimeOffset(2026, 12, 5, 7, 40, 12, TimeSpan.Zero).AddTicks(1234567), change.OccurredAt);
        Assert.AreEqual(Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"), change.CallerPrincipalId);
        Assert.AreEqual("User", change.CallerPrincipalType);
    }

    [TestMethod]
    public void NeverKeepsNamesEmailOrIpAddress()
    {
        var change = ResourceEventParser.TryParse(BinaryData.FromString(WriteEvent));

        var kept = change!.ToString();
        Assert.IsFalse(kept.Contains("Fake Person", StringComparison.Ordinal));
        Assert.IsFalse(kept.Contains("fake@example.test", StringComparison.Ordinal));
        Assert.IsFalse(kept.Contains("203.0.113.7", StringComparison.Ordinal));
    }

    [TestMethod]
    [DataRow("not json")]
    [DataRow("[]")]
    [DataRow("""{"eventType":"Microsoft.Storage.BlobCreated","id":"x","topic":"t","eventTime":"2026-12-05T00:00:00Z","data":{}}""")]
    [DataRow("""{"eventType":"Microsoft.Resources.ResourceWriteSuccess","id":"x","topic":"t","eventTime":"2026-12-05T00:00:00Z"}""")]
    [DataRow("""{"eventType":"Microsoft.Resources.ResourceWriteSuccess","topic":"t","eventTime":"2026-12-05T00:00:00Z","data":{"operationName":"o","resourceUri":"r","status":"s"}}""")]
    [DataRow("""{"eventType":"Microsoft.Resources.ResourceWriteSuccess","id":"x","topic":"t","eventTime":"yesterday","data":{"operationName":"o","resourceUri":"r","status":"s"}}""")]
    public void AnythingElseIsNotARecognisedChange(string body)
    {
        Assert.IsNull(ResourceEventParser.TryParse(BinaryData.FromString(body)));
    }

    [TestMethod]
    public void ReadsTheTokenObjectIdAndNoOtherClaim()
    {
        var change = ResourceEventParser.TryParse(BinaryData.FromString(SasListing(
            """{ "name": "Fake App", "http://schemas.microsoft.com/identity/claims/objectidentifier": "11111111-1111-1111-1111-111111111111" }""")));

        Assert.IsNotNull(change);
        Assert.AreEqual(Guid.Parse("11111111-1111-1111-1111-111111111111"), change.CallerObjectId);
        Assert.IsFalse(change.ToString().Contains("Fake App", StringComparison.Ordinal));
    }

    [TestMethod]
    [DataRow("""{ "name": "Fake App" }""")]
    [DataRow("""[]""")]
    public void NoObjectIdClaimLeavesTheObjectIdEmpty(string claims)
    {
        var change = ResourceEventParser.TryParse(BinaryData.FromString(SasListing(claims)));

        Assert.IsNotNull(change);
        Assert.IsNull(change.CallerObjectId);
    }

    [TestMethod]
    [DataRow("""{ "http://schemas.microsoft.com/identity/claims/objectidentifier": "11111111-1111-1111-1111-111111111111" }""", true)]
    [DataRow("""{ "name": "Fake App" }""", true)]
    [DataRow("""{ "http://schemas.microsoft.com/identity/claims/objectidentifier": "22222222-2222-2222-2222-222222222222" }""", false)]
    [DataRow("""{ "http://schemas.microsoft.com/identity/claims/objectidentifier": "not-a-guid" }""", false)]
    [DataRow("""{ "http://schemas.microsoft.com/identity/claims/objectidentifier": 42 }""", false)]
    public void AnObjectIdClaimThatIsNotTheDeliveryPrincipalKeepsTheEventAsSignal(string claims, bool noise)
    {
        var change = ResourceEventParser.TryParse(BinaryData.FromString(SasListing(claims)));
        var rule = new ChangeNoiseRule(Guid.Parse("11111111-1111-1111-1111-111111111111"), "stqueue");

        Assert.IsNotNull(change);
        Assert.AreEqual(noise, rule.IsNoise(change));
    }

    private static string SasListing(string claims) => $$"""
        {
          "eventType": "Microsoft.Resources.ResourceActionSuccess",
          "id": "x",
          "topic": "t",
          "eventTime": "2026-12-05T00:00:00Z",
          "data": {
            "authorization": {
              "evidence": { "principalId": "11111111-1111-1111-1111-111111111111", "principalType": "ServicePrincipal" }
            },
            "claims": {{claims}},
            "operationName": "Microsoft.Storage/storageAccounts/listAccountSas/action",
            "resourceUri": "/subscriptions/s/resourceGroups/rg/providers/Microsoft.Storage/storageAccounts/stqueue",
            "status": "Succeeded"
          }
        }
        """;

    [TestMethod]
    public void MissingEvidenceLeavesTheCallerEmpty()
    {
        const string body = """{"eventType":"Microsoft.Resources.ResourceDeleteSuccess","id":"x","topic":"t","eventTime":"2026-12-05T00:00:00Z","data":{"operationName":"o","resourceUri":"r","status":"Succeeded"}}""";

        var change = ResourceEventParser.TryParse(BinaryData.FromString(body));

        Assert.IsNotNull(change);
        Assert.IsNull(change.CallerPrincipalId);
        Assert.IsNull(change.CallerPrincipalType);
    }
}
