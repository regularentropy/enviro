﻿using enviro.Services;
using enviro.Static;
using System.ComponentModel;

namespace enviro;

internal partial class AboutForm : Form
{
    private readonly MetadataRepository _mr;
    private readonly IAppLog _log;
    public AboutForm(MetadataRepository mr, IAppLog log, IUpdateInstaller installer)
    {
        InitializeComponent();

        // The logo ships as black ink; recolour it for the active palette so it does not vanish on
        // a dark window.
        appIcon.Image = ThemeArtwork.Tint(Properties.Resources.pen_square_svgrepo_com);
        // PictureBox.Dispose does not dispose its Image, so dispose the tinted copy (this form
        // owns it) when the form closes; the source resource itself stays a shared cached asset.
        FormClosed += (_, _) => appIcon.Image?.Dispose();

        // The system link colours are dark; the dark palette supplies light ones so the footer
        // links stay readable.
        if (!ThemePalette.SystemLinkColours)
        {
            foreach (var link in new[] { repoLink, issuesLink, licenseLink })
            {
                link.LinkColor = ThemePalette.LinkText;
                link.ActiveLinkColor = ThemePalette.LinkActive;
                link.VisitedLinkColor = ThemePalette.LinkVisited;
            }
        }

        _mr = mr;
        _log = log;

        Text = $"About {_mr.Title}";
        titleLabel.Text = _mr.Title;
        versionLabel.Text = $"Version {_mr.DisplayVersion}";
        modeLabel.Text = installer.IsAvailable
            ? "Installed — updates on restart"
            : "Portable — manual updates";
        copyrightLabel.Text = _mr.Copyright;

        // Each link carries its own destination, so one handler serves all three.
        repoLink.Tag = _mr.RepositoryLink;
        issuesLink.Tag = _mr.IssuesLink;
        licenseLink.Tag = _mr.LicenseLink;
    }

    private void okButton_Click(object sender, EventArgs e)
    {
        Close();
    }

    private void OpenLink(object? sender, LinkLabelLinkClickedEventArgs e)
    {
        // The link targets are metadata-derived https addresses; the shared opener still guards
        // them, so no other scheme can reach the shell from here.
        if (sender is LinkLabel { Tag: string url })
            ShellOpen.OpenUrl(url, _log, "About");
    }
}
