using Decasoft.DevOpsPlatform.Application.Projects;
using Decasoft.DevOpsPlatform.Application.Security;

namespace Decasoft.DevOpsPlatform.Web.UI.Projects;

/// <summary>A person found in the directory. Their name and email are untrusted text: shown as plain text only.</summary>
public sealed record PersonOption(Guid ObjectId, string? DisplayName, string? Email)
{
    public string Name => DisplayName ?? Email ?? ObjectId.ToString("D");

    public string? Detail => DisplayName is null ? null : Email;
}

public enum PeopleSearchStatus
{
    Idle,
    Searching,
    Found,
    NoMatch,
    Unavailable,
}

/// <summary>
/// The search box of Add member: a term of at least 3 characters is searched once typing pauses for 300 ms, and only the latest
/// term's answer is shown. The gate is the page's, so a circuit has at most one search in flight across every dialog it opens.
/// </summary>
/// <param name="search">Null when the directory couldn't be searched.</param>
public sealed class PeopleSearchBox(Func<string, CancellationToken, Task<IReadOnlyList<PersonOption>?>> search, SemaphoreSlim gate, TimeProvider time)
{
    public static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(300);

    private int _typed;

    public string Text { get; private set; } = string.Empty;

    public IReadOnlyList<PersonOption> Options { get; private set; } = [];

    /// <summary>The option the arrow keys moved to; -1 for none.</summary>
    public int Active { get; private set; } = -1;

    public PeopleSearchStatus Status { get; private set; }

    public bool IsOpen => Options.Count > 0;

    public bool IsCapped => Options.Count >= IEntraPeopleSearch.MaxResults;

    public PersonOption? ActiveOption => Active >= 0 && Active < Options.Count ? Options[Active] : null;

    /// <returns>When the answer for <paramref name="text"/> is shown, or a later keystroke has taken over.</returns>
    public async Task TypeAsync(string? text, CancellationToken cancellationToken)
    {
        var typed = Interlocked.Increment(ref _typed);
        Text = text ?? string.Empty;
        Active = -1;
        Options = [];
        var term = Text.Trim();
        if (term.Length < ProjectMemberSearch.MinTermLength)
        {
            Status = PeopleSearchStatus.Idle;
            return;
        }

        Status = PeopleSearchStatus.Searching;
        await Task.Delay(Debounce, time, cancellationToken);
        if (typed != Volatile.Read(ref _typed))
        {
            return;
        }

        await gate.WaitAsync(cancellationToken);
        try
        {
            // Typing went on while another search held the gate: that later term searches instead.
            if (typed != Volatile.Read(ref _typed))
            {
                return;
            }

            var found = await search(term, cancellationToken);
            if (typed != Volatile.Read(ref _typed))
            {
                return;
            }

            Options = found is null ? [] : [.. found.Take(IEntraPeopleSearch.MaxResults)];
            Status = found is null ? PeopleSearchStatus.Unavailable : Options.Count == 0 ? PeopleSearchStatus.NoMatch : PeopleSearchStatus.Found;
        }
        finally
        {
            gate.Release();
        }
    }

    public void MoveNext() => Active = IsOpen ? (Active + 1) % Options.Count : -1;

    public void MovePrevious() => Active = IsOpen ? (Active <= 0 ? Options.Count : Active) - 1 : -1;

    /// <returns>Null, picking nobody, when the person isn't in the list shown now.</returns>
    public PersonOption? Pick(PersonOption? person)
    {
        if (person is null || !Options.Contains(person))
        {
            return null;
        }

        Text = person.Name;
        Close();
        return person;
    }

    /// <summary>A search still running for an earlier term is ignored when it answers.</summary>
    public void Close()
    {
        Interlocked.Increment(ref _typed);
        Options = [];
        Active = -1;
        Status = PeopleSearchStatus.Idle;
    }
}

/// <summary>Who Add member adds: a person picked from the search, or an object ID pasted; picking one clears the other.</summary>
public sealed class MemberPickerForm
{
    public required string Title { get; init; }

    public string? Caption { get; init; }

    public required PeopleSearchBox Search { get; init; }

    /// <summary>Saves the person picked, or the object ID pasted with no name or email.</summary>
    public required Func<PersonOption, Task<DialogOutcome>> SaveAsync { get; init; }

    public PersonOption? Picked { get; private set; }

    public string? PastedObjectId { get; private set; }

    public string? PersonError { get; private set; }

    public string? PastedError { get; private set; }

    public string? Error { get; private set; }

    public void PickActive() => Pick(Search.ActiveOption);

    public void Pick(PersonOption? option)
    {
        if (Search.Pick(option) is { } person)
        {
            Picked = person;
            PastedObjectId = null;
            PersonError = null;
            PastedError = null;
        }
    }

    public void Paste(string? objectId)
    {
        PastedObjectId = objectId;
        if (!string.IsNullOrWhiteSpace(objectId))
        {
            Picked = null;
            PersonError = null;
        }
    }

    /// <summary>Typing again in the search box lets go of the person picked.</summary>
    public Task TypeAsync(string? text, CancellationToken cancellationToken)
    {
        if (Picked is not null && text != Picked.Name)
        {
            Picked = null;
        }

        return Search.TypeAsync(text, cancellationToken);
    }

    /// <returns>Null, with the reason under its field, when nobody was picked and no valid object ID was pasted.</returns>
    public PersonOption? Validate()
    {
        Error = null;
        PersonError = null;
        PastedError = null;
        if (Picked is not null)
        {
            return Picked;
        }

        if (string.IsNullOrWhiteSpace(PastedObjectId))
        {
            PersonError = ProjectsViewModelMapper.PersonRequired;
            return null;
        }

        if (!Guid.TryParse(PastedObjectId.Trim(), out var objectId) || objectId == Guid.Empty)
        {
            PastedError = ProjectsViewModelMapper.MemberInvalid;
            return null;
        }

        return new PersonOption(objectId, DisplayName: null, Email: null);
    }

    /// <returns>Whether the dialog closes.</returns>
    public bool Apply(DialogOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        if (outcome.Close)
        {
            return true;
        }

        switch (outcome.Field)
        {
            case ProjectField.Person when Picked is not null:
                PersonError = outcome.Message;
                break;
            case ProjectField.Person or ProjectField.ObjectId:
                PastedError = outcome.Message;
                break;
            default:
                Error = outcome.Message;
                break;
        }

        return false;
    }
}
