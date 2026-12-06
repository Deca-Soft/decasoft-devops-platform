using System.Text.RegularExpressions;

namespace Decasoft.DevOpsPlatform.ArchitectureTests;

/// <summary>
/// A scan deletes the rows whose LastScanId is lower than its own id, so InventoryScans' IDENTITY must never go back
/// (docs/17 "Database"): TRUNCATE TABLE and dropping the table reset it to the seed, CHECKIDENT RESEED can set it lower,
/// and IDENTITY_INSERT lets a row take a lower id. Table names built at run time are not seen.
/// </summary>
[TestClass]
public sealed partial class ScanIdentityTests
{
    private static readonly string[] ProductionFolders = ["src", "hosts"];

    [TestMethod]
    public void NoProductionCodeOrMigrationTruncatesOrReseedsTheScans()
    {
        var files = ProductionFiles();
        Assert.IsTrue(
            files.Any(file => file.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && File.ReadAllText(file).Contains("InventoryScans", StringComparison.Ordinal)),
            "The migration that creates InventoryScans was not found.");

        var offenders = files
            .Where(file => GoesBack(File.ReadAllText(file)))
            .Select(file => Path.GetRelativePath(UiSources.RepositoryRoot(), file))
            .ToArray();

        Assert.IsEmpty(offenders, $"Remove scans with DELETE, never TRUNCATE TABLE, DROP TABLE, DBCC CHECKIDENT or IDENTITY_INSERT; found in: {string.Join(", ", offenders)}.");
    }

    [TestMethod]
    [DataRow("migrationBuilder.Sql(\"TRUNCATE TABLE [dbo].[InventoryScans]\");")]
    [DataRow("truncate table InventoryScans")]
    [DataRow("DBCC CHECKIDENT ('dbo.InventoryScans', RESEED, 0)")]
    [DataRow("DBCC CHECKIDENT (\"InventoryScans\")")]
    [DataRow("SET IDENTITY_INSERT [InventoryScans] ON")]
    [DataRow("migrationBuilder.DropTable(\n    name: \"InventoryScans\");")]
    [DataRow("DROP TABLE IF EXISTS [dbo].[InventoryScans]")]
    public void TheCheckFindsEachWayTheIdentityGoesBack(string sql) => Assert.IsTrue(GoesBack(sql));

    [TestMethod]
    [DataRow("DELETE FROM [InventoryScans] WHERE [StartedAtUtc] < @cutoff")]
    [DataRow("TRUNCATE TABLE [InventoryItems]; SELECT * FROM [InventoryScans]")]
    [DataRow("migrationBuilder.DropTable(name: \"InventoryItems\");\nmigrationBuilder.DropTable(name: \"InventoryScans\");")]
    public void TheCheckLeavesDeleteAndOtherTablesAlone(string sql) => Assert.IsFalse(GoesBack(sql));

    // Dropping the scans together with the rows (the Inventory migration's Down) leaves no LastScanId to compare with.
    private static bool GoesBack(string text) =>
        IdentityGoesBack().IsMatch(text) || (DropsScans().IsMatch(text) && !DropsItems().IsMatch(text));

    [GeneratedRegex(@"\b(DROP\s+TABLE|DropTable)\b[^;]{0,200}?\bInventoryScans\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DropsScans();

    [GeneratedRegex(@"\b(DROP\s+TABLE|DropTable)\b[^;]{0,200}?\bInventoryItems\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DropsItems();

    [GeneratedRegex(@"\b(TRUNCATE\s+TABLE|CHECKIDENT|IDENTITY_INSERT)\b[^;]{0,200}?\bInventoryScans\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex IdentityGoesBack();

    private static List<string> ProductionFiles()
    {
        var root = UiSources.RepositoryRoot();
        var separator = Path.DirectorySeparatorChar;
        return [.. ProductionFolders
            .SelectMany(folder => Directory.EnumerateFiles(Path.Combine(root, folder), "*.*", SearchOption.AllDirectories))
            .Where(file => file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".sql", StringComparison.OrdinalIgnoreCase))
            .Where(file => !file.Contains($"{separator}obj{separator}", StringComparison.Ordinal) && !file.Contains($"{separator}bin{separator}", StringComparison.Ordinal))];
    }
}
