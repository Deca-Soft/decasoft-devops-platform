using Decasoft.DevOpsPlatform.Application.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Blueprints;

namespace Decasoft.DevOpsPlatform.UnitTests.Blueprints;

[TestClass]
public sealed class BlueprintParameterValidatorTests
{
    [TestMethod]
    [DataRow("abc")]
    [DataRow("stbilling01")]
    [DataRow("abcdefghijklmnopqrstuvwx")]
    public void AValidAccountNameAndSkuHaveNoErrors(string accountName)
    {
        var errors = Validate(accountName, "Standard_ZRS");

        Assert.IsEmpty(errors);
    }

    // Each of these reaching a parameter file or a shell unvalidated is the injection of docs/12 §7.
    [TestMethod]
    [DataRow("stbilling\"x", DisplayName = "a double quote")]
    [DataRow("st$(whoami)", DisplayName = "a command substitution")]
    [DataRow("st`whoami`", DisplayName = "a backtick")]
    [DataRow("stbilling;rm", DisplayName = "a semicolon")]
    [DataRow("st\u200Bbilling", DisplayName = "a zero-width space (Cf)")]
    [DataRow("st\u202Egnillib", DisplayName = "a right-to-left override (Cf)")]
    [DataRow("stbilling\u2060", DisplayName = "a trailing word joiner (Cf)")]
    [DataRow("\uFEFFstbilling", DisplayName = "a leading byte order mark (Cf)")]
    [DataRow("stBilling", DisplayName = "an upper-case letter")]
    [DataRow("st-billing", DisplayName = "a hyphen")]
    [DataRow(" stbilling", DisplayName = "a leading space, never trimmed")]
    [DataRow("stbilling\n", DisplayName = "a trailing new line, never trimmed")]
    [DataRow("stbillíng", DisplayName = "a letter outside ASCII")]
    public void AHostileAccountNameIsRefusedForItsCharacters(string accountName)
    {
        var error = Assert.ContainsSingle(Validate(accountName, "Standard_LRS"));

        Assert.AreEqual(new BlueprintParameterError("accountName", BlueprintErrorCodes.ParameterCharacters), error);
    }

    [TestMethod]
    [DataRow("abcdefghijklmnopqrstuvwxy", DisplayName = "25 characters")]
    [DataRow("ab", DisplayName = "2 characters")]
    [DataRow("", DisplayName = "empty")]
    public void AnAccountNameOutsideTheLengthRangeIsRefused(string accountName)
    {
        var error = Assert.ContainsSingle(Validate(accountName, "Standard_LRS"));

        Assert.AreEqual(new BlueprintParameterError("accountName", BlueprintErrorCodes.ParameterLength), error);
    }

    [TestMethod]
    [DataRow("Standard_GRS")]
    [DataRow("standard_lrs")]
    [DataRow("LRS")]
    [DataRow("Standard_LRS ")]
    public void ASkuOutsideTheClosedListIsRefused(string sku)
    {
        var error = Assert.ContainsSingle(Validate("stbilling", sku));

        Assert.AreEqual(new BlueprintParameterError("sku", BlueprintErrorCodes.ParameterNotAllowed), error);
    }

    [TestMethod]
    public void EveryFieldErrorIsReturnedAtOnce()
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["accountName"] = "st;x",
            ["owner"] = "someone",
        };

        var errors = BlueprintParameterValidator.Validate(BlueprintRegistry.StoragePrivate, values);

        CollectionAssert.AreEquivalent(
            new[]
            {
                new BlueprintParameterError("accountName", BlueprintErrorCodes.ParameterCharacters),
                new BlueprintParameterError("sku", BlueprintErrorCodes.ParameterMissing),
                new BlueprintParameterError("owner", BlueprintErrorCodes.ParameterUnknown),
            },
            errors.ToArray());
    }

    [TestMethod]
    public void ANullValueIsMissing()
    {
        var errors = Validate(accountName: null, sku: null);

        CollectionAssert.AreEquivalent(
            new[]
            {
                new BlueprintParameterError("accountName", BlueprintErrorCodes.ParameterMissing),
                new BlueprintParameterError("sku", BlueprintErrorCodes.ParameterMissing),
            },
            errors.ToArray());
    }

    // The platform fills these from its own data; a requester value for one would decide a tag.
    [TestMethod]
    [DataRow(PlatformParameters.ProjectKey)]
    [DataRow(PlatformParameters.EnvironmentName)]
    [DataRow(PlatformParameters.RequestId)]
    public void ARequesterCannotSetAPlatformParameter(string name)
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["accountName"] = "stbilling",
            ["sku"] = "Standard_LRS",
            [name] = "billing",
        };

        var error = Assert.ContainsSingle(BlueprintParameterValidator.Validate(BlueprintRegistry.StoragePrivate, values));

        Assert.AreEqual(new BlueprintParameterError(name, BlueprintErrorCodes.ParameterUnknown), error);
    }

    [TestMethod]
    public void FieldNamesCompareExactly()
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["AccountName"] = "stbilling",
            ["sku"] = "Standard_LRS",
        };

        var errors = BlueprintParameterValidator.Validate(BlueprintRegistry.StoragePrivate, values);

        CollectionAssert.AreEquivalent(
            new[]
            {
                new BlueprintParameterError("accountName", BlueprintErrorCodes.ParameterMissing),
                new BlueprintParameterError("AccountName", BlueprintErrorCodes.ParameterUnknown),
            },
            errors.ToArray());
    }

    private static IReadOnlyList<BlueprintParameterError> Validate(string? accountName, string? sku) =>
        BlueprintParameterValidator.Validate(
            BlueprintRegistry.StoragePrivate,
            new Dictionary<string, string?>(StringComparer.Ordinal) { ["accountName"] = accountName, ["sku"] = sku });
}
