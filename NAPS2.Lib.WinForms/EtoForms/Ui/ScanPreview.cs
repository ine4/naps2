using System.Drawing;
using NAPS2.Images;
using System.Windows.Forms;
using DockStyle = System.Windows.Forms.DockStyle;

namespace NAPS2.EtoForms.Ui;

// A single normalized focal point keeps both previews aligned at different sizes.
internal sealed class ReviewViewport
{
    public float Zoom { get; private set; } = 1;
    public PointF Center { get; private set; } = new(.5f, .5f);
    public event Action? Changed;

    public void Move(float zoom, float x, float y)
    {
        Zoom = Math.Clamp(zoom, 1, 32);
        Center = Zoom == 1 ? new(.5f, .5f) : new(Math.Clamp(x, 0, 1), Math.Clamp(y, 0, 1));
        Changed?.Invoke();
    }

    public void Reset() => Move(1, .5f, .5f);
}

internal sealed class ScanPreview : Control
{
    private readonly ReviewViewport _view;
    private Point? _start;
    private PointF _origin;
    private bool _drag;
    private const int Gap = 4;
    private int PaneWidth => Math.Max(1, (ClientSize.Width - Gap) / 2);
    private Bitmap? _left, _right, _detailLeft, _detailRight;
    private int _offset;
    public event Action<bool>? SelectedPage;
    public event Action<ScanBounds?>? CropChanged;
    public ScanBounds? LastBounds { get; private set; }
    private ScanBounds _frame, _initial;
    private ScanBounds? _bounds;
    [Flags]
    private enum Edge { None = 0, Left = 1, Right = 2, Top = 4, Bottom = 8 }
    private Edge _edge;

    public void SetBoundsForCrop(ScanBounds frame, ScanBounds? bounds)
    {
        _frame = frame;
        _bounds = bounds;
        LastBounds = bounds ?? LastBounds;
        Invalidate();
    }

    // Use the full-resolution pixel grid even when drawing the cached fit image.
    private RectangleF CropRect(RectangleF page, ScanBounds b) => RectangleF.FromLTRB(
        PaneWidth + Gap + page.X + page.Width * b.Left / _frame.Width,
        page.Y + page.Height * b.Top / _frame.Height,
        PaneWidth + Gap + page.X + page.Width * b.Right / _frame.Width,
        page.Y + page.Height * b.Bottom / _frame.Height);

    private Edge Hit(Point point)
    {
        if (_bounds is not { } b || point.X < PaneWidth + Gap) return Edge.None;
        var r = CropRect(BoundsAt(_view.Zoom), b);
        float tolerance = 9 * DeviceDpi / 96f;
        if (!RectangleF.Inflate(r, tolerance, tolerance).Contains(point)) return Edge.None;
        float l = Math.Abs(point.X-r.Left), t = Math.Abs(point.Y-r.Top);
        float right = Math.Abs(point.X-r.Right), bottom = Math.Abs(point.Y-r.Bottom);
        var edge = Edge.None;
        if (Math.Min(l,right) <= tolerance) edge |= l < right ? Edge.Left : Edge.Right;
        if (Math.Min(t,bottom) <= tolerance) edge |= t < bottom ? Edge.Top : Edge.Bottom;
        return edge;
    }

    private static Cursor HandleCursor(Edge edge) => edge switch
    {
        Edge.Left or Edge.Right => Cursors.SizeWE,
        Edge.Top or Edge.Bottom => Cursors.SizeNS,
        Edge.None => Cursors.Hand,
        _ => edge == (Edge.Left | Edge.Top) || edge == (Edge.Right | Edge.Bottom)
            ? Cursors.SizeNWSE : Cursors.SizeNESW
    };

