namespace Decasoft.DevOpsPlatform.Infrastructure.Azure.Inventory;

/// <summary>Thin seam over the Resource Graph SDK call so the reader can be tested without Azure.</summary>
internal interface IResourceGraphClient
{
    /// <param name="subscriptionId">Null queries every subscription the identity can read.</param>
    Task<ResourceGraphResponse> QueryAsync(string query, Guid? subscriptionId, string? skipToken, CancellationToken cancellationToken);
}

/// <param name="Data">Rows as a JSON array of objects (result format <c>objectArray</c>).</param>
internal sealed record ResourceGraphResponse(BinaryData Data, string? SkipToken, long TotalRecords, bool ResultTruncated);
