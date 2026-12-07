using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.ML.Tokenizers;

namespace Decasoft.DevOpsPlatform.Tools.SecretClassifierProbe;

public sealed record ModelCard(
    string Name,
    string Tokenizer,
    string TokenizerFile,
    string? MergesFile,
    string? AddedTokensFile,
    int ClsId,
    int SepId,
    int MaxLength);

internal sealed partial class ModelTokenizer(Func<string, IReadOnlyList<int>> encode, ModelCard card)
{
    public static ModelTokenizer Load(ModelCard card, string directory)
    {
        var file = Path.Combine(directory, card.TokenizerFile);
        switch (card.Tokenizer)
        {
            case "sentencepiece":
                {
                    using var stream = File.OpenRead(file);
                    var tokenizer = SentencePieceTokenizer.Create(stream, false, false);
                    return new(text => tokenizer.EncodeToIds(text, addBeginningOfSentence: false, addEndOfSentence: false), card);
                }

            case "sentencepiece-json":
                {
                    using var stream = File.OpenRead(file);
                    var tokenizer = SentencePieceTokenizer.CreateFromTokenizerJson(stream, false, false);
                    return new(text => tokenizer.EncodeToIds(text, addBeginningOfSentence: false, addEndOfSentence: false), card);
                }

            case "bpe-bytelevel":
                {
                    var added = card.AddedTokensFile is null
                        ? null
                        : JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(Path.Combine(directory, card.AddedTokensFile)));
                    var options = new BpeOptions(file, Path.Combine(directory, card.MergesFile!))
                    {
                        ByteLevel = true,
                        PreTokenizer = new RegexPreTokenizer(Gpt2Split(), added),
                        SpecialTokens = added,
                    };
                    var tokenizer = BpeTokenizer.Create(options);
                    return new(text => tokenizer.EncodeToIds(text), card);
                }

            default:
                throw new InvalidDataException($"Unknown tokenizer kind {card.Tokenizer}.");
        }
    }

    public IReadOnlyList<int> Encode(string text) => encode(text);

    public List<long[]> Chunks(IReadOnlyList<int> ids)
    {
        var room = card.MaxLength - 2;
        var chunks = new List<long[]>();
        for (var start = 0; start < Math.Max(ids.Count, 1); start += room)
        {
            var length = Math.Min(room, ids.Count - start);
            var chunk = new long[length + 2];
            chunk[0] = card.ClsId;
            for (var index = 0; index < length; index++)
            {
                chunk[index + 1] = ids[start + index];
            }

            chunk[^1] = card.SepId;
            chunks.Add(chunk);
        }

        return chunks;
    }

    // The GPT-2 split that byte-level BPE tokenizers (ModernBERT's included) apply before merging.
    [GeneratedRegex(@"'s|'t|'re|'ve|'m|'ll|'d| ?\p{L}+| ?\p{N}+| ?[^\s\p{L}\p{N}]+|\s+(?!\S)|\s+")]
    private static partial Regex Gpt2Split();
}
