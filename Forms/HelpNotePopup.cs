using SkiaSharp;
using System;
using System.Drawing;
using System.Windows.Forms;

namespace SkiaMapper.Forms;

public class HelpNotePopup : Form {
    public HelpNotePopup(string title, string helpText) {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        KeyPreview = true;
        BackColor = Color.FromArgb(255, 250, 195);
        Padding = new Padding(1);
        Width = 340;

        var headerPanel = new Panel {
            Dock = DockStyle.Top,
            Height = 28,
            BackColor = Color.FromArgb(245, 232, 130)
        };

        var titleLabel = new Label {
            Text = title,
            Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
            ForeColor = Color.FromArgb(80, 60, 15),
            Left = 10,
            Top = 5,
            Width = 290,
            AutoEllipsis = true
        };

        var closeBtn = new Label {
            Text = "✕",
            Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
            ForeColor = Color.FromArgb(100, 75, 20),
            TextAlign = ContentAlignment.MiddleCenter,
            Width = 26,
            Height = 26,
            Left = Width - 28,
            Top = 1,
            Cursor = Cursors.Hand
        };
        closeBtn.Click += (s, e) => Close();

        headerPanel.Controls.Add(titleLabel);
        headerPanel.Controls.Add(closeBtn);

        var bodyLabel = new Label {
            Text = helpText,
            Font = new Font("Segoe UI", 9.25f),
            ForeColor = Color.FromArgb(55, 45, 20),
            Location = new Point(12, headerPanel.Height + 10),
            MaximumSize = new Size(Width - 24, 0),
            AutoSize = true
        };

        Controls.Add(bodyLabel);
        Controls.Add(headerPanel);

        // Compute exact height from measured text
        Size measured = TextRenderer.MeasureText(
            helpText,
            bodyLabel.Font,
            new Size(Width - 24, int.MaxValue),
            TextFormatFlags.WordBreak);
        Height = headerPanel.Height + measured.Height + 24;
    }

    protected override void OnPaint(PaintEventArgs e) {
        base.OnPaint(e);
        using var pen = new Pen(Color.FromArgb(210, 185, 90), 1f);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }

    protected override void OnDeactivate(EventArgs e) {
        base.OnDeactivate(e);
        Close();
    }

    protected override void OnKeyDown(KeyEventArgs e) {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Escape) {
            Close();
            e.Handled = true;
        }
    }

    public static void ShowHelp(Control anchorControl, SKRect anchorRect, string title, string helpText) {
        if (anchorControl == null || anchorControl.IsDisposed) return;

        var popup = new HelpNotePopup(title, helpText);
        Point screenAnchor = anchorControl.PointToScreen(new Point((int)anchorRect.Left, (int)anchorRect.Bottom + 4));
        Rectangle workArea = Screen.FromControl(anchorControl).WorkingArea;

        int x = Math.Clamp(screenAnchor.X - popup.Width + (int)anchorRect.Width, workArea.Left + 8, Math.Max(workArea.Left + 8, workArea.Right - popup.Width - 8));
        int y = Math.Clamp(screenAnchor.Y, workArea.Top + 8, Math.Max(workArea.Top + 8, workArea.Bottom - popup.Height - 8));
        popup.Location = new Point(x, y);

        Form? owner = anchorControl.FindForm();
        if (owner != null) {
            popup.Show(owner);
        } else {
            popup.Show();
        }
    }

    public static void DrawHelpButton(SKCanvas canvas, SKRect rect, SKPaint bgPaint, SKPaint borderPaint, SKFont font, SKPaint textPaint) {
        canvas.DrawRoundRect(rect, 3f, 3f, bgPaint);
        canvas.DrawRoundRect(rect, 3f, 3f, borderPaint);
        canvas.DrawText("?", rect.MidX, rect.MidY + 4f, SKTextAlign.Center, font, textPaint);
    }
}

