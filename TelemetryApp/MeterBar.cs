namespace TelemetryApp;

/// <summary>Barra de progresso fina e arredondada, porque a ProgressBar nativa não permite escolher altura nem raio.</summary>
public sealed class MeterBar : GraphicsView, IDrawable
{
    public static readonly BindableProperty ProgressProperty = Create(nameof(Progress), 0.0);
    public static readonly BindableProperty BarColorProperty = Create(nameof(BarColor), Colors.White);
    public static readonly BindableProperty TrackColorProperty = Create<Color?>(nameof(TrackColor), null);

    public MeterBar()
    {
        Drawable = this;
        InputTransparent = true;
        HeightRequest = 5;
    }

    /// <summary>De 0 a 1.</summary>
    public double Progress { get => (double)GetValue(ProgressProperty); set => SetValue(ProgressProperty, value); }

    public Color BarColor { get => (Color)GetValue(BarColorProperty); set => SetValue(BarColorProperty, value); }

    /// <summary>Cor do trilho; sem ela, usa um tom escuro da própria barra.</summary>
    public Color? TrackColor { get => (Color?)GetValue(TrackColorProperty); set => SetValue(TrackColorProperty, value); }

    public void Draw(ICanvas canvas, RectF bounds)
    {
        var radius = bounds.Height / 2;
        canvas.Antialias = true;
        canvas.FillColor = TrackColor ?? BarColor.WithAlpha(0.22f);
        canvas.FillRoundedRectangle(bounds, radius);

        var progress = (float)Math.Clamp(Progress, 0, 1);
        if (progress <= 0)
            return;

        canvas.FillColor = BarColor;
        canvas.FillRoundedRectangle(bounds.X, bounds.Y, Math.Max(bounds.Height, bounds.Width * progress), bounds.Height, radius);
    }

    private static BindableProperty Create<T>(string name, T defaultValue) =>
        BindableProperty.Create(name, typeof(T), typeof(MeterBar), defaultValue,
            propertyChanged: (bindable, _, _) => ((MeterBar)bindable).Invalidate());
}
