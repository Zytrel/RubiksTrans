using System.Drawing.Drawing2D;
using System.Numerics;


namespace RubiksTrans;

internal sealed class ScanTurnGuide : PictureBox
{
    private static readonly Dictionary<char, Color> StickerColors = Form1.ColorChoices.ToDictionary(c => c.Code, c => c.Color);
    private ScanPose _from = ScanPose.Steps[0], _to = ScanPose.Steps[0];
    private readonly char[]?[] _faces;
    private readonly int _dimension;
    private readonly System.Windows.Forms.Timer _animation = new() { Interval = 33 };
    private long _started;

    public ScanTurnGuide(char[]?[] faces, int dimension)
    {
        _faces = faces;
        _dimension = dimension;
        DoubleBuffered = true;
        ResizeRedraw = true;
        AccessibleRole = AccessibleRole.Graphic;
        SizeMode = PictureBoxSizeMode.Zoom;
        BackColor = Color.Black;
        _animation.Tick += (_, _) => Invalidate(OverlayBounds());
    }

    private Rectangle OverlayBounds()
    {
        if (Image is null) return Rectangle.Empty;
        float zoom = Math.Min((float)ClientSize.Width / Image.Width, (float)ClientSize.Height / Image.Height);
        int width = (int)(Image.Width * zoom), height = (int)(Image.Height * zoom);
        int grid = Math.Min(width, height) * 3 / 4;
        int size = Math.Min(LogicalToDeviceUnits(150), Math.Max((width-grid)/2, (height-grid)/2)-8);
        size = Math.Min(size, Math.Min(width, height)-8);
        return size <= 0 ? Rectangle.Empty : new Rectangle((ClientSize.Width-width)/2+4,
            (ClientSize.Height-height)/2+4, size, size);
    }
    public void ShowTurn(int from, int to)
    {
        _from = ScanPose.Steps[from < 0 ? to : from];
        _to = ScanPose.Steps[to];
        AccessibleName = $"{_to.Name} facing camera, {_to.Top} along top";
        _started = Environment.TickCount64;
        _animation.Enabled = _from != _to;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var bounds = OverlayBounds();
        if (bounds.IsEmpty) return;
        DrawTurn(e.Graphics, bounds, Environment.TickCount64 - _started);
    }

    private void DrawTurn(Graphics g, Rectangle bounds, long elapsed)
    {
        // Pause at both ends. Each replay demonstrates only the requested turn.
        float progress = Math.Clamp((elapsed % 2500 - 350) / 1000f, 0, 1);
        progress *= progress * (3 - 2 * progress);
        var orientation = Quaternion.Slerp(_from.Orientation(), _to.Orientation(), progress);
        var view = Matrix4x4.CreateFromQuaternion(orientation) *
            Matrix4x4.CreateRotationY(-0.44f) * Matrix4x4.CreateRotationX(0.35f);
        var saved = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var backdrop = new SolidBrush(Color.FromArgb(185,13,24,32));
        g.FillRectangle(backdrop,bounds);
        g.TranslateTransform(bounds.Left+bounds.Width/2f,bounds.Top+bounds.Height/2f);
        g.ScaleTransform(bounds.Width/120f,bounds.Height/120f);
        using var pen = new Pen(Color.FromArgb(34,61,76),1.3f);
        using var font = new Font(Font.FontFamily,12,FontStyle.Bold,GraphicsUnit.Pixel);
        using var format = new StringFormat { Alignment=StringAlignment.Center, LineAlignment=StringAlignment.Center };
        foreach (var pose in ScanPose.Steps)
            DrawFace(pose);
        g.Restore(saved);

        void DrawFace(ScanPose pose)
        {
            var normal = ScanPose.Normal(pose.Face);
            float depth = Vector3.TransformNormal(normal,view).Z;
            if (depth <= 0.001f) return;
            var up = pose.Face switch
            {
                CubeFace.U => -Vector3.UnitZ,
                CubeFace.D => Vector3.UnitZ,
                _ => Vector3.UnitY
            };
            var right = Vector3.Cross(up, normal);
            PointF Project(float column, float row)
            {
                var point = normal + right * (2 * column / _dimension - 1) + up * (1 - 2 * row / _dimension);
                var p = Vector3.Transform(point, view);
                return new PointF(32*p.X,-32*p.Y);
            }
            PointF[] corners = [Project(0,0), Project(_dimension,0), Project(_dimension,_dimension), Project(0,_dimension)];
            if (_faces[(int)pose.Face] is { } stickers)
            {
                using var stickerBrush = new SolidBrush(Color.Black);
                using var seam = new Pen(pen.Color, 0.7f);
                for (int i = 0; i < stickers.Length; i++)
                {
                    int col = i % _dimension, row = i / _dimension;
                    PointF[] cell = [Project(col,row), Project(col+1,row), Project(col+1,row+1), Project(col,row+1)];
                    stickerBrush.Color = StickerColors[stickers[i]];
                    g.FillPolygon(stickerBrush, cell);
                    g.DrawPolygon(seam, cell);
                }
                g.DrawPolygon(pen, corners);
                return;
            }
            int light = (int)(174+68*depth);
            bool incoming = pose.Face == _to.Face;
            using var fill = new SolidBrush(Color.FromArgb(incoming ? 95 : light-20,light-5,light));
            g.FillPolygon(fill,corners);
            g.DrawPolygon(pen,corners);
            if (depth>0.30f) g.DrawString(pose.Name,font,Brushes.Black,Project(_dimension/2f,_dimension/2f),format);
        }
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) _animation.Dispose();
        base.Dispose(disposing);
    }
}