    private void DrawCrop(Graphics g, Bitmap left, Bitmap right, RectangleF visible, RectangleF source,
        RectangleF page, ScanBounds bounds)
    {
        var area = CropRect(page, bounds);
        var state = g.Save();
        g.SetClip(new Rectangle(PaneWidth + Gap, 0, PaneWidth, Height));
        g.DrawImage(left, visible, source, GraphicsUnit.Pixel);
        using var shade = new SolidBrush(Color.FromArgb(158, 12, 20, 32));
        g.FillRectangle(shade, visible);
        var outside = g.Save();
        g.IntersectClip(area);
        g.DrawImage(right, visible, source, GraphicsUnit.Pixel);
        g.Restore(outside);
        float unit = DeviceDpi / 96f;
        using var outline = new Pen(Color.FromArgb(14, 62, 94), 3 * unit);
        using var accent = new Pen(Color.FromArgb(55, 211, 253), 1.7f * unit);
        g.DrawRectangle(outline, area);
        g.DrawRectangle(accent, area);
        void Handle(float x, float y, float w, float h)
        {
            var r = new RectangleF(x-w*unit/2, y-h*unit/2, w*unit, h*unit);
            g.FillRectangle(Brushes.White, r);
            g.DrawRectangle(accent, r);
        }
        foreach (float x in new[] { area.Left, area.Right })
        {
            Handle(x, area.Top, 10, 10);
            Handle(x, area.Bottom, 10, 10);
            Handle(x, area.Top + area.Height/2, 6, 22);
        }
        foreach (float y in new[] { area.Top, area.Bottom })
            Handle(area.Left + area.Width/2, y, 22, 6);
        g.Restore(state);
    }

    private void ResizeCrop(int dx, int dy)
    {
        var r = BoundsAt(_view.Zoom);
        if (r.IsEmpty) return;
        int x = (int)Math.Round(dx * _frame.Width / r.Width);
        int y = (int)Math.Round(dy * _frame.Height / r.Height);
        var b = _initial;
        int minW = Math.Min(16, b.Width), minH = Math.Min(16, b.Height);
        if (_edge.HasFlag(Edge.Left)) b = b with { Left = Math.Clamp(b.Left+x, 0, b.Right-minW) };
        if (_edge.HasFlag(Edge.Right)) b = b with { Right = Math.Clamp(b.Right+x, b.Left+minW, _frame.Width) };
        if (_edge.HasFlag(Edge.Top)) b = b with { Top = Math.Clamp(b.Top+y, 0, b.Bottom-minH) };
        if (_edge.HasFlag(Edge.Bottom)) b = b with { Bottom = Math.Clamp(b.Bottom+y, b.Top+minH, _frame.Height) };
        _bounds = LastBounds = b;
        Invalidate();
    }

    public void SetImages(Bitmap? left, Bitmap? right)
    {
        _bounds = LastBounds = null;
        _left?.Dispose();
        _right?.Dispose();
        _left = left;
        _right = right;
        SetDetails(null, null);
    }

