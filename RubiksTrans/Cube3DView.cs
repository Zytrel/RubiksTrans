using System.ComponentModel;
using System.Numerics;
using System.Drawing.Drawing2D;

namespace RubiksTrans;

public sealed class Cube3DView : Control
{
    public event EventHandler? StateChanged;

    private const float CubeHalfSize = 1.5f;
    private const float StickerInset = 0.06f;
    private const float RotationSpeed = 0.012f;
    private const float MinZoom = 0.65f;
    private const float MaxZoom = 1.75f;
    private const double StateAnimationMilliseconds = 240;
    private const double TurnAnimationMilliseconds = 520;

    private static readonly Dictionary<char, Color> StickerColors = new()
    {
        ['W'] = Color.White,
        ['?'] = Color.FromArgb(145, 150, 157),
        ['R'] = Color.FromArgb(220, 50, 47),
        ['G'] = Color.FromArgb(45, 170, 85),
        ['Y'] = Color.FromArgb(246, 205, 74),
        ['O'] = Color.FromArgb(239, 125, 38),
        ['B'] = Color.FromArgb(58, 115, 204)
    };

    private char[] _stickers = CreateSolvedStickers(3).ToCharArray();
    private readonly List<DrawSticker> _lastDrawOrder = [];
    private readonly System.Windows.Forms.Timer _animationTimer = new() { Interval = 10 };
    private char[]? _animationStart;
    private char[]? _animationTarget;
    private DateTime _animationStartedAt;
    private double _animationProgress = 1;
    private Queue<ViewTurn>? _queuedMoves;
    private char[]? _turnStart;
    private char[]? _turnTarget;
    private ViewTurn? _turnMove;
    private DateTime _turnStartedAt;
    private double _turnProgress = 1;
    private Point _lastMouse;
    private bool _dragging;
    private bool _movedDuringDrag;
    private bool _isEditable = true;
    private int _size = 3;
    private const float DefaultYaw = -0.55f;
    private const float DefaultPitch = -0.42f;
    private float _yaw = DefaultYaw;
    private float _pitch = DefaultPitch;
    private float _zoom = 1.0f;
    private readonly System.Windows.Forms.Timer _viewTimer = new() { Interval = 16 };
    private Quaternion _scanOrientation = Quaternion.Identity, _viewStart, _viewTarget;
    private long _viewStarted;
    private bool _animateZoom;
    private float _zoomStart, _zoomTarget;
    private char _selectedColor = 'W';

