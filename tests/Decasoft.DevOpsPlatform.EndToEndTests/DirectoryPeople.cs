using System.Collections.Concurrent;
using Decasoft.DevOpsPlatform.Application.Security;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

/// <summary>Stands in for the Entra ID people search: answers from a fixed list, or fails as Graph does when it can't be reached.</summary>
internal sealed class DirectoryPeople : IEntraPeopleSearch
{
    public static readonly EntraPerson AnaTorres = new(Guid.Parse("20000000-0000-0000-0000-000000000001"), "Ana Torres", "ana.torres@contoso.example", "ana.torres@contoso.example");
    public static readonly EntraPerson AnahiRuiz = new(Guid.Parse("20000000-0000-0000-0000-000000000002"), "Anahí Ruiz", null, "anahi.ruiz@contoso.example");
    public static readonly EntraPerson BrunoDiaz = new(Guid.Parse("20000000-0000-0000-0000-000000000003"), "Bruno Díaz", "bruno.diaz@contoso.example", "bruno.diaz@contoso.example");

    private static readonly EntraPerson[] People = [AnaTorres, AnahiRuiz, BrunoDiaz];

    public ConcurrentQueue<string> Terms { get; } = new();

    public bool Unavailable { get; set; }

    public Task<IReadOnlyList<EntraPerson>> SearchAsync(string term, CancellationToken cancellationToken)
    {
        Terms.Enqueue(term);
        if (Unavailable)
        {
            return Task.FromException<IReadOnlyList<EntraPerson>>(new EntraDirectoryException(EntraDirectoryFailure.ErrorStatus, 503));
        }

        return Task.FromResult<IReadOnlyList<EntraPerson>>([.. People.Where(person =>
            new[] { person.DisplayName, person.Mail, person.UserPrincipalName }.Any(text => text?.Contains(term, StringComparison.OrdinalIgnoreCase) == true))]);
    }
}