    public void SetDetails(Bitmap? left, Bitmap? right)
    {
        _detailLeft?.Dispose();
        _detailRight?.Dispose();
        _detailLeft = left;
        _detailRight = right;
        Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _view.Changed -= Invalidate;
            SetImages(null, null);
        }
        base.Dispose(disposing);
    }

    public ScanPreview(ReviewViewport view)
    {
        _view = view;
        _view.Changed += Invalidate;
        DoubleBuffered = ResizeRedraw = true;
        Dock = DockStyle.Fill;
        BackColor = Color.FromArgb(221, 227, 234);
        Cursor = Cursors.Hand;
    }

    private RectangleF BoundsAt(float zoom)
    {
        if (_left == null) return RectangleF.Empty;
        var width = PaneWidth;
        var height = ClientSize.Height;
        var scale = zoom * Math.Min((float)width / _left.Width, (float)height / _left.Height);
        var w = _left.Width * scale;
        var h = _left.Height * scale;
        return new RectangleF(w <= width ? (width-w)/2 : Math.Clamp(width/2f-_view.Center.X*w, width-w, 0),
            h <= height ? (height-h)/2 : Math.Clamp(height/2f-_view.Center.Y*h, height-h, 0), w, h);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (_left == null) return;
        var rect = BoundsAt(_view.Zoom);
        if (rect.IsEmpty) return;
        // A single back buffer presents both halves in the same paint, even during a wheel burst.
        var visible = RectangleF.Intersect(new Rectangle(0, 0, PaneWidth, ClientSize.Height), rect);
        if (visible.IsEmpty) return;
        var detail = _detailLeft != null && _detailRight != null && rect.Height > _left.Height;
        var left = detail ? _detailLeft! : _left;
        var right = detail ? _detailRight : _right;
        float sx = left.Width / rect.Width, sy = left.Height / rect.Height;
        var source = new RectangleF((visible.X-rect.X)*sx, (visible.Y-rect.Y)*sy, visible.Width*sx, visible.Height*sy);
        e.Graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
        e.Graphics.DrawImage(left, visible, source, GraphicsUnit.Pixel);
        if (right != null)
        {
            visible.Offset(PaneWidth + Gap, 0);
            if (_bounds is { } b) DrawCrop(e.Graphics, left, right, visible, source, rect, b);
            else e.Graphics.DrawImage(right, visible, source, GraphicsUnit.Pixel);
        }
        using var divider = new SolidBrush(Parent?.BackColor ?? Color.Gray);
        e.Graphics.FillRectangle(divider, PaneWidth, 0, Gap, ClientSize.Height);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (_left == null || _start != null) return;
        var r = BoundsAt(_view.Zoom);
        var zoom = Math.Clamp(_view.Zoom * MathF.Pow(1.25f, e.Delta / 120f), 1, 32);
        var next = BoundsAt(zoom);
        var x = e.X >= PaneWidth + Gap ? e.X - PaneWidth - Gap : e.X;
        _view.Move(zoom, (x-r.X)/r.Width + (PaneWidth/2f-x)/next.Width,
            (e.Y-r.Y)/r.Height + (ClientSize.Height/2f-e.Y)/next.Height);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (_left == null) return;
        if (e.Button == MouseButtons.Middle) { _view.Reset(); return; }
        if (e.Button != MouseButtons.Left) return;
        _offset = e.X >= PaneWidth + Gap ? PaneWidth + Gap : 0;
        if (_offset != 0 && _right == null) return;
        Focus();
        Capture = true;
        _edge = Hit(e.Location);
        _initial = _bounds.GetValueOrDefault();
        _start = e.Location;
        _drag = false;
        var r = BoundsAt(_view.Zoom);
        _origin = new((PaneWidth/2f-r.X)/r.Width, (ClientSize.Height/2f-r.Y)/r.Height);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_start is not { } start || _left == null)
        {
            Cursor = HandleCursor(Hit(e.Location));
            return;
        }
        int dx = e.X-start.X, dy = e.Y-start.Y;
        if (!_drag && Math.Abs(dx)+Math.Abs(dy) < SystemInformation.DragSize.Width) return;
        _drag = true;
        if (_edge != Edge.None)
        {
            Cursor = HandleCursor(_edge);
            ResizeCrop(dx, dy);
            return;
        }
        Cursor = Cursors.SizeAll;
        var r = BoundsAt(_view.Zoom);
        _view.Move(_view.Zoom, _origin.X-dx/r.Width, _origin.Y-dy/r.Height);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || _start == null) return;
        bool resizing = _edge != Edge.None;
        var choose = !resizing && !_drag && e.X >= _offset && e.X < _offset + PaneWidth &&
            BoundsAt(_view.Zoom).Contains(e.X - _offset, e.Y);
        _start = null;
        Capture = false;
        Cursor = Cursors.Hand;
        if (resizing && _bounds != _initial) CropChanged?.Invoke(_bounds);
        if (choose) SelectedPage?.Invoke(_offset != 0);
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        if (!Capture)
        {
            if (_start != null && _edge != Edge.None) { _bounds = LastBounds = _initial; Invalidate(); }
            _start = null;
            _edge = Edge.None;
            Cursor = Cursors.Hand;
        }
        base.OnMouseCaptureChanged(e);
    }
}
