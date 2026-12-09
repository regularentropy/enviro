using System.Windows.Forms;

namespace enviro.Static;

internal sealed class MainCommand(
    string label,
    Keys[] shortcuts,
    Action execute,
    Func<bool> canExecute,
    bool allowInTextBox = true)
{
    public string Label { get; } = label;

    public Keys[] Shortcuts { get; } = shortcuts;

    public Action Execute { get; } = execute;

    public bool IsEnabled => canExecute();

    public bool AllowInTextBox { get; } = allowInTextBox;
}

internal sealed class MainCommandTable(IEnumerable<MainCommand> commands)
{
    public IReadOnlyList<MainCommand> Commands { get; } = [.. commands];

    public MainCommand? Find(Keys keyData) => Commands.FirstOrDefault(c => c.Shortcuts.Contains(keyData));

    public bool TryExecute(Keys keyData, bool isTextBoxFocused = false)
    {
        if (Find(keyData) is not { IsEnabled: true } command)
            return false;

        if (isTextBoxFocused && !command.AllowInTextBox)
            return false;

        command.Execute();
        return true;
    }
}
