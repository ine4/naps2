using DockStyle = System.Windows.Forms.DockStyle;
using System.Drawing;
using System.Windows.Forms;
using NAPS2.Images;
using NAPS2.Images.Gdi;

namespace NAPS2.EtoForms.Ui;

internal sealed class ScanReviewOverlay : UserControl
{
    private readonly ReviewViewport _view = new();
    private readonly ScanPreview _preview;
    private bool _loadingDetail;
    private readonly Font _codeFont = new("Consolas", 9);
    private readonly CheckBox _crop = new()
    {
        Text = "Auto crop", AutoSize = true, Dock = DockStyle.Fill, Cursor = Cursors.Hand, Enabled = false
    };
    private readonly Func<UiImage, ScanBounds?, Task> _updateCrop;
    private bool _settingCrop;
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
    public ScanReviewOverlay(UiImageList pages, Func<UiImage, Task> prepare,
        Func<UiImage, ScanBounds?, Task> updateCrop, Action<UiImage, bool> select)
    {
        _preview = new ScanPreview(_view);
        _updateCrop = updateCrop;
        _preview.CropChanged += ChangeCrop;
        _crop.CheckedChanged += (_, _) =>
        {
            if (_settingCrop || _page?.Comparison is not { } pair) return;
            var next = _crop.Checked ? _preview.LastBounds ?? pair.LastCrop ?? pair.Detected : (ScanBounds?)null;
            _preview.SetBoundsForCrop(pair.Frame, next);
            ChangeCrop(next);
        };
        _view.Changed += () =>
        {
            _fit.Text = _view.Zoom == 1 ? "Fit" : $"{_view.Zoom:0.#}×  ·  Fit";
            if (_view.Zoom > 1 && !_loadingDetail && _page?.Comparison is { } pair)
                LoadDetails(pair, _generation);
        };
        _fit.Enabled = true;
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
        grid.Controls.Add(Header(Header(_processed, _crop), _fit), 1, 0);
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
        grid.Controls.Add(_preview, 0, 1);
        grid.SetColumnSpan(_preview, 2);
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
        _preview.SelectedPage += Choose;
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
        _crop.Enabled = false;
        SetCropChecked(false);
        _preview.SetImages(null, null);
        _loadingDetail = false;
        _copy.Enabled = false;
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
            if (pair != null)
            {
                using var left = new MemoryStream(pair.OriginalFit);
                using var right = new MemoryStream(pair.ProcessedFit);
                _preview.SetImages(Decode(left), Decode(right));
                _preview.SetBoundsForCrop(pair.Frame, pair.Crop);
                SetCropChecked(pair.Crop.HasValue);
                _crop.Enabled = true;
            }
            else
            {
                using var original = page.GetClonedImage();
                var bitmap = await Task.Run(() => original.RenderToBitmap());
                if (IsDisposed || _generation != generation) { bitmap.Dispose(); return; }
                _preview.SetImages(bitmap, null);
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

    private static TableLayoutPanel Header(Control left, Control right)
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

    private void SetCropChecked(bool value)
    {
        _settingCrop = true;
        _crop.Checked = value;
        _settingCrop = false;
    }

    private async void ChangeCrop(ScanBounds? bounds)
    {
        if (_page is not { IsDisposed: false, Comparison: { } pair } page) return;
        int generation = _generation;
        _selectText.Enabled = _copy.Enabled = _save.Enabled = false;
        _text.Text = "Reading selection…";
        var pending = _updateCrop(page, bounds);
        await pending;
        if (IsDisposed || page.IsDisposed || generation != _generation || page.Processing != pending) return;
        if (page.ProcessingError != null)
        {
            _preview.SetBoundsForCrop(pair.Frame, pair.Crop);
            SetCropChecked(pair.Crop.HasValue);
            ShowText(new ScanText("", page.ProcessingError));
        }
        else ShowText(pair.Text);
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

    private static Bitmap Decode(Stream stream)
    {
        using var bitmap = new Bitmap(stream);
        return new Bitmap(bitmap);
    }

    private async void LoadDetails(PageComparison pair, int generation)
    {
        _loadingDetail = true;
        Bitmap? left = null, right = null;
        try
        {
            using var image = pair.FullProcessed.Clone();
            await Task.WhenAll(Task.Run(() =>
            {
                using var stream = new MemoryStream(pair.AlignedPreview);
                left = Decode(stream);
            }), Task.Run(() => { right = image.RenderToBitmap(); }));
            if (IsDisposed || generation != _generation) return;
            _preview.SetDetails(left, right);
            left = right = null;
        }
        catch (Exception ex)
        {
            // Keep the fit previews usable if the full-size image cannot be decoded.
            System.Diagnostics.Trace.WriteLine(ex);
        }
        finally
        {
            left?.Dispose();
            right?.Dispose();
        }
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