    public Cube3DView()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        BackColor = Theme.Viewport;
        Font = Theme.Small;
        Cursor = Cursors.Hand;
        _animationTimer.Tick += (_, _) => AdvanceAnimation();
        _viewTimer.Tick += (_, _) =>
        {
            double t = Math.Clamp((Environment.TickCount64 - _viewStarted) / 520.0, 0, 1);
            float amount = (float)EaseInOutCubic(t);
            _scanOrientation = Quaternion.Slerp(_viewStart, _viewTarget, amount);
            if (_animateZoom) _zoom = _zoomStart + ((_zoomTarget - _zoomStart) * amount);
            if (t >= 1) _viewTimer.Stop();
            Invalidate();
        };
    }

    internal void AnimateViewToFace(ScanPose pose)
    {
        var current = Matrix4x4.CreateFromQuaternion(_scanOrientation) *
            Matrix4x4.CreateRotationY(_yaw) * Matrix4x4.CreateRotationX(_pitch);
        var oblique = Matrix4x4.CreateRotationY(-0.44f) * Matrix4x4.CreateRotationX(0.35f);
        _viewStart = _scanOrientation = Quaternion.CreateFromRotationMatrix(current);
        _viewTarget = Quaternion.CreateFromRotationMatrix(Matrix4x4.CreateFromQuaternion(pose.Orientation()) * oblique);
        _yaw = _pitch = 0;
        _animateZoom = false;
        _viewStarted = Environment.TickCount64;
        _viewTimer.Start();
    }

    /// <summary>Smoothly returns the camera rotation and zoom to the default view. The cube state is untouched.</summary>
    public void ResetView()
    {
        var current = Matrix4x4.CreateFromQuaternion(_scanOrientation) *
            Matrix4x4.CreateRotationY(_yaw) * Matrix4x4.CreateRotationX(_pitch);
        _viewStart = _scanOrientation = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(current));
        _yaw = _pitch = 0;
        // The default angles live in the target quaternion, so the slerp ends exactly on the default view.
        _viewTarget = Quaternion.CreateFromRotationMatrix(
            Matrix4x4.CreateRotationY(DefaultYaw) * Matrix4x4.CreateRotationX(DefaultPitch));
        _zoomStart = _zoom;
        _zoomTarget = 1.0f;
        _animateZoom = true;
        _viewStarted = Environment.TickCount64;
        _viewTimer.Start();
    }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public char SelectedColor
    {
        get => _selectedColor;
        set => _selectedColor = StickerColors.ContainsKey(value) ? value : 'W';
    }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool IsEditable
    {
        get => _isEditable;
        set
        {
            _isEditable = value;
            Cursor = value ? Cursors.Hand : Cursors.SizeAll;
        }
    }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public CubeState State => new(new string(_stickers));

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Dimension
    {
        get => _size;
        set
        {
            var size = Math.Clamp(value, 3, 4);
            if (_size == size)
            {
                return;
            }

            StopAllAnimations(commitTarget: false, raiseStateChanged: false);
            _size = size;
            _stickers = CreateSolvedStickers(_size).ToCharArray();
            Invalidate();
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string StickerState => new(_stickers);

    public void SetState(CubeState state)
    {
        StopAllAnimations(commitTarget: false, raiseStateChanged: false);
        _size = 3;
        _stickers = new char[54];
        for (var i = 0; i < _stickers.Length; i++)
        {
            _stickers[i] = state.Stickers[i];
        }

        Invalidate();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetStickerState(string state, int dimension)
    {
        var expectedLength = 6 * dimension * dimension;
        if (state.Length != expectedLength)
        {
            throw new ArgumentException($"Expected {expectedLength} stickers for a {dimension}x{dimension} cube.", nameof(state));
        }

        StopAllAnimations(commitTarget: false, raiseStateChanged: false);
        _size = Math.Clamp(dimension, 3, 4);
        _stickers = state.ToCharArray();
        Invalidate();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void AnimateToState(CubeState state)
    {
        StopTurnAnimation(commitTarget: true, raiseStateChanged: false);
        _queuedMoves = null;

        if (State == state)
        {
            Invalidate();
            return;
        }

        _animationStart = GetCurrentDisplayStickers();
        _animationTarget = state.Stickers.ToCharArray();
        _animationStartedAt = DateTime.UtcNow;
        _animationProgress = 0;

        for (var i = 0; i < _stickers.Length; i++)
        {
            _stickers[i] = _animationTarget[i];
        }

        _animationTimer.Start();
        Invalidate();
    }

    public void AnimateMoves(CubeState start, IReadOnlyList<CubeMove> moves)
    {
        StopAllAnimations(commitTarget: false, raiseStateChanged: false);
        for (var i = 0; i < _stickers.Length; i++)
        {
            _stickers[i] = start.Stickers[i];
        }

        _queuedMoves = new Queue<ViewTurn>(moves.Select(ViewTurn.From3x3));
        StartNextQueuedMove();
    }

    /// <summary>Animates 4x4 moves (outer layer or two-layer wide turns) from the given start state.</summary>
    public void AnimateMoves(Cube4State start, IReadOnlyList<Cube4Move> moves)
    {
        StopAllAnimations(commitTarget: false, raiseStateChanged: false);
        _size = 4;
        _stickers = start.Stickers.ToCharArray();
        _queuedMoves = new Queue<ViewTurn>(moves.Select(ViewTurn.From4x4));
        StartNextQueuedMove();
    }

    /// <summary>Cross-fades the stickers to the given state of the current cube size.</summary>
    public void AnimateToStickers(string stickers)
    {
        if (stickers.Length != _stickers.Length) throw new ArgumentException("Sticker count does not match the cube size.", nameof(stickers));
        StopTurnAnimation(commitTarget: true, raiseStateChanged: false);
        _queuedMoves = null;
        if (StickerState == stickers)
        {
            Invalidate();
            return;
        }

        _animationStart = GetCurrentDisplayStickers();
        _animationTarget = stickers.ToCharArray();
        _animationStartedAt = DateTime.UtcNow;
        _animationProgress = 0;
        _animationTarget.CopyTo(_stickers, 0);
        _animationTimer.Start();
        Invalidate();
    }

    /// <summary>Moves the initial yaw/pitch view angles into the orientation quaternion.</summary>
    private void FoldViewAngles()
    {
        if (_yaw == 0 && _pitch == 0) return;
        var current = Matrix4x4.CreateFromQuaternion(_scanOrientation) *
            Matrix4x4.CreateRotationY(_yaw) * Matrix4x4.CreateRotationX(_pitch);
        _scanOrientation = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(current));
        _yaw = _pitch = 0;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left)
        {
            return;
        }

        StopAllAnimations(commitTarget: true, raiseStateChanged: false);
        _viewTimer.Stop();
        Capture = true;
        _dragging = true;
        _movedDuringDrag = false;
        _lastMouse = e.Location;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging)
        {
            return;
        }

        var dx = e.X - _lastMouse.X;
        var dy = e.Y - _lastMouse.Y;
        if (Math.Abs(dx) + Math.Abs(dy) > 2)
        {
            _movedDuringDrag = true;
        }

        // Free trackball-style rotation: each drag step turns the cube around the screen axes,
        // so there is no pitch limit and no gimbal lock at the poles.
        FoldViewAngles();
        var delta = Quaternion.Concatenate(
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, dx * RotationSpeed),
            Quaternion.CreateFromAxisAngle(Vector3.UnitX, dy * RotationSpeed));
        _scanOrientation = Quaternion.Normalize(Quaternion.Concatenate(_scanOrientation, delta));
        _lastMouse = e.Location;
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left)
        {
            return;
        }

        Capture = false;
        _dragging = false;

        if (_isEditable && !_movedDuringDrag && TryHitSticker(e.Location, out var stickerIndex))
        {
            StopAllAnimations(commitTarget: true, raiseStateChanged: false);
            _stickers[stickerIndex] = _selectedColor;
            Invalidate();
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        _zoom = Math.Clamp(_zoom + Math.Sign(e.Delta) * 0.08f, MinZoom, MaxZoom);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        PaintViewport(e.Graphics);

        _lastDrawOrder.Clear();
        foreach (var sticker in BuildStickers())
        {
            var animatedSticker = ApplyTurnAnimation(sticker);
            var rotatedCorners = animatedSticker.Corners.Select(Rotate).ToArray();
            var screenCorners = rotatedCorners.Select(Project).ToArray();
            var depth = rotatedCorners.Average(point => point.Z);
            var normal = Rotate(animatedSticker.Normal);
            var brightness = Math.Clamp(0.72f + (normal.Z * 0.18f) - (normal.Y * 0.05f), 0.55f, 1.0f);
            _lastDrawOrder.Add(new DrawSticker(sticker.Index, screenCorners, depth, brightness));
        }

        foreach (var sticker in _lastDrawOrder.OrderBy(item => item.Depth))
        {
            DrawStickerFace(e.Graphics, sticker);
        }

        DrawViewChrome(e.Graphics);
    }

    private void PaintViewport(Graphics graphics)
    {
        graphics.Clear(Parent is null ? BackColor : Theme.ParentBack(this));
        using var viewport = Theme.RoundedRect(new RectangleF(0, 0, Width - 1, Height - 1), LogicalToDeviceUnits(10));
        using (var fill = new SolidBrush(BackColor))
        {
            graphics.FillPath(fill, viewport);
        }

        var diameter = Math.Max(1f, Math.Min(Width, Height) * 1.15f);
        using var glowShape = new GraphicsPath();
        glowShape.AddEllipse((Width - diameter) / 2f, (Height - diameter) / 2f, diameter, diameter);
        using var glow = new PathGradientBrush(glowShape)
        {
            CenterColor = Color.FromArgb(34, 120, 140, 210),
            SurroundColors = [Color.FromArgb(0, BackColor)]
        };
        var saved = graphics.Save();
        graphics.SetClip(viewport);
        graphics.FillPath(glow, glowShape);
        graphics.Restore(saved);
    }

    private bool TryHitSticker(Point location, out int stickerIndex)
    {
        foreach (var sticker in _lastDrawOrder.OrderByDescending(item => item.Depth))
        {
            using var path = new GraphicsPath();
            path.AddPolygon(sticker.ScreenCorners);
            if (path.IsVisible(location))
            {
                stickerIndex = sticker.Index;
                return true;
            }
        }

        stickerIndex = -1;
        return false;
    }

    private void DrawStickerFace(Graphics graphics, DrawSticker sticker)
    {
        var color = ApplyBrightness(GetStickerDisplayColor(sticker.Index), sticker.Brightness);
        using var brush = new SolidBrush(color);
        using var border = new Pen(Color.FromArgb(9, 10, 13), 2.4f) { LineJoin = LineJoin.Round };
        graphics.FillPolygon(brush, sticker.ScreenCorners);
        graphics.DrawPolygon(border, sticker.ScreenCorners);
    }

    private void DrawViewChrome(Graphics graphics)
    {
        var text = _isEditable
            ? "Drag to rotate  |  Wheel to zoom  |  Click sticker to paint"
            : "Drag to rotate  |  Wheel to zoom";
        var margin = LogicalToDeviceUnits(12);
        TextRenderer.DrawText(graphics, text.Replace("  |  ", "   ·   "), Font,
            new Rectangle(margin, Height - Font.Height - margin, Math.Max(0, Width - 2 * margin), Font.Height + 2),
            Theme.TextSubtle, TextFormatFlags.Left | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
    }

    private IEnumerable<ModelSticker> BuildStickers()
    {
        var stickersPerFace = _size * _size;
        for (var index = 0; index < 6 * stickersPerFace; index++)
        {
            var face = (CubeFace)(index / stickersPerFace);
            var offset = index % stickersPerFace;
            var row = offset / _size;
            var col = offset % _size;
            yield return CreateSticker(index, face, row, col, _size);
        }
    }

    private static ModelSticker CreateSticker(int index, CubeFace face, int row, int col, int size)
    {
        var cell = (CubeHalfSize * 2) / size;
        var inset = Math.Min(StickerInset, cell * 0.16f);
        var x0 = -CubeHalfSize + (col * cell) + inset;
        var x1 = -CubeHalfSize + ((col + 1) * cell) - inset;
        var y0 = CubeHalfSize - ((row + 1) * cell) + inset;
        var y1 = CubeHalfSize - (row * cell) - inset;
        var zByRow0 = -CubeHalfSize + (row * cell) + inset;
        var zByRow1 = -CubeHalfSize + ((row + 1) * cell) - inset;
        var zByColumnFromRight0 = CubeHalfSize - ((col + 1) * cell) + inset;
        var zByColumnFromRight1 = CubeHalfSize - (col * cell) - inset;
        var xByColumnFromRight0 = CubeHalfSize - ((col + 1) * cell) + inset;
        var xByColumnFromRight1 = CubeHalfSize - (col * cell) - inset;

        return face switch
        {
            CubeFace.U => new(index, new Vec3(0, 1, 0), [
                new(x0, CubeHalfSize, zByRow0), new(x1, CubeHalfSize, zByRow0),
                new(x1, CubeHalfSize, zByRow1), new(x0, CubeHalfSize, zByRow1)
            ], new((x0 + x1) / 2, CubeHalfSize, (zByRow0 + zByRow1) / 2)),
            CubeFace.D => new(index, new Vec3(0, -1, 0), [
                new(x0, -CubeHalfSize, y1), new(x1, -CubeHalfSize, y1),
                new(x1, -CubeHalfSize, y0), new(x0, -CubeHalfSize, y0)
            ], new((x0 + x1) / 2, -CubeHalfSize, (y0 + y1) / 2)),
            CubeFace.F => new(index, new Vec3(0, 0, 1), [
                new(x0, y0, CubeHalfSize), new(x1, y0, CubeHalfSize),
                new(x1, y1, CubeHalfSize), new(x0, y1, CubeHalfSize)
            ], new((x0 + x1) / 2, (y0 + y1) / 2, CubeHalfSize)),
            CubeFace.B => new(index, new Vec3(0, 0, -1), [
                new(xByColumnFromRight1, y0, -CubeHalfSize), new(xByColumnFromRight0, y0, -CubeHalfSize),
                new(xByColumnFromRight0, y1, -CubeHalfSize), new(xByColumnFromRight1, y1, -CubeHalfSize)
            ], new((xByColumnFromRight0 + xByColumnFromRight1) / 2, (y0 + y1) / 2, -CubeHalfSize)),
            CubeFace.R => new(index, new Vec3(1, 0, 0), [
                new(CubeHalfSize, y0, zByColumnFromRight1), new(CubeHalfSize, y0, zByColumnFromRight0),
                new(CubeHalfSize, y1, zByColumnFromRight0), new(CubeHalfSize, y1, zByColumnFromRight1)
            ], new(CubeHalfSize, (y0 + y1) / 2, (zByColumnFromRight0 + zByColumnFromRight1) / 2)),
            CubeFace.L => new(index, new Vec3(-1, 0, 0), [
                new(-CubeHalfSize, y0, x0), new(-CubeHalfSize, y0, x1),
                new(-CubeHalfSize, y1, x1), new(-CubeHalfSize, y1, x0)
            ], new(-CubeHalfSize, (y0 + y1) / 2, (x0 + x1) / 2)),
            _ => throw new InvalidOperationException()
        };
    }

    private ModelSticker ApplyTurnAnimation(ModelSticker sticker)
    {
        if (_turnMove is null || _turnProgress >= 1 ||
            (!_turnMove.Value.IsWholeCube && !IsInTurningLayer(sticker.Center, _turnMove.Value.Face, _turnMove.Value.LayerThreshold)))
        {
            return sticker;
        }

        var angle = GetTurnAngle(_turnMove.Value) * (float)EaseInOutCubic(_turnProgress);
        return sticker with
        {
            Center = RotateAroundFace(sticker.Center, _turnMove.Value.Face, angle),
            Normal = RotateAroundFace(sticker.Normal, _turnMove.Value.Face, angle),
            Corners = sticker.Corners.Select(corner => RotateAroundFace(corner, _turnMove.Value.Face, angle)).ToArray()
        };
    }

    private Vec3 Rotate(Vec3 point)
    {
        if (_scanOrientation != Quaternion.Identity)
        {
            var oriented = Vector3.Transform(new Vector3(point.X, point.Y, point.Z), _scanOrientation);
            point = new Vec3(oriented.X, oriented.Y, oriented.Z);
        }
        var cosY = MathF.Cos(_yaw);
        var sinY = MathF.Sin(_yaw);
        var x1 = point.X * cosY + point.Z * sinY;
        var z1 = -point.X * sinY + point.Z * cosY;

        var cosX = MathF.Cos(_pitch);
        var sinX = MathF.Sin(_pitch);
        var y2 = point.Y * cosX - z1 * sinX;
        var z2 = point.Y * sinX + z1 * cosX;

        return new Vec3(x1, y2, z2);
    }

    private PointF Project(Vec3 point)
    {
        // Keep the cube clear of the hint line drawn along the bottom of the viewport.
        var hintBand = Font.Height + LogicalToDeviceUnits(18);
        var height = Math.Max(1, Height - hintBand);
        var scale = Math.Min(Width, height) * 0.215f * _zoom;
        return new PointF(
            (Width / 2f) + (point.X * scale),
            (height / 2f) + LogicalToDeviceUnits(4) - (point.Y * scale));
    }

    private static Color ApplyBrightness(Color color, float brightness)
    {
        return Color.FromArgb(
            Math.Clamp((int)(color.R * brightness), 0, 255),
            Math.Clamp((int)(color.G * brightness), 0, 255),
            Math.Clamp((int)(color.B * brightness), 0, 255));
    }

    public static string CreateSolvedStickers(int dimension)
    {
        return string.Concat("WRGYOB".SelectMany(color => Enumerable.Repeat(color, dimension * dimension)));
    }

    private Color GetStickerDisplayColor(int index)
    {
        if (_turnStart is not null && _turnMove is not null && _turnProgress < 1)
        {
            return StickerColors[_turnStart[index]];
        }

        if (_animationStart is null || _animationTarget is null || _animationProgress >= 1)
        {
            return StickerColors[_stickers[index]];
        }

        var start = StickerColors[_animationStart[index]];
        var target = StickerColors[_animationTarget[index]];
        return Blend(start, target, EaseOutCubic(_animationProgress));
    }

    private char[] GetCurrentDisplayStickers()
    {
        if (_animationStart is null || _animationTarget is null || _animationProgress >= 1)
        {
            return _stickers.ToArray();
        }

        var current = new char[_stickers.Length];
        for (var i = 0; i < current.Length; i++)
        {
            current[i] = _animationProgress < 0.5 ? _animationStart[i] : _animationTarget[i];
        }

        return current;
    }

    private void AdvanceAnimation()
    {
        if (_turnMove is not null)
        {
            AdvanceTurnAnimation();
            return;
        }

        AdvanceStateAnimation();
    }

    private void AdvanceStateAnimation()
    {
        if (_animationTarget is null)
        {
            _animationTimer.Stop();
            return;
        }

        _animationProgress = Math.Clamp((DateTime.UtcNow - _animationStartedAt).TotalMilliseconds / StateAnimationMilliseconds, 0, 1);
        if (_animationProgress >= 1)
        {
            StopStateAnimation(commitTarget: true, raiseStateChanged: true);
            return;
        }

        Invalidate();
    }

    private void AdvanceTurnAnimation()
    {
        if (_turnMove is null || _turnTarget is null)
        {
            _animationTimer.Stop();
            return;
        }

        _turnProgress = Math.Clamp((DateTime.UtcNow - _turnStartedAt).TotalMilliseconds / TurnAnimationMilliseconds, 0, 1);
        if (_turnProgress >= 1)
        {
            StopTurnAnimation(commitTarget: true, raiseStateChanged: false);
            StartNextQueuedMove();
            return;
        }

        Invalidate();
    }

    private void StartNextQueuedMove()
    {
        if (_queuedMoves is null || _queuedMoves.Count == 0)
        {
            _queuedMoves = null;
            _animationTimer.Stop();
            Invalidate();
            StateChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        var move = _queuedMoves.Dequeue();
        var start = StickerState;
        _turnStart = start.ToCharArray();
        _turnTarget = move.Apply(start).ToCharArray();
        _turnMove = move;
        _turnStartedAt = DateTime.UtcNow;
        _turnProgress = 0;
        _animationTimer.Start();
        Invalidate();
    }

    private void StopStateAnimation(bool commitTarget, bool raiseStateChanged)
    {
        _animationTimer.Stop();

        if (commitTarget && _animationTarget is not null)
        {
            for (var i = 0; i < _stickers.Length; i++)
            {
                _stickers[i] = _animationTarget[i];
            }
        }

        _animationStart = null;
        _animationTarget = null;
        _animationProgress = 1;
        Invalidate();

        if (raiseStateChanged)
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void StopTurnAnimation(bool commitTarget, bool raiseStateChanged)
    {
        if (_turnTarget is not null && commitTarget)
        {
            for (var i = 0; i < _stickers.Length; i++)
            {
                _stickers[i] = _turnTarget[i];
            }
        }

        _turnStart = null;
        _turnTarget = null;
        _turnMove = null;
        _turnProgress = 1;

        if (_animationTarget is null)
        {
            _animationTimer.Stop();
        }

        Invalidate();

        if (raiseStateChanged)
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void StopAllAnimations(bool commitTarget, bool raiseStateChanged)
    {
        _queuedMoves = null;
        StopStateAnimation(commitTarget, raiseStateChanged: false);
        StopTurnAnimation(commitTarget, raiseStateChanged: false);

        if (raiseStateChanged)
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _animationTimer.Dispose();
            _viewTimer.Dispose();
        }

        base.Dispose(disposing);
    }

    private static double EaseOutCubic(double value)
    {
        var inverse = 1 - value;
        return 1 - (inverse * inverse * inverse);
    }

    private static double EaseInOutCubic(double value)
    {
        return value < 0.5
            ? 4 * value * value * value
            : 1 - Math.Pow(-2 * value + 2, 3) / 2;
    }

    private static bool IsInTurningLayer(Vec3 center, CubeFace face, float layerThreshold)
    {
        return face switch
        {
            CubeFace.U => center.Y > layerThreshold,
            CubeFace.D => center.Y < -layerThreshold,
            CubeFace.R => center.X > layerThreshold,
            CubeFace.L => center.X < -layerThreshold,
            CubeFace.F => center.Z > layerThreshold,
            CubeFace.B => center.Z < -layerThreshold,
            _ => false
        };
    }

    private static float GetTurnAngle(ViewTurn move)
    {
        var direction = move.Face switch
        {
            CubeFace.U or CubeFace.R or CubeFace.B => 1,
            CubeFace.D or CubeFace.L or CubeFace.F => -1,
            _ => throw new InvalidOperationException()
        };
        var visualTurns = move.Turns == 3 ? -1 : move.Turns;
        return direction * visualTurns * MathF.PI / 2f;
    }

    private static Vec3 RotateAroundFace(Vec3 point, CubeFace face, float angle)
    {
        return face switch
        {
            CubeFace.U or CubeFace.D => RotateY(point, angle),
            CubeFace.R or CubeFace.L => RotateX(point, angle),
            CubeFace.F or CubeFace.B => RotateZ(point, angle),
            _ => point
        };
    }

    private static Vec3 RotateX(Vec3 point, float angle)
    {
        var cos = MathF.Cos(angle);
        var sin = MathF.Sin(angle);
        return new Vec3(point.X, (point.Y * cos) - (point.Z * sin), (point.Y * sin) + (point.Z * cos));
    }

    private static Vec3 RotateY(Vec3 point, float angle)
    {
        var cos = MathF.Cos(angle);
        var sin = MathF.Sin(angle);
        return new Vec3((point.X * cos) + (point.Z * sin), point.Y, (-point.X * sin) + (point.Z * cos));
    }

    private static Vec3 RotateZ(Vec3 point, float angle)
    {
        var cos = MathF.Cos(angle);
        var sin = MathF.Sin(angle);
        return new Vec3((point.X * cos) - (point.Y * sin), (point.X * sin) + (point.Y * cos), point.Z);
    }

    private static Color Blend(Color start, Color target, double amount)
    {
        return Color.FromArgb(
            BlendChannel(start.R, target.R, amount),
            BlendChannel(start.G, target.G, amount),
            BlendChannel(start.B, target.B, amount));
    }

    private static int BlendChannel(int start, int target, double amount)
    {
        return Math.Clamp((int)Math.Round(start + ((target - start) * amount)), 0, 255);
    }

    private readonly record struct Vec3(float X, float Y, float Z);

    /// <summary>
    /// A turn to animate: which face side, how far, which stickers move (those whose center lies beyond
    /// <see cref="LayerThreshold"/> on that side) and how it changes the sticker string.
    /// </summary>
    private readonly record struct ViewTurn(CubeFace Face, int Turns, bool IsWholeCube, float LayerThreshold, Func<string, string> Apply)
    {
        // Layer boundaries for half size 1.5: 3x3 at 0.5; 4x4 outer layer at 0.75, two layers (wide) at 0.
        public static ViewTurn From3x3(CubeMove move) =>
            new(move.Face, move.Turns, move.IsWholeCube, 0.5f, stickers => new CubeState(stickers).Apply(move).Stickers);

        public static ViewTurn From4x4(Cube4Move move) =>
            new(move.Face, move.Turns, false, move.Wide ? 0f : 0.75f, stickers => new Cube4State(stickers).Apply(move).Stickers);
    }
    private sealed record ModelSticker(int Index, Vec3 Normal, Vec3[] Corners, Vec3 Center);
    private sealed record DrawSticker(int Index, PointF[] ScreenCorners, float Depth, float Brightness);
}
