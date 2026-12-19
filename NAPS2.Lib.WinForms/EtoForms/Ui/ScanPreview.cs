using System.Drawing;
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

    public void SetImages(Bitmap? left, Bitmap? right)
    {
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
            e.Graphics.DrawImage(right, visible, source, GraphicsUnit.Pixel);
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
        _start = e.Location;
        _drag = false;
        var r = BoundsAt(_view.Zoom);
        _origin = new((PaneWidth/2f-r.X)/r.Width, (ClientSize.Height/2f-r.Y)/r.Height);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_start is not { } start || _left == null) return;
        int dx = e.X-start.X, dy = e.Y-start.Y;
        if (!_drag && Math.Abs(dx)+Math.Abs(dy) < SystemInformation.DragSize.Width) return;
        _drag = true;
        Cursor = Cursors.SizeAll;
        var r = BoundsAt(_view.Zoom);
        _view.Move(_view.Zoom, _origin.X-dx/r.Width, _origin.Y-dy/r.Height);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || _start == null) return;
        var choose = !_drag && e.X >= _offset && e.X < _offset + PaneWidth &&
            BoundsAt(_view.Zoom).Contains(e.X - _offset, e.Y);
        _start = null;
        Capture = false;
        Cursor = Cursors.Hand;
        if (choose) SelectedPage?.Invoke(_offset != 0);
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        if (!Capture) { _start = null; Cursor = Cursors.Hand; }
        base.OnMouseCaptureChanged(e);
    }
}
