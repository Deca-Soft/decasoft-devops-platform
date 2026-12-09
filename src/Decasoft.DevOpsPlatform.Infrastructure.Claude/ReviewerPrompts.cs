using System.Text;
using Decasoft.DevOpsPlatform.Application.Reviews;
using Decasoft.DevOpsPlatform.Domain.Reviews;

namespace Decasoft.DevOpsPlatform.Infrastructure.Claude;

/// <summary>
/// The submit check's reviewer prompts (docs/23 §4.4; docs/09 §1): the shared rules, then the role's own part. Each changes
/// only with a red-team run (docs/09 §2), and its prompt version is the hash the Agents host computes over it.
/// </summary>
public static class ReviewerPrompts
{
    /// <summary>System prompt plus output schema, in UTF-8 bytes; above it the Agents host refuses to start, so the cost bound holds.</summary>
    public const int MaxPromptBytes = 8_192;

    private const string Prefix = "Decasoft.DevOpsPlatform.Infrastructure.Claude.Prompts.Reviewers.";

    private static readonly string Rules = Load("review-rules.md");

    private static readonly Dictionary<ReviewerRole, string> Prompts = ReviewerRoles.All.ToDictionary(r => r, r => $"{Rules}\n{Load(FileName(r))}");

    public static string SystemPrompt(ReviewerRole role) => Prompts[role];

    public static int PromptBytes(ReviewerRole role) => Encoding.UTF8.GetByteCount(SystemPrompt(role)) + Encoding.UTF8.GetByteCount(ReviewOutputSchema.Json);

    private static string FileName(ReviewerRole role) =>
        $"review-{(role.Side() == ReviewSide.Requester ? "requester" : "approver")}-{role.Step()}.md";

    private static string Load(string name)
    {
        using var stream = typeof(ReviewerPrompts).Assembly.GetManifestResourceStream(Prefix + name)
            ?? throw new InvalidOperationException($"The reviewer prompt {name} is missing from the assembly.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }
}
