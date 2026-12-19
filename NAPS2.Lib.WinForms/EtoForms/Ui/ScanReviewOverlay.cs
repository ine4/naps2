using DockStyle = System.Windows.Forms.DockStyle;
using System.Drawing;
using System.Windows.Forms;
using NAPS2.Images;

namespace NAPS2.EtoForms.Ui;

internal sealed class ScanReviewOverlay : UserControl
{
    private readonly PictureBox _left = Preview();
    private readonly PictureBox _right = Preview();
    private readonly Label _original = Heading("Original");
    private readonly Label _processed = Heading("Processed");
    private readonly Label _number = Heading("");
    private readonly Button _previous = Choice("‹  Previous");
    private readonly Button _next = Choice("Next  ›");
    private readonly UiImageList _pages;
    private readonly Func<UiImage, Task> _prepare;
    private readonly Action<UiImage, bool> _select;
    private UiImage? _page;
    private int _generation;
    private readonly Button _copy = Choice("Copy text");
    private readonly TextBox _text = new()
    {
        Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Vertical, ReadOnly = true,
        BorderStyle = BorderStyle.None, BackColor = Color.White, ForeColor = Color.FromArgb(33, 48, 65)
    };
    public ScanReviewOverlay(UiImageList pages, Func<UiImage, Task> prepare, Action<UiImage, bool> select)
    {
        _pages = pages;
        _prepare = prepare;
        _select = select;
        Dock = DockStyle.Fill;
        DoubleBuffered = true;
        BackColor = Color.FromArgb(15, 18, 22);
        ForeColor = Color.White;
        Font = new Font("Segoe UI", 10);
        AutoScaleMode = AutoScaleMode.None;
        BackgroundImageLayout = ImageLayout.Stretch;
        Click += (_, _) => Dispose();
        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, Padding = new Padding(18), ColumnCount = 3, RowCount = 3,
            BackColor = Color.FromArgb(40, 44, 50)
        };
        foreach (var width in new[] { 38, 38, 24 }) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, width));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.Controls.Add(_original, 0, 0);
        grid.Controls.Add(_processed, 1, 0);
        grid.Controls.Add(Heading("OCR text"), 2, 0);
        grid.Controls.Add(_left, 0, 1);
        grid.Controls.Add(_right, 1, 1);
        var panel = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(12) };
        panel.Controls.Add(_text);
        grid.Controls.Add(panel, 2, 1);
        var nav = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, Margin = Padding.Empty };
        nav.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 32));
        nav.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36));
        nav.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 32));
        _number.TextAlign = ContentAlignment.MiddleCenter;
        nav.Controls.Add(_previous, 0, 0);
        nav.Controls.Add(_number, 1, 0);
        nav.Controls.Add(_next, 2, 0);
        grid.Controls.Add(nav, 0, 2);
        grid.SetColumnSpan(nav, 2);
        grid.Controls.Add(_copy, 2, 2);
        Controls.Add(grid);
        _previous.Click += (_, _) => MovePage(-1);
        _next.Click += (_, _) => MovePage(1);
        _left.Click += (_, _) => Choose(false);
        _right.Click += (_, _) => Choose(true);
        _text.MouseUp += (_, _) => _copy.Text = _text.SelectionLength > 0 ? "Copy selection" : "Copy text";
        _text.DoubleClick += (_, _) =>
        {
            if (_text.SelectionLength > 0 && _copy.Enabled) CopyText();
        };
        _copy.Click += (_, _) => CopyText();
        Disposed += (_, _) =>
        {
            BackgroundImage?.Dispose();
            _left.Image?.Dispose();
            _right.Image?.Dispose();
        };
    }

    public void Open(Form host, Control content, UiImage page)
    {
        var backdrop = new Bitmap(host.ClientSize.Width, host.ClientSize.Height);
        try
        {
            content.DrawToBitmap(backdrop, host.ClientRectangle);
            using var g = Graphics.FromImage(backdrop);
            using var shade = new SolidBrush(Color.FromArgb(176, 0, 0, 0));
            g.FillRectangle(shade, host.ClientRectangle);
            BackgroundImage = backdrop;
        }
        catch (ArgumentException) { backdrop.Dispose(); }
        Padding = new Padding(Math.Max(24, host.ClientSize.Width / 24), Math.Max(24, host.ClientSize.Height / 17),
            Math.Max(24, host.ClientSize.Width / 24), Math.Max(24, host.ClientSize.Height / 17));
        host.Controls.Add(this);
        BringToFront();
        Focus();
        ShowPage(page);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape)
        {
            Dispose();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void MovePage(int step)
    {
        if (_page == null) return;
        var index = _pages.Images.IndexOf(_page) + step;
        if (index >= 0 && index < _pages.Images.Count) ShowPage(_pages.Images[index]);
        else Dispose();
    }

    private async void ShowPage(UiImage page)
    {
        var generation = ++_generation;
        _page = page;
        var index = _pages.Images.IndexOf(page);
        _number.Text = $"Page {index + 1} of {_pages.Images.Count}";
        _previous.Visible = _next.Visible = _pages.Images.Count > 1;
        _previous.Enabled = index > 0;
        _next.Enabled = index + 1 < _pages.Images.Count;
        _left.Image?.Dispose();
        _right.Image?.Dispose();
        _left.Image = _right.Image = null;
        _left.Enabled = _right.Enabled = _copy.Enabled = false;
        _copy.Text = "Copy text";
        _original.Text = "Original";
        _processed.Text = "Processing…";
        if (page.OriginalText != null) ShowText(page.OriginalText);
        else _text.Text = "Reading text…";
        try
        {
            var ready = _prepare(page);
            using var original = page.Comparison?.Original.Clone() ?? page.GetClonedImage();
            var left = await Task.Run(() => Render(original));
            if (IsDisposed || _generation != generation) { left.Dispose(); return; }
            _left.Image = left;
            _left.Enabled = true;
            await ready;
            if (IsDisposed || _generation != generation || page.IsDisposed) return;
            var pair = page.Comparison;
            using var processed = pair?.Processed.Clone();
            if (processed != null)
            {
                var right = await Task.Run(() => Render(processed));
                if (IsDisposed || _generation != generation) { right.Dispose(); return; }
                _right.Image = right;
                _right.Enabled = true;
            }
            _original.Text = pair?.UseProcessed == true ? "Original" : "Original   ✓";
            _processed.Text = pair == null ? "Cleanup unavailable" : pair.UseProcessed ? "Processed   ✓" : "Processed";
            ShowText((pair?.UseProcessed == true ? pair.Text : page.OriginalText)
                ?? pair?.Text ?? page.ProcessingError ?? "");
        }
        catch (Exception ex)
        {
            if (!IsDisposed && _generation == generation) _text.Text = ex.Message;
        }
    }

    private void ShowText(string text)
    {
        _text.Text = text.Length == 0 ? "No text detected." : text.ReplaceLineEndings();
        _text.Select(0, 0);
        _copy.Enabled = text.Length > 0 && !text.StartsWith("OCR unavailable.");
    }

    private void CopyText()
    {
        try
        {
            Clipboard.SetText(_text.SelectionLength == 0 ? _text.Text : _text.SelectedText);
            _copy.Text = "Copied";
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            _copy.Text = "Try again";
        }
    }

    private void Choose(bool processed)
    {
        if (_page == null || _page.IsDisposed) return;
        _select(_page, processed);
        MovePage(1);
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
        Font = new Font("Segoe UI Semibold", 10), AutoSize = true, Padding = new Padding(0, 6, 0, 12), Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Text = text, AutoEllipsis = true
    };

    private static PictureBox Preview() => new()
    {
        Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, Cursor = Cursors.Hand, BackColor = Color.FromArgb(221, 227, 234)
    };

    private static Button Choice(string text) => new()
    {
        Text = text, Dock = DockStyle.Fill, FlatStyle = FlatStyle.Flat, AutoSize = true, Padding = new Padding(2, 6, 2, 6), BackColor = Color.FromArgb(62, 69, 79),
        Enabled = false, Margin = new Padding(3, 10, 3, 3), FlatAppearance = { BorderSize = 0 }, Cursor = Cursors.Hand
    };
}
