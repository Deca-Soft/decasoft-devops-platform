using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace Decasoft.DevOpsPlatform.Web.UI;

/// <summary>Puts focus back in a box a page drew anew while the person was in it.</summary>
internal static class RedrawnFocus
{
    public static async Task FocusAsync(ElementReference box)
    {
        try
        {
            await box.FocusAsync();
        }
        catch (JSException)
        {
            // The box was drawn anew again before this call reached the browser; that drawing's own call focuses it.
        }
    }
}
