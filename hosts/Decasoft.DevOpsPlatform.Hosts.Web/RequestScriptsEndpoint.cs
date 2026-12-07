using System.Globalization;
using System.IO.Compression;
using System.Text;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Domain.Common;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Decasoft.DevOpsPlatform.Hosts.Web;

/// <summary>
/// GET /requests/{id}/download: a request's deploy.sh, deploy.ps1, template.json and params.json as one zip. The service
/// checks ReadRequests and the request's visibility and writes the download's audit entry before a byte is sent.
/// </summary>
internal static partial class RequestScriptsEndpoint
{
    public const string Pattern = "/requests/{changeRequestId:int}/download";

    // Under the app-role fallback policy, as every page; a browser link, so the key comes from the page that rendered it.
    public static IEndpointConventionBuilder MapRequestScripts(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet(Pattern, DownloadAsync);

    internal static async Task<Results<FileContentHttpResult, NotFound, ForbidHttpResult, Conflict, BadRequest>> DownloadAsync(
        int changeRequestId,
        Guid? key,
        HttpContext context,
        UserSessions sessions,
        OperationUser operationUser,
        ChangeRequestViews views,
        TimeProvider time,
        ILoggerFactory loggers)
    {
        if (key is not { } downloadKey || downloadKey == Guid.Empty)
        {
            return TypedResults.BadRequest();
        }

        // The circuit runner's sign-in, done here for this request's own scope: the service acts as this user only.
        if (SignedInUser.FromPrincipal(context.User, time.GetUtcNow()) is not { } user
            || !await sessions.IsOpenAsync(user.UserId, user.SessionIssuedAtUtc, context.RequestAborted))
        {
            return TypedResults.Forbid();
        }

        operationUser.SignIn(user);
        RequestDownloadDto download;
        try
        {
            download = await views.DownloadAsync(changeRequestId, downloadKey, context.RequestAborted);
        }
        catch (DomainException error)
        {
            var logger = loggers.CreateLogger(typeof(RequestScriptsEndpoint));
            LogRefused(logger, error.Code);
            return error.Kind switch
            {
                DomainErrorKind.NotFound => TypedResults.NotFound(),
                DomainErrorKind.Forbidden => TypedResults.Forbid(),
                _ => TypedResults.Conflict(),
            };
        }

        context.Response.Headers.CacheControl = "no-store";
        var name = string.Create(CultureInfo.InvariantCulture, $"CR-{download.ChangeRequestId}-v{download.VersionNumber}-scripts.zip");
        return TypedResults.File(Zip(download.Files, time.GetUtcNow()), "application/zip", name);
    }

    private static byte[] Zip(IReadOnlyList<Application.Deployments.DeploymentFile> files, DateTimeOffset now)
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            // Without a BOM of its own: deploy.ps1 starts with U+FEFF in its content, which Windows PowerShell 5.1 needs.
            var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            foreach (var file in files)
            {
                var entry = archive.CreateEntry(file.Name, CompressionLevel.Optimal);
                entry.LastWriteTime = now;
                using var writer = new StreamWriter(entry.Open(), encoding);
                writer.Write(file.Content);
            }
        }

        return buffer.ToArray();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "A scripts download was refused ({Code}).")]
    private static partial void LogRefused(ILogger logger, string code);
}
