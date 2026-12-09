using System.Security.Cryptography;
using System.Text;

namespace Decasoft.DevOpsPlatform.Domain.Reviews;

/// <summary>What makes two findings the same: code, field and normalized value. An answer carries to a later version's finding with the same subject.</summary>
public static class ReviewSubject
{
    public static byte[] Hash(string code, string field, string normalizedValue)
    {
        ArgumentNullException.ThrowIfNull(code);
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(normalizedValue);
        return SHA256.HashData(Encoding.UTF8.GetBytes($"{code.Length}:{code}|{field.Length}:{field}|{normalizedValue}"));
    }
}
