using System.Runtime.CompilerServices;
using System.Security.Claims;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Users;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server.Circuits;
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

    /// <summary>As Blazor opens a circuit: the user first, then the host's circuit handlers, before anything renders.</summary>
    public static async Task<TestCircuit> OpenAsync(IServiceProvider services, ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        var circuit = new TestCircuit(services.CreateAsyncScope());
        circuit.Reconnect(user);
        // Circuit has no public constructor, and the host's handlers never read it.
        var blazorCircuit = (Circuit)RuntimeHelpers.GetUninitializedObject(typeof(Circuit));
        foreach (var handler in circuit.Services.GetServices<CircuitHandler>().Where(handler => handler.GetType().Assembly == typeof(Program).Assembly))
        {
            await handler.OnCircuitOpenedAsync(blazorCircuit, cancellationToken);
        }

        return circuit;
    }

    /// <summary>As Blazor gives a circuit the user of its connection, at start and again when it reconnects.</summary>
    public void Reconnect(ClaimsPrincipal user) =>
        ((IHostEnvironmentAuthenticationStateProvider)Authentication).SetAuthenticationState(Task.FromResult(new AuthenticationState(user)));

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

        return await OpenAsync(factory.Services, user, cancellationToken);
    }

    /// <summary>Stamps the user's row the way a sign-out does, but tells no circuit, as when the push is missed.</summary>
    public static async Task RevokeWithoutPushAsync(IServiceProvider services, int userId, CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        var user = await scope.ServiceProvider.GetRequiredService<IUserRepository>().GetForUpdateAsync(userId, cancellationToken);
        user!.RevokeSessions(scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow());
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveAsync(cancellationToken);
    }

    public Task<SeenUser> RunReadingTheCurrentUserAsync(CancellationToken cancellationToken) =>
        Runner.RunAsync<ICurrentUser, SeenUser>((user, _) => Task.FromResult(new SeenUser(user.UserId, user.ObjectId, [.. user.Roles])), cancellationToken);

    public ValueTask DisposeAsync() => _scope.DisposeAsync();
}

internal sealed record SeenUser(int UserId, Guid ObjectId, string[] Roles);
