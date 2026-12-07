using System.Globalization;
using System.Text;
using Decasoft.DevOpsPlatform.Application.Secrets;
using Decasoft.DevOpsPlatform.UnitTests.Blueprints;

namespace Decasoft.DevOpsPlatform.UnitTests;

[TestClass]
public sealed class InvisibleCharacterGuardTests
{
    private static readonly string[] SourceFolders = ["src", "hosts", "tests"];

    [TestMethod]
    public void NoSourceHoldsARawInvisibleCharacter()
    {
        var root = BlueprintFiles.RepositoryRoot();

        var found = SourceFolders.SelectMany(folder => RawInvisibleCharacters(Path.Combine(root, folder))).ToList();

        Assert.IsEmpty(found, string.Join(", ", found));
    }

    [TestMethod]
    public void EachRawInvisibleCharacterIsFoundButNotALeadingByteOrderMark()
    {
        var folder = Directory.CreateTempSubdirectory("invisible-guard-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "Escaped.cs"), "var space = \"\\u200B\";\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            File.WriteAllText(Path.Combine(folder, "Raw.cs"), "// first\nvar a = \"x\u200By\";\nvar b = \"\u2060\u00AD\";\nvar c = \"\uFEFF\";\n// \u202ETrojan Source\u2066\n// \u200Eleft to right, a tag \uDB40\uDC41\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.WriteAllText(Path.Combine(folder, "Page.razor"), "<p>a\u200Bb</p>\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            File.WriteAllText(Path.Combine(folder, "Notes.txt"), "\u200B");
            Directory.CreateDirectory(Path.Combine(folder, "obj"));
            File.WriteAllText(Path.Combine(folder, "obj", "Generated.cs"), "\u200B");

            var found = RawInvisibleCharacters(folder);

            Assert.AreEqual(
                "Page.razor:1 U+200B, Raw.cs:2 U+200B, Raw.cs:3 U+2060, Raw.cs:3 U+00AD, Raw.cs:4 U+FEFF, Raw.cs:5 U+202E, Raw.cs:5 U+2066, Raw.cs:6 U+200E, Raw.cs:6 U+E0041",
                string.Join(", ", found));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // File.ReadAllText drops a leading byte order mark, so any U+FEFF left in the text is one written into the code.
    private static List<string> RawInvisibleCharacters(string folder)
    {
        var found = new List<string>();
        var sources = Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(folder, "*.razor", SearchOption.AllDirectories))
            .Order(StringComparer.Ordinal);
        foreach (var path in sources)
        {
            var relative = Path.GetRelativePath(folder, path);
            if (relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(part => part is "bin" or "obj"))
            {
                continue;
            }

            var lines = File.ReadAllText(path).Split('\n');
            for (var line = 0; line < lines.Length; line++)
            {
                found.AddRange(lines[line].EnumerateRunes().Where(rune => ReadableText.IsInvisible(rune.Value))
                    .Select(rune => string.Create(CultureInfo.InvariantCulture, $"{relative}:{line + 1} U+{rune.Value:X4}")));
            }
        }

        return found;
    }
}
