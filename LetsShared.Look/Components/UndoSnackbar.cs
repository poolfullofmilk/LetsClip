using MudBlazor;

namespace LetsShared.Look.Components;

public static class UndoSnackbar
{
    public static Snackbar? AddUndo(
        this ISnackbar snackbar,
        string text,
        Func<Task> undo,
        string? key = null,
        string undoText = "Undo"
    )
    {
        return snackbar.Add(
            text,
            Severity.Success,
            options =>
            {
                options.RequireInteraction = false;
                options.Action = undoText;
                options.ActionVariant = Variant.Text;
                options.OnClick = _ => undo();
            },
            key
        );
    }
}
