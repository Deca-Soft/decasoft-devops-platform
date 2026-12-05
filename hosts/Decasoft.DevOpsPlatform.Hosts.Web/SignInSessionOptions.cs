using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.Hosts.Web;

internal sealed class SignInSessionOptions
{
    public const string SectionName = "Session";

    /// <summary>Fixed from sign-in, never sliding: an open circuit can't renew the cookie, so both end together.</summary>
    public TimeSpan Lifetime { get; set; } = TimeSpan.FromHours(8);

    public TimeSpan RevalidationInterval { get; set; } = TimeSpan.FromMinutes(1);
}

internal sealed class SignInSessionOptionsValidator : IValidateOptions<SignInSessionOptions>
{
    public ValidateOptionsResult Validate(string? name, SignInSessionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var failures = new List<string>();
        if (options.Lifetime <= TimeSpan.Zero)
        {
            failures.Add("Session:Lifetime must be positive.");
        }

        if (options.RevalidationInterval <= TimeSpan.Zero || options.RevalidationInterval >= options.Lifetime)
        {
            failures.Add("Session:RevalidationInterval must be positive and shorter than Session:Lifetime.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
