using System.Security.Claims;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.WebTests;

/// <summary>
/// A circuit's DI scope from the host's real registrations, given its user the way Blazor gives it the connecting
/// request's user (IHostEnvironmentAuthenticationStateProvider). No SignalR connection is opened.
/// </summary>
internal sealed class TestCircuit : IAsyncDisposable
{
    private readonly AsyncServiceScope _scope;

    private TestCircuit(AsyncServiceScope scope)
    {
        _scope = scope;
        Authentication = scope.ServiceProvider.GetRequiredService<AuthenticationStateProvider>();
        Runner = scope.ServiceProvider.GetRequiredService<IOperationRunner>();
    }

    public AuthenticationStateProvider Authentication { get; }

    public IOperationRunner Runner { get; }

    public IServiceProvider Services => _scope.ServiceProvider;

    public static TestCircuit Open(IServiceProvider services, ClaimsPrincipal user)
    {
        var circuit = new TestCircuit(services.CreateAsyncScope());
        ((IHostEnvironmentAuthenticationStateProvider)circuit.Authentication)
            .SetAuthenticationState(Task.FromResult(new AuthenticationState(user)));
        return circuit;
    }

    /// <summary>
    /// Signs in through the real callback and opens a circuit for that session. <paramref name="withoutRoles"/> drops the
    /// role claims from the circuit's copy only: no sign-in issues a session without an app role.
    /// </summary>
    public static async Task<TestCircuit> SignInAndOpenAsync(WebHostFactory factory, CancellationToken cancellationToken, bool withoutRoles = false)
    {
        using var client = factory.CreateHttpsClient();
        await EntraSignIn.SignInThroughTheCallbackAsync(client, cancellationToken);
        var user = await EntraSignIn.ReadSessionUserAsync(client, cancellationToken);
        if (withoutRoles)
        {
            var identity = (ClaimsIdentity)user.Identity!;
            foreach (var role in identity.FindAll("roles").ToList())
            {
                identity.RemoveClaim(role);
            }
        }

        return Open(factory.Services, user);
    }

    public Task<SeenUser> RunReadingTheCurrentUserAsync(CancellationToken cancellationToken) =>
        Runner.RunAsync<ICurrentUser, SeenUser>((user, _) => Task.FromResult(new SeenUser(user.UserId, user.ObjectId, [.. user.Roles])), cancellationToken);

    public ValueTask DisposeAsync() => _scope.DisposeAsync();
}

internal sealed record SeenUser(int UserId, Guid ObjectId, string[] Roles);
