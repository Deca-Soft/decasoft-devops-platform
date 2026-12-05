namespace Decasoft.DevOpsPlatform.Tools.LocalOidc;

public sealed class Program
{
    private Program()
    {
    }

    public static async Task Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        if (!builder.Environment.IsDevelopment())
        {
            throw new InvalidOperationException("The local OpenID Connect provider signs anyone in as anyone; it runs only in Development.");
        }

        var settings = LocalOidcSettings.Read(builder.Configuration);
        builder.Services.AddSingleton(settings);
        builder.Services.AddSingleton(TimeProvider.System);
        // Singletons: the key and the issued codes live as long as the provider; a restart forgets both.
        builder.Services.AddSingleton<TokenSigner>();
        builder.Services.AddSingleton<AuthorizationCodes>();

        var app = builder.Build();
        app.MapLocalOidcEndpoints(settings.TenantId);
        await app.RunAsync();
    }
}
