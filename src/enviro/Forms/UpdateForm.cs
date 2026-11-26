using enviro.Static;
using enviro.Services;
using System.ComponentModel;

namespace enviro.Forms;

internal partial class UpdateForm : Form
{
    private readonly UpdateResponse _updateResponse;
    private readonly IAppLog _log;

    public UpdateForm(UpdateResponse ur, IAppLog log)
    {
        _updateResponse = ur;
        _log = log;
        InitializeComponent();

        // The release URL arrives from the GitHub response, so only a plain http(s) address may reach
        // the shell; anything else leaves the action unavailable instead of a dead click or a crash.
        openReleaseButton.Enabled = ShellOpen.IsHttpUrl(_updateResponse.LastReleaseURL);

        // This is a normal window, so it shows a title-bar icon; use the app's icon instead of the
        // WinForms default.
        Icon = Properties.Resources.favicon;

        // The logo ships as black ink; recolour it for the active palette so it does not vanish on
        // a dark window.
        appIcon.Image = ThemeArtwork.Tint(Properties.Resources.pen_square_svgrepo_com);

        versionLabel.Text = $"You have v{ur.CurrentVersion}. Version v{ur.Tag} is available.";
        releaseNotesLabel.Text = $"Release notes for v{ur.Tag}";

        // The notes are Markdown, so they are rendered as RTF: bold headings, real bullets and
        // clickable links. Colours and the body font come from the palette and the box itself, so the
        // notes follow the active colour mode and scale with the window font.
        releaseNotesTextBox.BackColor = ThemePalette.GridBackground;
        releaseNotesTextBox.ForeColor = ThemePalette.CellText;
        releaseNotesTextBox.Rtf = ReleaseNotesFormatter.ToRtf(
            ur.ReleaseNotes,
            releaseNotesTextBox.Font.Name,
            releaseNotesTextBox.Font.SizeInPoints,
            ThemePalette.CellText,
            ThemePalette.LinkText);
        releaseNotesTextBox.SelectionStart = 0;
        releaseNotesTextBox.SelectionLength = 0;
    }

    private void closeButton_Click(object sender, EventArgs e)
    {
        Close();
    }

    private void openReleaseButton_Click(object sender, EventArgs e)
    {
        ShellOpen.OpenUrl(_updateResponse.LastReleaseURL, _log, "Updater");
    }

    private void releaseNotesTextBox_LinkClicked(object sender, LinkClickedEventArgs e)
    {
        // The notes are untrusted text and the label hides where the click really goes, so a link from
        // them names its target before anything reaches the shell.
        if (e.LinkText is not { } url || !ShellOpen.IsHttpUrl(url))
            return;

        if (DialogHelper.ShowConfirm($"Open this address in your browser?\n\n{url}", "Open link") != DialogResult.OK)
            return;

        ShellOpen.OpenUrl(url, _log, "Updater");
    }
}
