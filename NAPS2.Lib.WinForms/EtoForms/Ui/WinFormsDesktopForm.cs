using System.ComponentModel;
using System.Drawing;
using System.Linq.Expressions;
using Eto.Forms;
using Eto.WinForms;
using Eto.WinForms.Forms.ToolBar;
using NAPS2.EtoForms.Desktop;
using NAPS2.EtoForms.Layout;
using NAPS2.EtoForms.Notifications;
using NAPS2.EtoForms.Widgets;
using NAPS2.EtoForms.WinForms;
using NAPS2.Scan;
using NAPS2.Pdf;
using NAPS2.WinForms;
using WF = System.Windows.Forms;

namespace NAPS2.EtoForms.Ui;

public class WinFormsDesktopForm : DesktopForm
{
    private readonly Dictionary<DesktopToolbarMenuType, WF.ToolStripSplitButton> _menuButtons = new();
    private readonly ToolbarFormatter _toolbarFormatter = new(new StringWrapper());
    private readonly WF.Form _form;
    private WF.ToolStrip _mainToolStrip = null!;
    private WF.ToolStrip _profilesToolStrip = null!;
    private WF.ToolStripContainer _container = null!;

    public WinFormsDesktopForm(
        ScanningContext context,
        Naps2Config config,
        DesktopKeyboardShortcuts keyboardShortcuts,
        NotificationManager notificationManager,
        CultureHelper cultureHelper,
        ColorScheme colorScheme,
        IProfileManager profileManager,
        UiImageList imageList,
        ThumbnailController thumbnailController,
        UiThumbnailProvider thumbnailProvider,
        DesktopController desktopController,
        IDesktopScanController desktopScanController,
        ImageListActions imageListActions,
        ImageListViewBehavior imageListViewBehavior,
        DesktopFormProvider desktopFormProvider,
        IDesktopSubFormController desktopSubFormController,
        Lazy<DesktopCommands> commands,
        Sidebar sidebar,
        IIconProvider iconProvider,
        EditWithController editWithController,
        PreviewPane previewPane)
        : base(config, keyboardShortcuts, notificationManager, cultureHelper, colorScheme, profileManager, imageList,
            thumbnailController, thumbnailProvider, desktopController, desktopScanController, imageListActions,
            imageListViewBehavior, desktopFormProvider, desktopSubFormController, commands, sidebar, iconProvider,
            editWithController, previewPane)
    {
        _context = context;
        _form = this.ToNative();
        _form.FormClosing += OnFormClosing;
        if (PageComparison.HasEnglish)
        {
            PrepareAutoSave = source =>
            {
                try
                {
                    var result = PageComparison.Create(context, source, config.Get(c => c.AutoCropReview));
                    result.UseProcessed = true;
                    return result;
                }
                catch (Exception)
                {
                    // Keep the acquired page available even if cleanup fails.
                    return null;
                }
            };
            ReviewExisting = OpenReview;
            imageList.ImagesUpdated += (_, _) => Invoker.Current.InvokeDispatch(() =>
            {
                if (_form.IsDisposed) return;
                if (_zip != null) _zip.Enabled = !_savingZip && imageList.Images.Count > 0;
                foreach (var page in imageList.Images)
                {
                    if (page.Comparison == null && page.Processing == null && !page.IsDisposed)
                        QueuePage(context, page, !config.Get(c => c.SkipScanCleanup), true);
                }
            });
            NativeListView.DrawItem += DrawProgress;
            _animation.Tick += (_, _) =>
            {
                if (!ImageList.Images.Any(p => p.IsProcessing)) _animation.Stop();
                NativeListView.Invalidate();
            };
            _form.Disposed += (_, _) => _animation.Dispose();
        }

        // TODO: Remove this if https://github.com/picoe/Eto/issues/2601 is fixed
        NativeListView.KeyDown += (_, e) => OnKeyDown(new KeyEventArgs(e.KeyData.ToEto(), KeyEventType.KeyDown));

        Load += (_, _) => colorScheme.ColorSchemeChanged += ColorSchemeChanged;
        UnLoad += (_, _) => colorScheme.ColorSchemeChanged -= ColorSchemeChanged;
    }

