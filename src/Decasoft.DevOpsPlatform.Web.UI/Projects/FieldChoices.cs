namespace Decasoft.DevOpsPlatform.Web.UI.Projects;

/// <summary>One entry of a field's list. Names come from Azure: untrusted text, shown as plain text only.</summary>
/// <param name="Parent">The value of the narrowing field this option belongs under, such as a group's subscription ID.</param>
public sealed record FieldOption(string Value, string Name, string? Detail = null, string? Parent = null);

public enum ChoicesState
{
    Loading,
    Ready,

    /// <summary>No list: the field is typed by hand, and the dialog says why.</summary>
    Unavailable,
}

/// <summary>
/// The list a dialog field offers in a native combobox, as Add member's search does. Picking is a help, not a limit: a value
/// typed by hand is kept whether listed or not.
/// </summary>
public sealed class FieldChoices
{
    public const int MaxShown = 50;

    private IReadOnlyList<FieldOption> _all = [];

    /// <summary>The field whose value narrows this list to the options under it; null when nothing narrows it.</summary>
    public string? NarrowedBy { get; init; }

    /// <summary>When a typed value is the same as a listed one; GUIDs ignore case.</summary>
    public StringComparer ValueComparer { get; init; } = StringComparer.OrdinalIgnoreCase;

    public ChoicesState State { get; private set; }

    public IReadOnlyList<FieldOption> Shown { get; private set; } = [];

    /// <summary>More options match than <see cref="Shown"/> holds.</summary>
    public bool IsCapped { get; private set; }

    public bool IsOpen { get; private set; }

    /// <summary>The option the arrow keys moved to; -1 for none.</summary>
    public int Active { get; private set; } = -1;

    public FieldOption? ActiveOption => Active >= 0 && Active < Shown.Count ? Shown[Active] : null;

    public void Offer(IReadOnlyList<FieldOption> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _all = options;
        State = ChoicesState.Ready;
    }

    public void Withdraw()
    {
        _all = [];
        State = ChoicesState.Unavailable;
        Close();
    }

    /// <param name="term">Null lists every option; otherwise only those whose name or value contains it.</param>
    /// <param name="parent">The narrowing field's value: when an option's parent, only the options under it are listed.</param>
    public void Open(string? term, string? parent)
    {
        if (State != ChoicesState.Ready)
        {
            return;
        }

        var under = Under(parent);
        var text = term?.Trim() ?? string.Empty;
        var matches = under
            .Where(option => text.Length == 0
                || option.Name.Contains(text, StringComparison.OrdinalIgnoreCase)
                || option.Value.Contains(text, StringComparison.OrdinalIgnoreCase))
            .Take(MaxShown + 1)
            .ToList();
        IsCapped = matches.Count > MaxShown;
        Shown = [.. matches.Take(MaxShown)];
        Active = -1;
        IsOpen = true;
    }

    public void Close()
    {
        Shown = [];
        IsCapped = false;
        Active = -1;
        IsOpen = false;
    }

    public void MoveNext() => Active = Shown.Count > 0 ? (Active + 1) % Shown.Count : -1;

    public void MovePrevious() => Active = Shown.Count > 0 ? (Active <= 0 ? Shown.Count : Active) - 1 : -1;

    public bool Lists(string? value, string? parent)
    {
        var text = value?.Trim();
        return !string.IsNullOrEmpty(text) && Under(parent).Any(option => ValueComparer.Equals(option.Value, text));
    }

    private IEnumerable<FieldOption> Under(string? parent)
    {
        var key = parent?.Trim();
        return NarrowedBy is null || string.IsNullOrEmpty(key)
            ? _all
            : _all.Where(option => string.Equals(option.Parent, key, StringComparison.OrdinalIgnoreCase));
    }
}
