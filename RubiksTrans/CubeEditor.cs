namespace RubiksTrans;

using System.ComponentModel;

public sealed class CubeEditor : UserControl
{
    public event EventHandler? StateChanged;
    private const string ColorNames = "WRGYOB";

    private readonly Cube3DView _cubeView = new();

    public CubeEditor()
    {
        DoubleBuffered = true;
        BackColor = Theme.Surface;
        Width = 360;
        Height = 270;
        _cubeView.Dock = DockStyle.Fill;
        _cubeView.StateChanged += (_, _) => StateChanged?.Invoke(this, EventArgs.Empty);
        Controls.Add(_cubeView);
        SetState(CubeState.Solved);
    }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public char SelectedColor
    {
        get => _cubeView.SelectedColor;
        set => _cubeView.SelectedColor = value;
    }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool IsEditable
    {
        get => _cubeView.IsEditable;
        set => _cubeView.IsEditable = value;
    }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Dimension
    {
        get => _cubeView.Dimension;
        set => _cubeView.Dimension = value;
    }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public CubeState State
    {
        get
        {
            if (Dimension != 3)
            {
                throw new InvalidOperationException("CubeState is only available for 3x3 cubes.");
            }

            return _cubeView.State;
        }
    }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string StickerState => _cubeView.StickerState;

    public void SetState(CubeState state)
    {
        _cubeView.SetState(state);
    }

    public void SetSolved()
    {
        _cubeView.SetStickerState(Cube3DView.CreateSolvedStickers(Dimension), Dimension);
    }

    public void ResetView()
    {
        _cubeView.ResetView();
    }

    public void SetStickerState(string state, int dimension)
    {
        _cubeView.SetStickerState(state, dimension);
    }

    public bool HasValidColorCounts()
    {
        var expected = Dimension * Dimension;
        return StickerState.Length == 6 * expected &&
               ColorNames.All(color => StickerState.Count(sticker => sticker == color) == expected) &&
               StickerState.All(ColorNames.Contains);
    }

    public void AnimateToState(CubeState state)
    {
        _cubeView.AnimateToState(state);
    }

    public void AnimateMoves(CubeState start, IReadOnlyList<CubeMove> moves)
    {
        _cubeView.AnimateMoves(start, moves);
    }

    public void AnimateMoves(Cube4State start, IReadOnlyList<Cube4Move> moves)
    {
        _cubeView.AnimateMoves(start, moves);
    }

    public void AnimateToStickers(string stickers)
    {
        _cubeView.AnimateToStickers(stickers);
    }
}
