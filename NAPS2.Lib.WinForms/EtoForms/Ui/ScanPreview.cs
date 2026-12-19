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

    public Size Size { get; private set; }

    public void SetSize(Size left, Size right)
    {
        Size = new Size(Math.Min(left.Width, right.Width), Math.Min(left.Height, right.Height));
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
    private Bitmap? _image;

    public ScanPreview(ReviewViewport view)
    {
        _view = view;
        _view.Changed += Invalidate;
        DoubleBuffered = ResizeRedraw = true;
        Dock = DockStyle.Fill;
        BackColor = Color.FromArgb(221, 227, 234);
        Cursor = Cursors.Hand;
    }

    public event Action? SelectedPage;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Bitmap? Image
    {
        get => _image;
        set { _image = value; Invalidate(); }
    }

    private RectangleF BoundsAt(float zoom)
    {
        if (Image == null) return RectangleF.Empty;
        var width = _view.Size.Width;
        var height = _view.Size.Height;
        var scale = zoom * Math.Min((float)width / Image.Width, (float)height / Image.Height);
        var w = Image.Width * scale;
        var h = Image.Height * scale;
        return new RectangleF(w <= width ? (width-w)/2 : Math.Clamp(width/2f-_view.Center.X*w, width-w, 0),
            h <= height ? (height-h)/2 : Math.Clamp(height/2f-_view.Center.Y*h, height-h, 0), w, h);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (Image == null) return;
        var rect = BoundsAt(_view.Zoom);
        if (rect.IsEmpty) return;
        var visible = RectangleF.Intersect(new Rectangle(Point.Empty, _view.Size), rect);
        float sx = Image.Width / rect.Width, sy = Image.Height / rect.Height;
        var source = new RectangleF((visible.X-rect.X)*sx, (visible.Y-rect.Y)*sy, visible.Width*sx, visible.Height*sy);
        e.Graphics.InterpolationMode = sx > 1 ? System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear
            : System.Drawing.Drawing2D.InterpolationMode.Bilinear;
        e.Graphics.DrawImage(Image, visible, source, GraphicsUnit.Pixel);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (Image == null || _start != null) return;
        var r = BoundsAt(_view.Zoom);
        var zoom = Math.Clamp(_view.Zoom * MathF.Pow(1.25f, e.Delta / 120f), 1, 32);
        var next = BoundsAt(zoom);
        _view.Move(zoom, (e.X-r.X)/r.Width + (_view.Size.Width/2f-e.X)/next.Width,
            (e.Y-r.Y)/r.Height + (_view.Size.Height/2f-e.Y)/next.Height);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (Image == null) return;
        if (e.Button == MouseButtons.Middle) { _view.Reset(); return; }
        if (e.Button != MouseButtons.Left) return;
        Focus();
        Capture = true;
        _start = e.Location;
        _drag = false;
        var r = BoundsAt(_view.Zoom);
        _origin = new((_view.Size.Width/2f-r.X)/r.Width, (_view.Size.Height/2f-r.Y)/r.Height);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_start is not { } start || Image == null) return;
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
        var choose = !_drag && BoundsAt(_view.Zoom).Contains(e.Location);
        _start = null;
        Capture = false;
        Cursor = Cursors.Hand;
        if (choose) SelectedPage?.Invoke();
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        if (!Capture) { _start = null; Cursor = Cursors.Hand; }
        base.OnMouseCaptureChanged(e);
    }
}
