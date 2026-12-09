using Decasoft.DevOpsPlatform.Application.Secrets;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Settings;

namespace Decasoft.DevOpsPlatform.Application.Settings;

/// <param name="Version">0 while the setting has never been changed and holds its default.</param>
public sealed record SettingDto<T>(T Value, int Version, DateTimeOffset? ChangedAtUtc);

/// <param name="CommandKey">Created by the page once per click: a retry of the same command does nothing twice.</param>
/// <param name="ExpectedVersion">The version the Admin read; 0 for a setting still at its default.</param>
public sealed record ChangeSettingCommand<T>(SettingDefinition<T> Setting, Guid CommandKey, int ExpectedVersion, T Value, string? Reason)
    where T : notnull;

/// <summary>
/// The Admin's platform settings (docs/10 "The settings store"): read by Admin only; every change demanded through the Entra
/// check, carrying the version it was read at, its command key and a reason the audit ledger keeps.
/// </summary>
public sealed class PlatformSettings(SettingStore store, IAuthorizer authorizer, IActionGuard guard, ICurrentUser user, ISecretScanner secrets)
{
    public const int ReasonMaxLength = 500;

    public async Task<SettingDto<T>> GetAsync<T>(SettingDefinition<T> setting, CancellationToken cancellationToken)
        where T : notnull
    {
        authorizer.Demand(AppAction.ReadPlatformSettings);
        var state = await store.ReadAsync(setting, cancellationToken).ConfigureAwait(false);
        return new SettingDto<T>(state.Value, state.Version, state.ChangedAtUtc);
    }

    /// <summary>Every change asks a step-up verification for that setting (DOP-43, DOP-170; docs/12 "Sign-in and step-up verification").</summary>
    public async Task<SettingWriteOutcome> ChangeAsync<T>(ChangeSettingCommand<T> command, CancellationToken cancellationToken)
        where T : notnull
    {
        await guard.DemandAsync(AppAction.ChangePlatformSettings, StepUpFor(command), cancellationToken).ConfigureAwait(false);
        return await store.WriteAsync(
            new SettingWrite<T>(command.Setting, command.CommandKey, user.UserId, command.ExpectedVersion, command.Value, Reason(command.Reason)),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>What the Admin verifies for: this setting, so the verification changes no other one.</summary>
    public static StepUpSubject StepUpFor<T>(ChangeSettingCommand<T> command)
        where T : notnull
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(command.Setting);
        return StepUpSubject.Setting(command.Setting.Name);
    }

    // The audit ledger never deletes a row, so a reason that looks like a secret is refused rather than kept for good.
    private string Reason(string? reason)
    {
        var trimmed = reason?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            throw new DomainException(SettingErrorCodes.ReasonRequired, DomainErrorKind.Validation, "A setting change needs a reason.");
        }

        if (trimmed.Length > ReasonMaxLength)
        {
            throw new DomainException(SettingErrorCodes.ReasonTooLong, DomainErrorKind.Validation, $"A reason is at most {ReasonMaxLength} characters.");
        }

        new SecretScanRefusal(SettingErrorCodes.ReasonHoldsSecret, SettingErrorCodes.ReasonScanTooLong, SettingErrorCodes.ReasonScanOutOfTime)
            .Demand(secrets.Scan(trimmed), "the reason");
        return trimmed;
    }
}
