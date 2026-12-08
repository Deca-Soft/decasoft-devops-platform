namespace Decasoft.DevOpsPlatform.Infrastructure.Claude;

/// <summary>The chat's fixed system prompt (docs/23 §8): English text, versioned through the prompt version, never edited in place.</summary>
public static class ChatPrompt
{
    public static string SystemPrompt { get; } = Load();

    private static string Load()
    {
        using var stream = typeof(ChatPrompt).Assembly.GetManifestResourceStream("Decasoft.DevOpsPlatform.Infrastructure.Claude.Prompts.chat-system-prompt.md")
            ?? throw new InvalidOperationException("The chat system prompt is missing from the assembly.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }
}
