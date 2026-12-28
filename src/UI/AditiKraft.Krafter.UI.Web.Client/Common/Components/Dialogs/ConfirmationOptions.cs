namespace AditiKraft.Krafter.UI.Web.Client.Common.Components.Dialogs;

public static class ConfirmationOptions
{
    // Radzen puts the destructive action first. The dialog observer focuses Cancel instead.
    public static ConfirmOptions Destructive(string action) => new()
    {
        OkButtonText = action,
        CancelButtonText = "Cancel",
        CssClass = "kr-destructive",
        AutoFocusFirstElement = false
    };
}