    private readonly WF.Timer _animation = new() { Interval = 75 };
    private readonly System.Threading.SemaphoreSlim _workers = new(2);
    private ScanReviewOverlay? _review;
    protected override bool ReviewOpen => _review != null;

    private void QueuePage(ScanningContext context, UiImage page, bool cleanup, bool apply)
    {
        page.Processing = ProcessPage();
        _animation.Start();
        Commands.UpdateState();

        async Task ProcessPage()
        {
            using var source = page.GetClonedImage();
            await _workers.WaitAsync();
            try
            {
                if (page.IsDisposed) return;
                if (!cleanup)
                {
                    page.OriginalText = await Task.Run(() => PageComparison.ReadOriginal(source));
                    return;
                }
                var autoCrop = Config.Get(c => c.AutoCropReview);
                var pair = await Task.Run(() => PageComparison.Create(context, source, autoCrop));
                if (page.IsDisposed || _form.IsDisposed)
                {
                    pair.Dispose();
                    return;
                }
                page.Comparison = pair;
                using var current = page.GetClonedImage();
                if (apply && !page.KeepOriginal && current.Equals(source))
                {
                    pair.UseProcessed = true;
                    page.ReplaceInternalImage(pair.Processed.Clone());
                }
            }
            catch (Exception ex)
            {
                page.ProcessingError = ex.Message;
                if (page.OriginalText == null && !page.IsDisposed)
                {
                    try { page.OriginalText = await Task.Run(() => PageComparison.ReadOriginal(source)); }
                    catch (Exception error) { page.ProcessingError = error.Message; }
                }
            }
            finally
            {
                _workers.Release();
                if (!_form.IsDisposed) _form.BeginInvoke(() =>
                {
                    Commands.UpdateState();
                    NativeListView.Invalidate();
                });
            }
        }
    }

    private void DrawProgress(object? sender, WF.DrawListViewItemEventArgs e)
    {
        if (e.Item.Tag is not UiImage page || (!page.IsProcessing && page.ProcessingError == null)) return;
        int size = (int)(38 * NativeListView.DeviceDpi / 96f);
        var rect = new Rectangle(e.Bounds.Right - size - 8, e.Bounds.Top + 8, size, size);
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var brush = new SolidBrush(Color.FromArgb(28, 39, 53));
        g.FillEllipse(brush, rect);
        using var pen = new Pen(page.IsProcessing ? Color.DeepSkyBlue : Color.Orange, size / 12f);
        g.DrawArc(pen, rect, (Environment.TickCount64 / 3) % 360, page.IsProcessing ? 270 : 360);
        WF.TextRenderer.DrawText(g, page.IsProcessing ? (e.ItemIndex + 1).ToString() : "!",
            NativeListView.Font, rect, Color.White, WF.TextFormatFlags.HorizontalCenter | WF.TextFormatFlags.VerticalCenter);
    }

    private readonly ScanningContext _context;
    private WF.ToolStripSplitButton? _zip;
    private bool _savingZip;

    private async Task PreparePage(UiImage item)
    {
        if (item.Processing != null) await item.Processing;
        if (!item.IsDisposed && item.Comparison == null && item.ProcessingError == null)
        {
            QueuePage(_context, item, true, false);
            await item.Processing!;
        }
    }

