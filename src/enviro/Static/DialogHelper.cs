using enviro.Forms;

namespace enviro.Static;

internal static class DialogHelper
{
    public static void ShowInfo(string message, string title = "Information") =>
        Show(message, title, MessageBoxIcon.Information, MessageBoxButtons.OK);

    public static void ShowWarning(string message, string title = "Warning") =>
        Show(message, title, MessageBoxIcon.Warning, MessageBoxButtons.OK);

    public static void ShowError(string message, string title = "Error") =>
        Show(message, title, MessageBoxIcon.Error, MessageBoxButtons.OK);

    public static DialogResult ShowConfirm(string message, string title = "Confirm") =>
        Show(message, title, MessageBoxIcon.Question, MessageBoxButtons.OKCancel);

    public static bool ConfirmDiscardPendingChanges(string restartAction, string title) =>
        ShowConfirm(
            $"There are staged variable changes that are not applied yet. {restartAction}.\n\nContinue?",
            title) == DialogResult.OK;

    public static DialogResult ShowUnsavedChanges(int count) =>
        Show(
            $"{count} {(count == 1 ? "change has" : "changes have")} not been applied.\n\n" +
            "Yes: apply the changes and close\n" +
            "No: discard the changes and close\n" +
            "Cancel: keep working",
            "Unapplied changes",
            MessageBoxIcon.Warning,
            MessageBoxButtons.YesNoCancel);

    public static void ShowMessage(string message, string title = "Message") =>
        Show(message, title, MessageBoxIcon.None, MessageBoxButtons.OK);

    private static DialogResult Show(string message, string title, MessageBoxIcon icon, MessageBoxButtons buttons)
    {
        // ShowDialog only hides the form, so a using is required to dispose it instead of leaking every dialog.
        using var form = new MessageForm(message, title, icon, buttons);
        return form.ShowDialog(Form.ActiveForm);
    }
}
