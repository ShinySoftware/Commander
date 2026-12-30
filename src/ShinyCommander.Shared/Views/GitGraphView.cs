using ShinyCommander.Core.Git;

namespace ShinyCommander.Views;

/// <summary>
/// One history row's slice of the branch and merge graph (<see cref="GitGraph"/>): the lines through it in their
/// branches' colours and the commit's dot - hollow for a merge. Rows sit edge to edge, so the lines join up.
/// </summary>
public sealed class GitGraphView : GraphicsView, IDrawable
{
    public const float LaneWidth = 12;

    // eight colours that tell apart in light and dark, the first the accent's blue
    static readonly Color[] Palette =
    [
        Color.FromArgb("#4C8EDA"), Color.FromArgb("#2DA44E"), Color.FromArgb("#D29922"), Color.FromArgb("#8957E5"),
        Color.FromArgb("#E5534B"), Color.FromArgb("#1F9EA8"), Color.FromArgb("#D2638F"), Color.FromArgb("#768390")
    ];

    public static readonly BindableProperty RowProperty = BindableProperty.Create(
        nameof(Row), typeof(GraphRow), typeof(GitGraphView), propertyChanged: static (b, _, _) => ((GitGraphView)b).Invalidate());

    public GitGraphView()
    {
        this.Drawable = this;
        this.InputTransparent = true;
    }

    public GraphRow? Row
    {
        get => (GraphRow?)this.GetValue(RowProperty);
        set => this.SetValue(RowProperty, value);
    }

    public static Color ColorOf(int index) => Palette[index % Palette.Length];

    public void Draw(ICanvas canvas, RectF rect)
    {
        if (this.Row is not { } row)
            return;

        var mid = rect.Height / 2;
        canvas.StrokeSize = 2;
        canvas.StrokeLineCap = LineCap.Round;
        foreach (var edge in row.Edges)
        {
            var (fromY, toY) = edge.Part == GraphPart.Upper ? (0f, mid) : (mid, rect.Height);
            canvas.StrokeColor = ColorOf(edge.Color);
            var (x1, x2) = (LaneX(edge.From), LaneX(edge.To));
            if (x1 == x2)
            {
                canvas.DrawLine(x1, fromY, x2, toY);
            }
            else
            {
                // a soft S between lanes
                var path = new PathF();
                path.MoveTo(x1, fromY);
                path.CurveTo(x1, (fromY + toY) / 2, x2, (fromY + toY) / 2, x2, toY);
                canvas.DrawPath(path);
            }
        }

        var cx = LaneX(row.Lane);
        var color = ColorOf(row.Color);
        const float radius = 4.5f;
        if (row.IsMerge)
        {
            canvas.FillColor = Application.Current?.RequestedTheme == AppTheme.Dark ? Color.FromArgb("#1E1E1E") : Colors.White;
            canvas.FillCircle(cx, mid, radius);
            canvas.StrokeColor = color;
            canvas.DrawCircle(cx, mid, radius);
        }
        else
        {
            canvas.FillColor = color;
            canvas.FillCircle(cx, mid, radius);
        }
    }

    static float LaneX(int lane) => 8 + lane * LaneWidth;
}
