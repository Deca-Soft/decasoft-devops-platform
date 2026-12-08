using System.Reflection;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.AuthenticatedEncryption.ConfigurationModel;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.Hosts.Web;

internal static class DataProtectionGuard
{
    private const string TestingEnvironment = TestAuthenticationGuard.TestingEnvironment;

    private static readonly Assembly DataProtection = typeof(KeyManagementOptions).Assembly;

    private static readonly Assembly[] DataProtectionServices = [DataProtection, typeof(IDataProtectionProvider).Assembly];

    public static void ThrowIfReplaced(IServiceProvider services, IServiceCollection registrations)
    {
        // A factory is accepted only when Data Protection declares it: an instance would carry keys or settings chosen by its caller.
        foreach (var registration in registrations.Where(descriptor => DataProtectionServices.Contains(descriptor.ServiceType.Assembly)))
        {
            if (TestAuthenticationGuard.DeclaredBy(registration) != DataProtection)
            {
                throw new InvalidOperationException(
                    $"{registration.ServiceType.Name} is registered as {TestAuthenticationGuard.Describe(registration)}, not by ASP.NET Core Data Protection, "
                    + $"and is refused outside the '{TestingEnvironment}' environment.");
            }
        }

        var keys = services.GetRequiredService<IOptions<KeyManagementOptions>>().Value;
        ThrowIfNotDataProtection(nameof(KeyManagementOptions.XmlRepository), keys.XmlRepository);
        ThrowIfNotDataProtection(nameof(KeyManagementOptions.XmlEncryptor), keys.XmlEncryptor);
        foreach (var factory in keys.AuthenticatedEncryptorFactories)
        {
            ThrowIfNotDataProtection(nameof(KeyManagementOptions.AuthenticatedEncryptorFactories), factory);
        }

        // The app sets no algorithm, so anything but Data Protection's default would choose how every new key encrypts.
        var defaultAlgorithm = new AuthenticatedEncryptorConfiguration();
        if (keys.AuthenticatedEncryptorConfiguration is not AuthenticatedEncryptorConfiguration algorithm
            || algorithm.GetType() != typeof(AuthenticatedEncryptorConfiguration)
            || algorithm.EncryptionAlgorithm != defaultAlgorithm.EncryptionAlgorithm
            || algorithm.ValidationAlgorithm != defaultAlgorithm.ValidationAlgorithm)
        {
            throw new InvalidOperationException(
                $"KeyManagementOptions.AuthenticatedEncryptorConfiguration is not Data Protection's default "
                + $"({defaultAlgorithm.EncryptionAlgorithm}, {defaultAlgorithm.ValidationAlgorithm}), and is refused outside the '{TestingEnvironment}' environment.");
        }
    }

    private static void ThrowIfNotDataProtection(string setting, object? value)
    {
        if (value is not null && value.GetType().Assembly != DataProtection)
        {
            throw new InvalidOperationException(
                $"KeyManagementOptions.{setting} is {value.GetType().FullName}, not from ASP.NET Core Data Protection, "
                + $"and is refused outside the '{TestingEnvironment}' environment.");
        }
    }
}