    private async void SaveZip(bool images)
    {
        var pages = ImageList.Images;
        if (_savingZip || pages.Count == 0) return;
        using var dialog = new WF.SaveFileDialog
        {
            Filter = "ZIP archive (*.zip)|*.zip", DefaultExt = "zip",
            FileName = $"Scan_{DateTime.Now:yyyyMMdd}.zip"
        };
        if (dialog.ShowDialog(_form) != WF.DialogResult.OK) return;
        _savingZip = true;
        _zip!.Enabled = false;
        var originals = new List<ProcessedImage>();
        var processedPages = new List<ProcessedImage>();
        var temporary = dialog.FileName + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var archive = new System.IO.Compression.ZipArchive(output, System.IO.Compression.ZipArchiveMode.Create))
            {
                for (var i = 0; i < pages.Count; i++)
                {
                    _zip.Text = $"{i+1} / {pages.Count}";
                    var page = pages[i];
                    await PreparePage(page);
                    if (page.IsDisposed || page.Comparison is not { } pair)
                        throw new IOException($"Could not process page {i+1}. " + page.ProcessingError);
                    if (pair.Text.Error != null) throw new IOException(pair.Text.Error);
                    originals.Add(pair.Original.Clone());
                    processedPages.Add(pair.Processed.Clone());
                    var name = $"page-{i+1:D4}";
                    await Task.Run(() =>
                    {
                        if (images)
                        {
                            WritePng("original", originals[i]);
                            WritePng("processed", processedPages[i]);
                        }
                        using var writer = new StreamWriter(archive.CreateEntry($"markdown/{name}.md").Open());
                        writer.Write(pair.Text.Markdown);

                        void WritePng(string directory, ProcessedImage source)
                        {
                            using var rendered = source.Render();
                            using var png = rendered.SaveToMemoryStream(ImageFileFormat.Png);
                            using var entry = archive.CreateEntry($"{directory}/{name}.png",
                                System.IO.Compression.CompressionLevel.NoCompression).Open();
                            png.WriteTo(entry);
                        }
                    });
                }
                if (!images)
                {
                    var exporter = new PdfExporter(_context);
                    await WritePdf("original.pdf", originals);
                    await WritePdf("processed.pdf", processedPages);

                    async Task WritePdf(string name, List<ProcessedImage> sources)
                    {
                        _zip.Text = name;
                        using var pdf = new MemoryStream();
                        if (!await exporter.Export(pdf, sources, ocrParams: Config.DefaultOcrParams()))
                            throw new IOException($"Could not create {name}");
                        using var entry = archive.CreateEntry(name, System.IO.Compression.CompressionLevel.NoCompression).Open();
                        pdf.Position = 0;
                        await pdf.CopyToAsync(entry);
                    }
                }
            }
            File.Move(temporary, dialog.FileName, true);
        }
        catch (Exception error)
        {
            WF.MessageBox.Show(_form, error.Message, "Could not save ZIP");
        }
        finally
        {
            foreach (var image in originals) image.Dispose();
            foreach (var image in processedPages) image.Dispose();
            try { File.Delete(temporary); } catch (IOException) { }
            _savingZip = false;
            _zip.Text = "Save ZIP";
            _zip.Enabled = ImageList.Images.Count > 0;
        }
    }

    private Task UpdateCrop(UiImage page, ScanBounds? bounds)
    {
        var pair = page.Comparison!;
        int revision = ++pair.CropRevision;
        page.Processing = ApplyAsync();
        _animation.Start();
        Commands.UpdateState();
        return page.Processing;

        async Task ApplyAsync()
        {
            using var source = pair.FullProcessed.Clone();
            await Task.Delay(180);
            if (page.IsDisposed || revision != pair.CropRevision) return;
            await _workers.WaitAsync();
            try
            {
                if (page.IsDisposed || revision != pair.CropRevision) return;
                var result = await Task.Run(() =>
                {
                    using var full = source.Render();
                    using var aligned = _context.ImageContext.Load(new MemoryStream(pair.AlignedPreview));
                    return pair.MakeCrop(_context, full, aligned, bounds);
                });
                if (page.IsDisposed || revision != pair.CropRevision || _form.IsDisposed)
                {
                    result.Image?.Dispose();
                    return;
                }
                pair.SetCrop(bounds, result);
                if (pair.UseProcessed) page.ReplaceInternalImage(pair.Processed.Clone());
                page.ProcessingError = null;
            }
            catch (Exception ex)
            {
                if (!page.IsDisposed && revision == pair.CropRevision) page.ProcessingError = ex.Message;
            }
            finally
            {
                _workers.Release();
                if (!_form.IsDisposed) _form.BeginInvoke(() =>
                {
                    Commands.UpdateState();
                    NativeListView.Invalidate();
                });
            }
        }
    }

    private void OpenReview(UiImage page)
    {
        if (_review != null) return;
        _review = new ScanReviewOverlay(ImageList, PreparePage, UpdateCrop, (item, processed) =>
        {
            if (item.Comparison is not { } pair)
            {
                item.KeepOriginal = !processed;
                return;
            }
            if (pair.UseProcessed == processed) return;
            using var source = item.GetClonedImage();
            var change = new VersionChange(item, pair, pair.UseProcessed, source.TransformState, source.Metadata);
            ImageList.PushUndoElement(change);
            change.ApplyRedo();
            Commands.UpdateState();
        });
        _review.Disposed += (_, _) =>
        {
            _review = null;
            if (!_form.IsDisposed) NativeListView.Focus();
        };
        _review.Open(_form, _container, page);
    }

    private sealed class VersionChange(UiImage page, PageComparison pair, bool before,
        TransformState transforms, ImageMetadata metadata) : IUndoElement
    {
        public void ApplyUndo()
        {
            if (page.IsDisposed) return;
            pair.UseProcessed = before;
            var previous = before ? pair.Processed : pair.Original;
            page.ReplaceInternalImage(previous.WithTransformState(transforms).WithMetadata(metadata, true));
        }

        public void ApplyRedo()
        {
            if (page.IsDisposed) return;
            pair.UseProcessed = !before;
            page.ReplaceInternalImage((before ? pair.Original : pair.Processed).Clone());
        }
    }

    private void ColorSchemeChanged(object? sender, EventArgs e)
    {
        Invoker.Current.Invoke(WinFormsHacks.ClearCachedBrushesAndPens);
        Invoker.Current.InvokeDispatch(() =>
        {
            if (WF.Application.OpenForms.Count == 1)
            {
                // Reload the form as WinForms dark mode doesn't dynamically switch everything
                SetCulture(Config.Get(c => c.Culture) ?? "en");
            }
        });
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Don't do anything here as we have a separate FormClosing event handler
        // That allows us to check the close reason (which Eto doesn't provide)
    }

    internal WF.ToolStrip MainToolStrip => _mainToolStrip;

    private void OnFormClosing(object? sender, WF.FormClosingEventArgs e)
    {
        if (_savingZip) { e.Cancel = true; return; }
        if (!_desktopController.PrepareForClosing(e.CloseReason == WF.CloseReason.UserClosing))
        {
            e.Cancel = true;
        }
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);

        NativeListView.TabIndex = 7;
        NativeListView.BorderStyle = WF.BorderStyle.None;
    }

    protected override void OnShown(EventArgs e)
    {
        EtoPlatform.Current.AttachDpiDependency(this,
            scale => _toolbarFormatter.RelayoutToolbar(_mainToolStrip, scale));
        NativeListView.Focus();
        base.OnShown(e);
    }

    protected override LayoutElement GetControlButtons()
    {
        // Disabled buttons don't prevent click events from being sent to the listview below the button, so without this
        // "mouse catcher" control you could e.g. spam click zoom out until it's maxed and then accidentally keep
        // clicking and change the listview selection.
        var mouseCatcher = new WF.Button
        {
            BackColor = Color.White,
            Size = new Size(45, 23),
            FlatStyle = WF.FlatStyle.Flat
        };
        return L.Row(
            GetSidebarButton(),
            L.Overlay(
                L.Row(mouseCatcher.ToEto().AlignTrailing()),
                GetZoomButtons()
            )
        );
    }

    private WF.ListView NativeListView => ((WinFormsListView<UiImage>) _listView).NativeControl;

    protected override void CreateToolbarsAndMenus()
    {
        if (ToolBar == null)
        {
            ToolBar = new ToolBar();
            ConfigureToolbars();
        }
        _mainToolStrip.SuspendLayout();
        base.CreateToolbarsAndMenus();
        if (PageComparison.HasEnglish)
        {
            _zip = new WF.ToolStripSplitButton
            {
                Text = "Save ZIP", Enabled = ImageList.Images.Count > 0,
                TextImageRelation = WF.TextImageRelation.ImageAboveText
            };
            _zip.ButtonClick += (_, _) => SaveZip(false);
            var imageZip = new WF.ToolStripMenuItem("Save ZIP as images");
            imageZip.Click += (_, _) => SaveZip(true);
            _zip.DropDownItems.Add(imageZip);
            EtoPlatform.Current.AttachDpiDependency(this, scale =>
            {
                _zip.DropDownButtonWidth = (int) (scale * 15);
                _zip.Image?.Dispose();
                _zip.Image = ZipIcon((int) (32 * scale));
                imageZip.Image = _iconProvider.GetIcon("pictures", IconScenario.Menu, scale).ToSD();
            });
            _mainToolStrip.Items.Insert(Math.Min(3, _mainToolStrip.Items.Count), _zip);
        }
        _mainToolStrip.ResumeLayout();
    }

    private static Bitmap ZipIcon(int size)
    {
        var icon = new Bitmap(size, size);
        using var g = Graphics.FromImage(icon);
        g.ScaleTransform(size / 32f, size / 32f);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.FillPolygon(Brushes.WhiteSmoke, new Point[] { new(4, 1), new(23, 1), new(29, 7), new(29, 30), new(4, 30) });
        g.FillPolygon(Brushes.Silver, new Point[] { new(23, 1), new(23, 7), new(29, 7) });
        for (int i = 0; i < 6; i++)
            g.FillRectangle(Brushes.SlateGray, 13 + i % 2 * 3, 1 + i * 2, 4, 2);
        g.DrawRectangle(Pens.DarkSlateGray, 14, 13, 5, 4);
        g.FillRectangle(Brushes.RoyalBlue, 4, 19, 25, 11);
        using var font = new Font("Segoe UI", 9, FontStyle.Bold, GraphicsUnit.Pixel);
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString("ZIP", font, Brushes.White, new RectangleF(4, 18, 25, 12), format);
        return icon;
    }

    protected override void RecreateToolbarsAndMenus()
    {
        base.RecreateToolbarsAndMenus();
        _toolbarFormatter.RelayoutToolbar(_mainToolStrip, EtoPlatform.Current.GetScaleFactor(this));
    }

    protected override void ConfigureToolbars()
    {
        _container = new WF.ToolStripContainer();
        _mainToolStrip = ((ToolBarHandler) ToolBar.Handler).Control;
        _profilesToolStrip = new WF.ToolStrip();

        _mainToolStrip.ShowItemToolTips = false;
        _mainToolStrip.TabStop = true;
        EtoPlatform.Current.AttachDpiDependency(this,
            scale => _mainToolStrip.ImageScalingSize = new Size((int) (32 * scale), (int) (32 * scale)));

        _profilesToolStrip.ShowItemToolTips = false;
        _profilesToolStrip.TabStop = true;
        _profilesToolStrip.Location = new Point(0, 1000);
        EtoPlatform.Current.AttachDpiDependency(this,
            scale => _profilesToolStrip.ImageScalingSize = new Size((int) (16 * scale), (int) (16 * scale)));

        var contextMenu = PageComparison.HasEnglish ? null :
            (WF.ContextMenuStrip) C.ContextMenu(this, GetToolbarContextMenuProvider()).ControlObject;
        _mainToolStrip.ContextMenuStrip = contextMenu;
        _profilesToolStrip.ContextMenuStrip = contextMenu;
        foreach (var panel in _container.Controls.OfType<WF.ToolStripPanel>())
        {
            // Allow tabbing through the toolbar for accessibility
            WinFormsHacks.SetControlStyle(panel, WF.ControlStyles.Selectable, true);
            panel.ContextMenuStrip = contextMenu;
        }

        // We defer this to the Load event because otherwise with RTL languages we get a very weird crash (.NET bug not
        // preset with .NET framework). Ideally I could file an issue but it's very hard to get a minimum reproducible
        // test case.
        // See https://github.com/cyanfish/naps2/issues/586
        Load += (_, _) =>
        {
            _container.TopToolStripPanel.Controls.Add(_mainToolStrip);
            _mainToolStrip.ParentChanged += (_, _) =>
            {
                _toolbarFormatter.RelayoutToolbar(_mainToolStrip, EtoPlatform.Current.GetScaleFactor(this));
                LayoutController.Invalidate();
                SyncToolStripLocation(_mainToolStrip, c => c.DesktopToolStripDock);
            };
            PlaceToolbars();
            _profilesToolStrip.ParentChanged += (_, _) =>
            {
                LayoutController.Invalidate();
                SyncToolStripLocation(_profilesToolStrip, c => c.ProfilesToolStripDock);
            };
        };
    }

    private void SyncToolStripLocation(WF.ToolStrip toolStrip, Expression<Func<CommonConfig, DockStyle>> accessor)
    {
        // Save the position if the user drags the toolbar to a different dock
        if (toolStrip.Parent?.Dock.ToConfig() is { } dock && dock != ToolbarConfig.Get(accessor))
        {
            Config.User.Set(accessor, dock);
        }
    }

    public override void PlaceToolbars()
    {
        if (ToolbarConfig.Get(c => c.ShowProfilesToolbar) && _profilesToolStrip.Parent == null)
        {
            _container.TopToolStripPanel.Controls.Add(_profilesToolStrip);
        }
        if (!ToolbarConfig.Get(c => c.ShowProfilesToolbar) && _profilesToolStrip.Parent != null)
        {
            _profilesToolStrip.Parent.Controls.Remove(_profilesToolStrip);
        }
        SetDock(_mainToolStrip, ToolbarConfig.Get(c => c.DesktopToolStripDock));
        if (_profilesToolStrip.Parent != null)
        {
            SetDock(_profilesToolStrip, ToolbarConfig.Get(c => c.ProfilesToolStripDock));
        }
    }

    protected override void UpdateProfilesToolbar()
    {
        var toolbarItems = _profilesToolStrip.Items;
        var profiles = _profileManager.Profiles;
        var extra = toolbarItems.Count - profiles.Count;
        var missing = profiles.Count - toolbarItems.Count;
        for (int i = 0; i < extra; i++)
        {
            toolbarItems.RemoveAt(toolbarItems.Count - 1);
        }
        for (int i = 0; i < missing; i++)
        {
            var item = new WF.ToolStripButton
            {
                TextImageRelation = WF.TextImageRelation.ImageBeforeText,
                ImageAlign = ContentAlignment.MiddleLeft,
                TextAlign = ContentAlignment.MiddleLeft
            };
            EtoPlatform.Current.AttachIconDependency(this,
                scale => item.Image = _iconProvider.GetIcon("control_play_blue", IconScenario.SmallToolbar, scale).ToSD());
            item.Click += (_, _) => _desktopScanController.ScanWithProfile((ScanProfile) item.Tag!);
            toolbarItems.Add(item);
        }
        for (int i = 0; i < profiles.Count; i++)
        {
            var profile = profiles[i];
            var item = toolbarItems[i];
            item.Tag = profile;
            var text = profile.DisplayName.Replace("&", "&&");
            if (item.Text != text)
            {
                item.Text = text;
            }
        }
    }

    protected override void BuildLayout()
    {
        base.BuildLayout();

        var wfContent = LayoutController.Container.ToNative();
        wfContent.Dock = WF.DockStyle.Fill;
        var etoContainer = _container.ToEto();
        Content = etoContainer;
        _container.ContentPanel.Controls.Add(wfContent);

        DrawContentBorders();
    }

    private void DrawContentBorders()
    {
        var pen = new Pen(_colorScheme.SeparatorColor.ToSD());

        var splitter = ((LayoutSidePanel) LayoutController.Content!).Splitter;
        var panel1 = (WF.Panel) splitter.Panel1.ToNative();
        var panel2 = (WF.Panel) splitter.Panel2.ToNative();
        var split = (WF.SplitContainer) splitter.ToNative();
        // Draw horizontal lines at the top of the content (below the toolbar) and a vertical line at the sidebar split point
        // TODO: Improve this for when the toolbars are in non-standard positions (i.e. not the top)
        // TODO: Consider if it's worth widening the border for high-dpi
        panel1.Paint += (_, args) =>
        {
            args.Graphics.DrawLine(pen, panel1.Left, panel1.Top, panel1.Right, panel1.Top);
        };
        split.Paint += (_, args) =>
        {
            args.Graphics.DrawLine(pen, split.Left, split.Top, split.Right, split.Top);
            args.Graphics.DrawLine(pen, splitter.Position + 2, split.Top, splitter.Position + 2, split.Bottom);
        };
        panel2.Paint += (_, args) =>
        {
            args.Graphics.DrawLine(pen, panel2.Left, panel2.Top, panel2.Right, panel2.Top);
        };
    }

    protected override void SetThumbnailSpacing(int thumbnailSize, float scale)
    {
        const int MIN_PADDING = 6;
        const int MAX_PADDING = 66;
        // Linearly scale the padding with the thumbnail size
        int padding = MIN_PADDING + (MAX_PADDING - MIN_PADDING) * (thumbnailSize - ThumbnailSizes.MIN_SIZE) /
            (ThumbnailSizes.MAX_SIZE - ThumbnailSizes.MIN_SIZE);
        int hSpacing = thumbnailSize + padding;
        int vSpacing = thumbnailSize + padding * 2;
        WinFormsHacks.SetListSpacing(NativeListView,
            (int) Math.Round(hSpacing * scale),
            (int) Math.Round(vSpacing * scale));
    }

    protected override void CreateToolbarButton(Command command)
    {
        var item = new WF.ToolStripButton
        {
            TextImageRelation = WF.TextImageRelation.ImageAboveText
        };
        ApplyCommand(item, command);
        _mainToolStrip.Items.Add(item);
    }

    protected override void CreateToolbarButtonWithMenu(Command command, DesktopToolbarMenuType menuType,
        MenuProvider menu)
    {
        var item = new WF.ToolStripSplitButton
        {
            TextImageRelation = WF.TextImageRelation.ImageAboveText
        };
        EtoPlatform.Current.AttachDpiDependency(this, scale => item.DropDownButtonWidth = (int) (scale * 15));
        ApplyCommand(item, command);
        _mainToolStrip.Items.Add(item);
        if (PageComparison.HasEnglish && menuType == DesktopToolbarMenuType.SavePdf)
        {
            item.Text = "Save PDF";
            var images = new WF.ToolStripMenuItem("Save as images");
            images.Click += (_, _) => Commands.SaveAllImages.Execute();
            EtoPlatform.Current.AttachIconDependency(this,
                scale => images.Image = _iconProvider.GetIcon("pictures", IconScenario.Menu, scale).ToSD());
            item.DropDownItems.Add(images);
        }
        else menu.Handle(subItems => SetUpMenu(item, subItems));
        _menuButtons[menuType] = item;
    }

    private void SetUpMenu(WF.ToolStripDropDownItem item, List<MenuProvider.Item> subItems)
    {
        item.DropDown.SuspendLayout();
        item.DropDownItems.Clear();
        foreach (var subItem in subItems)
        {
            switch (subItem)
            {
                case MenuProvider.SeparatorItem:
                    item.DropDownItems.Add(new WF.ToolStripSeparator());
                    break;
                case MenuProvider.CommandItem commandSubItem:
                    item.DropDownItems.Add(ApplyCommand(new WF.ToolStripMenuItem
                    {
                        ImageScaling = WF.ToolStripItemImageScaling.None
                    }, commandSubItem.Command));
                    break;
                case MenuProvider.SubMenuItem subMenuSubItem:
                    var subMenu = new WF.ToolStripMenuItem();
                    ApplyCommand(subMenu, subMenuSubItem.Command);
                    // TODO: If submenus are dynamic this will memory leak or something
                    subMenuSubItem.MenuProvider.Handle(subSubItems => SetUpMenu(subMenu, subSubItems));
                    item.DropDownItems.Add(subMenu);
                    break;
            }
        }
        // Only relayout if the menu is already visible
        item.DropDown.ResumeLayout(item.DropDown.IsHandleCreated);
    }

    protected override void CreateToolbarMenu(Command command, MenuProvider menu)
    {
        var item = new WF.ToolStripDropDownButton
        {
            TextImageRelation = WF.TextImageRelation.ImageAboveText,
            ShowDropDownArrow = false
        };
        ApplyCommand(item, command);
        _mainToolStrip.Items.Add(item);
        menu.Handle(subItems => SetUpMenu(item, subItems));
    }

    protected override void CreateToolbarStackedButtons(Command command1, Command command2)
    {
        var item = new ToolStripDoubleButton
        {
            FirstText = command1.ToolBarText,
            SecondText = command2.ToolBarText
        };
        item.AccessibleName = string.Join(" ", command1.ToolBarText, command2.ToolBarText);
        EtoPlatform.Current.AttachIconDependency(this, scale =>
        {
            item.FirstImage = ((ActionCommand) command1).GetIconImage(IconScenario.SmallToolbar, scale).ToSD();
            item.SecondImage = ((ActionCommand) command2).GetIconImage(IconScenario.SmallToolbar, scale).ToSD();
        });
        command1.EnabledChanged += (_, _) => item.Enabled = command1.Enabled;
        item.FirstClick += (_, _) => command1.Execute();
        item.SecondClick += (_, _) => command2.Execute();
        _mainToolStrip.Items.Add(item);
    }

    private WF.ToolStripItem ApplyCommand(WF.ToolStripItem item, Command command)
    {
        void SetItemText() => item.Text = item is WF.ToolStripMenuItem ? command.MenuText : command.ToolBarText;
        EtoPlatform.Current.AttachIconDependency(this,
            scale => item.Image = ((ActionCommand) command).GetIconImage(
                    item is WF.ToolStripMenuItem ? IconScenario.Menu : IconScenario.Toolbar, scale)
                .ToSD());
        SetItemText();
        if (command is ActionCommand actionCommand)
        {
            actionCommand.TextChanged += (_, _) => SetItemText();
        }
        // TODO: We want a better way of determining which keyboard shortcuts are worth showing
        // Ideally we could show them all, but it can be really distracting. So only showing F2/F3 etc. right now.
        if (item is WF.ToolStripMenuItem menuItem && !command.Shortcut.ToString().Contains(","))
        {
            var swfKeys = command.Shortcut.ToSWF();
            if (WF.ToolStripManager.IsValidShortcut(swfKeys))
            {
                menuItem.ShortcutKeys = swfKeys;
            }
        }
        command.EnabledChanged += (_, _) => item.Enabled = command.Enabled;
        if (item is WF.ToolStripSplitButton button)
        {
            button.ButtonClick += (_, _) => command.Execute();
        }
        else
        {
            item.Click += (_, _) => command.Execute();
        }
        return item;
    }

    protected override void CreateToolbarSeparator()
    {
        _mainToolStrip.Items.Add(new WF.ToolStripSeparator());
    }

    public override void ShowToolbarMenu(DesktopToolbarMenuType menuType)
    {
        _menuButtons.Get(menuType)?.ShowDropDown();
    }

    private void SetDock(WF.ToolStrip toolStrip, DockStyle dock)
    {
        var wfDock = dock.ToWinForms();
        var panel = _container.Controls.OfType<WF.ToolStripPanel>().FirstOrDefault(x => x.Dock == wfDock);
        if (panel != null)
        {
            toolStrip.Parent = panel;
        }
        toolStrip.Parent!.TabStop = true;
    }
}