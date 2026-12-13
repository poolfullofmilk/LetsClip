using MudBlazor;

namespace LetsClip.Desktop.Components.Shared.Common;

public static class UndoSnackbar
{
    public static Snackbar? AddUndo(
        this ISnackbar snackbar,
        string text,
        Func<Task> undo,
        string? key = null
    )
    {
        return snackbar.Add(
            text,
            Severity.Success,
            options =>
            {
                // A Button Alone Would Keep It Open Until Pressed
                options.RequireInteraction = false;
                options.Action = "Undo";
                options.ActionVariant = Variant.Text;
                options.OnClick = _ => undo();
            },
            key
        );
    }
}
