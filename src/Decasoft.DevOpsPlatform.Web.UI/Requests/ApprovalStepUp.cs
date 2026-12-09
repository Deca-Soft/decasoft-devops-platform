using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Security;
using Microsoft.AspNetCore.Components;

namespace Decasoft.DevOpsPlatform.Web.UI.Requests;

/// <summary>
/// The request page's side of the step-up verification Approve asks for (DOP-43, docs/12 "Sign-in and step-up verification"):
/// where the page sends the approver when the server asks for one, and what it does when Microsoft sends them back. The server
/// checks the verification; the page only knows the approver came back.
/// </summary>
internal sealed class ApprovalStepUp(NavigationManager navigation)
{
    public const string FirstAsk = "Without a verification for this approval in the last five minutes, you sign in again at Microsoft with your second factor first.";
    public const string Back = "You're back from Microsoft. Confirm to approve.";
    public const string Failed = "The verification with Microsoft didn't finish, or signed in another account, so nothing was done. Press the button again to try again.";
    public const string RunBack = "You're back from Microsoft. Confirm to run.";

    private bool outcomeRead;
    private bool resume;
    private bool loaded;
    private string? pendingPath;

    /// <summary>Set when Microsoft reported no second factor: the page offers to verify again and leaves only when asked to.</summary>
    public string? VerifyAgainPath { get; private set; }

    public void ClearVerifyAgain() => VerifyAgainPath = null;

    /// <summary>
    /// Called whenever the page starts showing a request. Only the first reads the outcome: the inbox may show another request
    /// after it. The outcome then leaves the address, so a reload repeats nothing.
    /// </summary>
    /// <returns>The failure to show, or null.</returns>
    public string? StartRequest(string? outcome)
    {
        resume = false;
        loaded = false;
        VerifyAgainPath = null;
        if (outcomeRead)
        {
            return null;
        }

        outcomeRead = true;
        if (outcome is null)
        {
            return null;
        }

        navigation.NavigateTo(navigation.GetUriWithQueryParameter(StepUpLink.OutcomeParameter, (string?)null), replace: true);
        resume = outcome == StepUpLink.Verified;
        return outcome == StepUpLink.Failed ? Failed : null;
    }

    public void Loaded() => loaded = true;

    /// <returns>Whether to open Approve again: once, at the first render after the request loaded, whatever it shows.</returns>
    public bool TakeResume()
    {
        if (!loaded)
        {
            return false;
        }

        var taken = resume;
        resume = false;
        loaded = false;
        return taken;
    }

    public void Begin(DecideRequestCommand command) => Begin(AppAction.ApproveRequest, ChangeRequestApprovals.StepUpFor(command));

    /// <summary>The command about to be sent asks a verification for this action and subject: Run (DOP-170) as Approve does.</summary>
    public void Begin(AppAction action, StepUpSubject subject)
    {
        // The page's own address without the last outcome, which the web host adds again on the way back.
        var returnPath = "/" + navigation.ToBaseRelativePath(navigation.GetUriWithQueryParameter(StepUpLink.OutcomeParameter, (string?)null));
        pendingPath = StepUpLink.For(action, subject, returnPath);
    }

    public void End() => pendingPath = null;

    /// <returns>
    /// Whether the refusal was about the verification: the page closes its dialog, and for a missing second factor offers
    /// <see cref="VerifyAgain"/>.
    /// </returns>
    public bool TryHandle(string code)
    {
        if (pendingPath is not { } path)
        {
            return false;
        }

        if (code is AuthErrorCodes.StepUpRequired or AuthErrorCodes.StepUpExpired)
        {
            // A full navigation: the verification is a new sign-in at Microsoft, which comes back to this page.
            navigation.NavigateTo(path, forceLoad: true);
            return true;
        }

        // Never on its own: in a tenant that asks no second factor, it would send the approver round in a loop.
        VerifyAgainPath = code == AuthErrorCodes.StepUpWithoutMfa ? path : null;
        return VerifyAgainPath is not null;
    }

    public void VerifyAgain()
    {
        if (VerifyAgainPath is { } path)
        {
            navigation.NavigateTo(path, forceLoad: true);
        }
    }
}
