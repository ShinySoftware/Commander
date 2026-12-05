namespace ShinyCommander.Views;

/// <summary>
/// A colour fading to clear from one top corner, behind a header's content. Drawn rather than set as a background:
/// on the AppKit head neither a Border nor a layout paints a gradient brush.
/// </summary>
/// <remarks>
/// Give it a fixed height (or a fixed row): a GraphicsView measures far taller than it draws on the AppKit head.
/// </remarks>
public class WashView : GraphicsView, IDrawable
{
    public static readonly BindableProperty ColorProperty = BindableProperty.Create(
        nameof(Color), typeof(Color), typeof(WashView), Colors.Transparent, propertyChanged: OnLookChanged);

    public static readonly BindableProperty FromRightProperty = BindableProperty.Create(
        nameof(FromRight), typeof(bool), typeof(WashView), false, propertyChanged: OnLookChanged);

    public static readonly BindableProperty ReachProperty = BindableProperty.Create(
        nameof(Reach), typeof(float), typeof(WashView), 0.8f, propertyChanged: OnLookChanged);

    public WashView()
    {
        this.Drawable = this;
        this.InputTransparent = true;
        this.BackgroundColor = Colors.Transparent;
    }

    /// <summary>The colour at the corner, alpha included.</summary>
    public Color Color
    {
        get => (Color)this.GetValue(ColorProperty);
        set => this.SetValue(ColorProperty, value);
    }

    /// <summary>From the top-right corner rather than the top-left.</summary>
    public bool FromRight
    {
        get => (bool)this.GetValue(FromRightProperty);
        set => this.SetValue(FromRightProperty, value);
    }

    /// <summary>How far along the diagonal (0-1) the colour has faded to clear.</summary>
    public float Reach
    {
        get => (float)this.GetValue(ReachProperty);
        set => this.SetValue(ReachProperty, value);
    }

    public void Draw(ICanvas canvas, RectF rect)
    {
        var start = this.FromRight ? new Point(1, 0) : new Point(0, 0);
        var end = this.FromRight ? new Point(0.4, 1) : new Point(0.6, 1);
        canvas.SetFillPaint(new LinearGradientPaint([new PaintGradientStop(0, this.Color), new PaintGradientStop(this.Reach, this.Color.WithAlpha(0))], start, end), rect);
        canvas.FillRectangle(rect);
    }

    static void OnLookChanged(BindableObject bindable, object oldValue, object newValue) => ((WashView)bindable).Invalidate();
}
