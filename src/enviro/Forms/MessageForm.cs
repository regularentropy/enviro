using System.Drawing;

namespace enviro.Forms;

internal sealed class MessageForm : Form
{
    // Per-instance bitmap so GDI+ objects are never shared across threads.
    private static Bitmap? CreateGlyph(MessageBoxIcon icon) => icon switch
    {
        MessageBoxIcon.Information => SystemIcons.Information.ToBitmap(),
        MessageBoxIcon.Warning => SystemIcons.Warning.ToBitmap(),
        MessageBoxIcon.Error => SystemIcons.Error.ToBitmap(),
        MessageBoxIcon.Question => SystemIcons.Question.ToBitmap(),
        _ => null,
    };

    public MessageForm(string message, string title, MessageBoxIcon icon, MessageBoxButtons buttons)
    {
        Text = title;
        AccessibleRole = AccessibleRole.Dialog;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Font;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16);
        KeyPreview = true;

        var body = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 1,
            Dock = DockStyle.Fill,
        };

        if (CreateGlyph(icon) is { } glyph)
        {
            Disposed += (_, _) => glyph.Dispose();
            body.Controls.Add(new PictureBox
            {
                Image = glyph,
                Size = new Size(32, 32),
                SizeMode = PictureBoxSizeMode.Zoom,
                Margin = new Padding(0, 0, 12, 0),
                TabStop = false,
            }, 0, 0);
        }

        body.Controls.Add(new Label
        {
            Text = message,
            AutoSize = true,
            MaximumSize = new Size(420, 0),
            UseMnemonic = false,
            Margin = new Padding(0),
        }, 1, 0);

        var row = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Margin = new Padding(0, 16, 0, 0),
        };

        Button? accept = null;
        Button? cancel = null;
        foreach (var (text, result) in Choices(buttons).Reverse())
        {
            var button = new Button
            {
                Text = text,
                DialogResult = result,
                AutoSize = true,
                MinimumSize = new Size(75, 23),
                Margin = new Padding(6, 0, 0, 0),
            };

            row.Controls.Add(button);

            if (result is DialogResult.OK or DialogResult.Yes)
                accept = button;
            else if (result == DialogResult.Cancel)
                cancel = button;
        }

        // Enter picks the affirmative button and Esc the negative one; a dialog with a single button
        // answers both, the way a message box does.
        AcceptButton = accept ?? (Button)row.Controls[0];
        CancelButton = cancel ?? (Button)row.Controls[0];

        var layout = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 2,
            Dock = DockStyle.Fill,
        };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(body, 0, 0);
        layout.Controls.Add(row, 0, 1);
        Controls.Add(layout);
    }

    private static (string Text, DialogResult Result)[] Choices(MessageBoxButtons buttons) => buttons switch
    {
        MessageBoxButtons.OKCancel => [("OK", DialogResult.OK), ("Cancel", DialogResult.Cancel)],
        MessageBoxButtons.YesNoCancel =>
        [
            ("Yes", DialogResult.Yes),
            ("No", DialogResult.No),
            ("Cancel", DialogResult.Cancel),
        ],
        _ => [("OK", DialogResult.OK)],
    };
}
