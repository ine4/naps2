using DockStyle = System.Windows.Forms.DockStyle;
using System.Drawing;
using System.Windows.Forms;
using NAPS2.Images;
using NAPS2.Scan;

namespace NAPS2.EtoForms.Ui;

internal sealed class ScanReviewForm : Form
{
    private readonly PictureBox _left = Preview();
    private readonly PictureBox _right = Preview();
    private readonly Label _status = Heading("Checking orientation and page shape…");
    private readonly Button _original = Choice("Use original");
    private readonly Button _processed = Choice("Use processed");
    private readonly Button _copy = Choice("Copy text");
    private readonly TextBox _text = new()
    {
        Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Vertical, ReadOnly = true,
        BorderStyle = BorderStyle.None, BackColor = Color.White, ForeColor = Color.FromArgb(33, 48, 65)
    };
    private bool _busy = true;
    public PageComparison? Comparison { get; private set; }

    public ScanReviewForm(ScanningContext context, ProcessedImage source, PageComparison? existing)
    {
        Text = "Compare scan  •  NAPS2";
        Font = new Font("Segoe UI", 10);
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        int ScalePx(int pixels) => (int)Math.Round(pixels * DeviceDpi / 96d);
        MinimumSize = new Size(ScalePx(760), ScalePx(420));
        var screen = Screen.FromPoint(Cursor.Position).WorkingArea;
        ClientSize = new Size(Math.Min(ScalePx(1280), screen.Width - ScalePx(50)), Math.Min(ScalePx(800), screen.Height - ScalePx(90)));
        BackColor = Color.FromArgb(241, 244, 248);
        ForeColor = Color.FromArgb(26, 43, 63);
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(15), ColumnCount = 3, RowCount = 4 };
        foreach (var width in new[] { 38, 38, 24 }) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, width));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, ScalePx(44)));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, ScalePx(58)));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, ScalePx(36)));
        grid.Controls.Add(Heading("Original" + (existing?.UseProcessed == false ? "   •   Current" : "")), 0, 0);
        grid.Controls.Add(Heading("Processed" + (existing?.UseProcessed == true ? "   •   Current" : "")), 1, 0);
        grid.Controls.Add(Heading("Processed text"), 2, 0);
        grid.Controls.Add(_left, 0, 1);
        grid.Controls.Add(_right, 1, 1);
        var panel = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(12) };
        panel.Controls.Add(_text);
        grid.Controls.Add(panel, 2, 1);
        grid.Controls.Add(_original, 0, 2);
        grid.Controls.Add(_processed, 1, 2);
        grid.Controls.Add(_copy, 2, 2);
        grid.Controls.Add(_status, 0, 3);
        grid.SetColumnSpan(_status, 3);
        Controls.Add(grid);
        _processed.BackColor = Color.FromArgb(20, 96, 165);
        _processed.ForeColor = Color.White;
        _left.Click += (_, _) => _original.PerformClick();
        _right.Click += (_, _) => _processed.PerformClick();
        _original.Click += (_, _) => Choose(false);
        _processed.Click += (_, _) => Choose(true);
        _text.MouseUp += (_, _) => _copy.Text = _text.SelectionLength > 0 ? "Copy selection" : "Copy text";
        _text.DoubleClick += (_, _) =>
        {
            if (_text.SelectionLength > 0 && _copy.Enabled) CopyText();
        };
        _copy.Click += (_, _) => CopyText();
        FormClosing += (_, e) => e.Cancel = _busy && e.CloseReason == CloseReason.UserClosing;
        FormClosed += (_, _) =>
        {
            _left.Image?.Dispose();
            _right.Image?.Dispose();
        };
        Shown += async (_, _) =>
        {
            var status = new Progress<string>(message => _status.Text = message);
            try
            {
                var processing = existing == null ? Task.Run(() => PageComparison.Create(context, source, status)) : Task.FromResult(existing);
                var preview = Task.Run(() => Render(existing?.Original ?? source));
                try
                {
                    _left.Image = await preview;
                }
                finally
                {
                    Comparison = await processing;
                }
                _right.Image = await Task.Run(() => Render(Comparison.Processed));
                _text.Text = Comparison.Text.ReplaceLineEndings();
                _text.Select(0, 0);
                _processed.Enabled = true;
                _copy.Enabled = _text.TextLength > 0 && !_text.Text.StartsWith("OCR unavailable.");
                _status.Text = "Double-click a thumbnail to switch versions or a word here to copy it.";
                if (_text.TextLength == 0) _text.Text = "No text detected.";
            }
            catch (Exception ex)
            {
                _status.Text = "Processing failed. The original is safe.";
                _text.Text = ex.Message;
            }
            finally
            {
                _original.Enabled = true;
                _busy = false;
            }
        };
    }

    private void CopyText()
    {
        try
        {
            Clipboard.SetText(_text.SelectionLength == 0 ? _text.Text : _text.SelectedText);
            _status.Text = "Copied to clipboard";
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            _status.Text = "Clipboard busy. Try copying again.";
        }
    }

    private void Choose(bool processed)
    {
        if (Comparison != null) Comparison.UseProcessed = processed;
        DialogResult = DialogResult.OK;
    }

    private static Bitmap Render(ProcessedImage source)
    {
        using var image = source.Render();
        using var stream = image.SaveToMemoryStream(ImageFileFormat.Jpeg);
        stream.Position = 0;
        using var bitmap = new Bitmap(stream);
        var factor = Math.Min(1, 1800d / Math.Max(bitmap.Width, bitmap.Height));
        return new Bitmap(bitmap, Math.Max(1, (int)(bitmap.Width * factor)), Math.Max(1, (int)(bitmap.Height * factor)));
    }

    private static Label Heading(string text) => new()
    {
        Font = new Font("Segoe UI Semibold", 10), Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Text = text, AutoEllipsis = true
    };

    private static PictureBox Preview() => new()
    {
        Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, Cursor = Cursors.Hand, BackColor = Color.FromArgb(221, 227, 234)
    };

    private static Button Choice(string text) => new()
    {
        Text = text, Dock = DockStyle.Fill, FlatStyle = FlatStyle.Flat, BackColor = Color.White,
        Enabled = false, Margin = new Padding(3, 10, 3, 3), FlatAppearance = { BorderSize = 0 }, Cursor = Cursors.Hand
    };
}
