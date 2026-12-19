using DockStyle = System.Windows.Forms.DockStyle;
using System.Drawing;
using System.Windows.Forms;
using NAPS2.Images;

namespace NAPS2.EtoForms.Ui;

internal sealed class ScanReviewOverlay : UserControl
{
    private readonly ReviewViewport _view = new();
    private readonly ScanPreview _left;
    private readonly ScanPreview _right;
    private readonly Font _codeFont = new("Consolas", 9);
    private readonly Button _fit = Choice("Fit");
    private readonly Button _selectText = Choice("Select all");
    private readonly Button _save = Choice("Save .md");
    private ScanText? _ocr;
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
    private readonly Button _copy = Choice("Copy .md");
    private readonly TextBox _text = new()
    {
        Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Vertical, ReadOnly = true,
        BorderStyle = BorderStyle.None, BackColor = Color.White, ForeColor = Color.FromArgb(33, 48, 65)
    };
    public ScanReviewOverlay(UiImageList pages, Func<UiImage, Task> prepare, Action<UiImage, bool> select)
    {
        _left = new ScanPreview(_view);
        _right = new ScanPreview(_view);
        _left.SizeChanged += (_, _) => _view.SetSize(_left.ClientSize, _right.ClientSize);
        _right.SizeChanged += (_, _) => _view.SetSize(_left.ClientSize, _right.ClientSize);
        _view.Changed += () => _fit.Text = _view.Zoom == 1 ? "Fit" : $"{_view.Zoom:0.#}×  ·  Fit";
        _fit.Enabled = true;
        var tips = new ToolTip();
        tips.SetToolTip(_left, "Scroll to zoom · Drag to pan · Click to keep original");
        tips.SetToolTip(_right, "Scroll to zoom · Drag to pan · Click to keep processed");
        Disposed += (_, _) => tips.Dispose();
        _fit.Click += (_, _) => _view.Reset();
        _selectText.Click += (_, _) =>
        {
            _text.Focus();
            _text.SelectAll();
            _copy.Text = "Copy selection";
        };
        _save.Click += (_, _) => SaveMarkdown();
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
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, Font.Height * 2.6f));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.Controls.Add(_original, 0, 0);
        grid.Controls.Add(Header(_processed, _fit), 1, 0);
        var expand = Choice("Expand");
        expand.Enabled = true;
        expand.Click += (_, _) =>
        {
            bool wide = grid.ColumnStyles[2].Width == 24;
            grid.SuspendLayout();
            grid.ColumnStyles[0].Width = grid.ColumnStyles[1].Width = wide ? 17 : 38;
            grid.ColumnStyles[2].Width = wide ? 66 : 24;
            expand.Text = wide ? "Restore" : "Expand";
            grid.ResumeLayout();
        };
        grid.Controls.Add(Header(Header(Heading("Markdown"), expand), _selectText), 2, 0);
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
        grid.Controls.Add(Header(_copy, _save), 2, 2);
        Controls.Add(grid);
        _previous.Click += (_, _) => MovePage(-1);
        _next.Click += (_, _) => MovePage(1);
        _left.SelectedPage += () => Choose(false);
        _right.SelectedPage += () => Choose(true);
        _text.MouseUp += (_, _) => _copy.Text = _text.SelectionLength > 0 ? "Copy selection" : "Copy .md";
        _text.DoubleClick += (_, _) =>
        {
            if (_text.SelectionLength > 0 && _copy.Enabled) CopyText();
        };
        _copy.Click += (_, _) => CopyText();
        Disposed += (_, _) =>
        {
            _codeFont.Dispose();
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
        _view.Reset();
        _ocr = null;
        _save.Enabled = _selectText.Enabled = false;
        var index = _pages.Images.IndexOf(page);
        _number.Text = $"Page {index + 1} of {_pages.Images.Count}";
        _previous.Visible = _next.Visible = _pages.Images.Count > 1;
        _previous.Enabled = index > 0;
        _next.Enabled = index + 1 < _pages.Images.Count;
        _left.Image?.Dispose();
        _right.Image?.Dispose();
        _left.Image = _right.Image = null;
        _left.Enabled = _right.Enabled = _copy.Enabled = false;
        _copy.Text = "Copy .md";
        _original.Text = "Original";
        _processed.Text = "Processing…";
        if (page.OriginalText != null) ShowText(page.OriginalText);
        else _text.Text = "Reading text…";
        try
        {
            await _prepare(page);
            if (IsDisposed || _generation != generation || page.IsDisposed) return;
            var pair = page.Comparison;
            using var original = pair?.Original.Clone() ?? page.GetClonedImage();
            using var processed = pair?.Processed.Clone();
            var left = await Task.Run(() =>
            {
                if (pair == null) return Render(original);
                using var stream = new MemoryStream(pair.AlignedPreview);
                using var bitmap = new Bitmap(stream);
                return new Bitmap(bitmap);
            });
            if (IsDisposed || _generation != generation) { left.Dispose(); return; }
            _left.Image = left;
            _left.Enabled = true;
            if (processed != null)
            {
                var right = await Task.Run(() => Render(processed));
                if (IsDisposed || _generation != generation) { right.Dispose(); return; }
                _right.Image = right;
                _right.Enabled = true;
            }
            _original.Text = pair == null ? "Original" : pair.UseProcessed ? "Original · aligned" : "Original · aligned   ✓";
            _processed.Text = pair == null ? "Cleanup unavailable" : pair.UseProcessed ? "Processed   ✓" : "Processed";
            ShowText(pair?.Text ?? page.OriginalText ?? new ScanText("", page.ProcessingError));
        }
        catch (Exception ex)
        {
            if (!IsDisposed && _generation == generation) _text.Text = ex.Message;
        }
    }

    private static TableLayoutPanel Header(Control left, Button right)
    {
        var row = new TableLayoutPanel { ColumnCount = 2, Dock = DockStyle.Fill, AutoSize = true, Margin = Padding.Empty };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        right.Margin = new Padding(2, 3, 2, 3);
        row.Controls.Add(left, 0, 0);
        row.Controls.Add(right, 1, 0);
        return row;
    }

    private void SaveMarkdown()
    {
        if (_page == null || _ocr == null) return;
        using var dialog = new SaveFileDialog
        {
            Filter = "Markdown (*.md)|*.md", DefaultExt = "md", FileName = $"Scan-{_pages.Images.IndexOf(_page)+1}.md"
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try { File.WriteAllText(dialog.FileName, _ocr.Markdown); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, ex.Message, "Could not save Markdown");
        }
    }

    private void ShowText(ScanText result)
    {
        _ocr = result;
        _selectText.Enabled = _save.Enabled = result.Markdown.Length > 0;
        _copy.Text = "Copy .md";
        _text.Font = _codeFont;
        _text.WordWrap = false;
        _text.ScrollBars = ScrollBars.Both;
        _text.Text = result.Error ?? (result.Markdown.Length == 0 ? "No text detected." : result.Markdown.ReplaceLineEndings());
        _text.Select(0, 0);
        _copy.Enabled = _save.Enabled;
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
        using var stream = image.SaveToMemoryStream(ImageFileFormat.Bmp);
        stream.Position = 0;
        using var bitmap = new Bitmap(stream);
        return new Bitmap(bitmap);
    }

    private static Label Heading(string text) => new()
    {
        Font = new Font("Segoe UI Semibold", 10), AutoSize = true, Padding = Padding.Empty, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Text = text, AutoEllipsis = true
    };

    private static Button Choice(string text) => new()
    {
        Text = text, Dock = DockStyle.Fill, FlatStyle = FlatStyle.Flat, AutoSize = true, Padding = new Padding(2), BackColor = Color.FromArgb(62, 69, 79),
        Enabled = false, Margin = new Padding(3, 10, 3, 3), FlatAppearance = { BorderSize = 0 }, Cursor = Cursors.Hand
    };
}
