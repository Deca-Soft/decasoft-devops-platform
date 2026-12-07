using System.Globalization;
using System.Text;
using Decasoft.DevOpsPlatform.UnitTests.Blueprints;

namespace Decasoft.DevOpsPlatform.UnitTests;

[TestClass]
public sealed class InvisibleCharacterGuardTests
{
    private static readonly char[] Invisible =
    [
        '\u200B', '\u2060', '\u00AD', '\uFEFF',
        '\u202A', '\u202B', '\u202C', '\u202D', '\u202E', '\u2066', '\u2067', '\u2068', '\u2069',
    ];

    [TestMethod]
    public void NoTestSourceHoldsARawInvisibleCharacter()
    {
        var found = RawInvisibleCharacters(Path.Combine(BlueprintFiles.RepositoryRoot(), "tests"));

        Assert.IsEmpty(found, string.Join(", ", found));
    }

    [TestMethod]
    public void EachRawInvisibleCharacterIsFoundButNotALeadingByteOrderMark()
    {
        var folder = Directory.CreateTempSubdirectory("invisible-guard-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "Escaped.cs"), "var space = \"\\u200B\";\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            File.WriteAllText(Path.Combine(folder, "Raw.cs"), "// first\nvar a = \"x\u200By\";\nvar b = \"\u2060\u00AD\";\nvar c = \"\uFEFF\";\n// \u202ETrojan Source\u2066\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.WriteAllText(Path.Combine(folder, "Notes.txt"), "\u200B");
            Directory.CreateDirectory(Path.Combine(folder, "obj"));
            File.WriteAllText(Path.Combine(folder, "obj", "Generated.cs"), "\u200B");

            var found = RawInvisibleCharacters(folder);

            Assert.AreEqual("Raw.cs:2 U+200B, Raw.cs:3 U+2060, Raw.cs:3 U+00AD, Raw.cs:4 U+FEFF, Raw.cs:5 U+202E, Raw.cs:5 U+2066", string.Join(", ", found));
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
        foreach (var path in Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            var relative = Path.GetRelativePath(folder, path);
            if (relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(part => part is "bin" or "obj"))
            {
                continue;
            }

            var lines = File.ReadAllText(path).Split('\n');
            for (var line = 0; line < lines.Length; line++)
            {
                found.AddRange(lines[line].Where(character => Invisible.Contains(character))
                    .Select(character => string.Create(CultureInfo.InvariantCulture, $"{relative}:{line + 1} U+{(int)character:X4}")));
            }
        }

        return found;
    }
}
