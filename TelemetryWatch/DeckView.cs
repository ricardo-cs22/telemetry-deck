using Android.Content;
using Android.Graphics;
using Android.Views;
using TelemetryApp;

namespace TelemetryWatch;

/// <summary>
/// Painel redondo desenhado à mão. As medidas estão em uma tela de 480 x 480 e são escaladas para o relógio real.
/// </summary>
public sealed class DeckView : View
{
    private const float Size = 480;
    private const float Middle = Size / 2;
    private const string Separator = " · ";

    private static readonly Color Divider = Color.ParseColor("#2A2B30");
    private static readonly Color Primary = Color.ParseColor("#F0F1F4");
    private static readonly Color Secondary = Color.ParseColor("#9A9CA3");
    private static readonly Color Alert = Color.ParseColor("#FF4D4D");
    private static readonly Color Online = Color.ParseColor("#1EE980");
    private static readonly Color Cpu = Color.ParseColor("#45B8E0");
    private static readonly Color CpuTrack = Color.ParseColor("#173742");
    private static readonly Color Gpu = Color.ParseColor("#2DCC68");
    private static readonly Color GpuTrack = Color.ParseColor("#1B422D");
    private static readonly Color Ram = Color.ParseColor("#F0A93A");
    private static readonly Color RamTrack = Color.ParseColor("#58401E");
    private static readonly Color Claude = Color.ParseColor("#E0744C");
    private static readonly Color ClaudeTrack = Color.ParseColor("#42261B");
    private static readonly Color AlertTrack = Color.ParseColor("#4A1A1A");

    private static readonly Typeface? Regular = Typeface.Create("sans-serif", TypefaceStyle.Normal);
    private static readonly Typeface? Medium = Typeface.Create("sans-serif-medium", TypefaceStyle.Normal);
    private static readonly Typeface? Bold = Typeface.Create("sans-serif", TypefaceStyle.Bold);

    private static readonly RectF AutoButton = new(Middle - 34, 415, Middle + 34, 443);

    private readonly Paint _text = new(PaintFlags.AntiAlias | PaintFlags.SubpixelText);
    private readonly Paint _fill = new(PaintFlags.AntiAlias);
    private readonly Paint _stroke = new(PaintFlags.AntiAlias) { StrokeCap = Paint.Cap.Round };
    private readonly FanRow _cpuFan = new("cpu", "CPU FAN", 364, Cpu, CpuTrack);
    private readonly FanRow _gpuFan = new("gpu", "GPU FAN", 392, Gpu, GpuTrack);

    private LinkState _state = LinkState.Connecting;
    private TelemetrySnapshot? _data;
    private FanRow? _dragged;
    private bool _autoPressed;

    public DeckView(Context context) : base(context)
    {
        _stroke.SetStyle(Paint.Style.Stroke);
    }

    /// <summary>PC visto de longe: ele recusaria os comandos, então a tela nem os oferece.</summary>
    private bool IsReadOnly => _data is { Remote: true };

    /// <summary>Pedido de ventoinha: só ao soltar o controle, nunca durante o arraste.</summary>
    public event Action<FanCommand>? CommandRequested;

    public void Show(LinkState state)
    {
        _state = state;
        if (state != LinkState.Live)
        {
            _dragged = null;
            _autoPressed = false;
        }

        Invalidate();
    }

    public void Show(TelemetrySnapshot data)
    {
        _data = data;
        if (IsReadOnly)
            EndTouch();

        _cpuFan.Update(data.Cpu.FanPct);
        _gpuFan.Update(data.Gpu.FanPct);
        Invalidate();
    }

    protected override void OnDraw(Canvas canvas)
    {
        canvas.DrawColor(Color.Black);
        var scale = Math.Min(Width, Height) / Size;
        canvas.Translate((Width - Size * scale) / 2, (Height - Size * scale) / 2);
        canvas.Scale(scale, scale);

        DrawStatus(canvas);

        // Sem conexão os últimos números continuam na tela, mas apagados, para não passarem por atuais.
        if (_state != LinkState.Live)
            canvas.SaveLayerAlpha(0, 80, Size, Size, 90);

        DrawGauges(canvas);
        DrawLine(canvas, 54, 420, Middle, 1.5f, Divider);
        DrawClaude(canvas);
        DrawFan(canvas, _cpuFan);
        DrawFan(canvas, _gpuFan);
        if (!IsReadOnly)
            DrawAutoButton(canvas);
    }

    private void DrawStatus(Canvas canvas)
    {
        var (label, color) = _state switch
        {
            LinkState.Live => (IsReadOnly ? "CASA" : "USB-C", Online),
            LinkState.Connecting => ("CONECTANDO", Secondary),
            LinkState.NoPhone => ("SEM CELULAR", Alert),
            LinkState.AppClosed => ("ABRA NO CELULAR", Alert),
            _ => ("SEM PC", Alert)
        };

        Font(Regular, 19);
        var width = _text.MeasureText(label);
        var left = Middle - (width + 18) / 2;
        _fill.Color = color;
        canvas.DrawCircle(left + 5, 57, 5, _fill);
        Text(canvas, label, left + 18, 63.5f, _state is LinkState.Live or LinkState.Connecting ? Secondary : Alert);
    }

    private void DrawGauges(Canvas canvas)
    {
        var cpu = _data?.Cpu;
        var cpuHot = cpu?.Temp >= TelemetryFormat.ThermalAlertCelsius;
        DrawGauge(canvas, 114, 166, "CPU", Percent(cpu?.Load), cpu?.Load ?? 0, Cpu, CpuTrack, cpuHot);
        var clock = cpu?.ClockGhz is { } ghz ? string.Create(TelemetryFormat.Culture, $"{ghz:0.0}GHz") : null;
        DrawDetail(canvas, 114, 217, Celsius(cpu?.Temp), clock ?? (cpu?.Temp is null ? cpu?.Name : null), cpuHot);

        // A do meio fica um pouco acima, acompanhando a borda redonda.
        var gpu = _data?.Gpu;
        var gpuHot = gpu?.Temp >= TelemetryFormat.ThermalAlertCelsius;
        DrawGauge(canvas, Middle, 152, "GPU", Percent(gpu?.Load), gpu?.Load ?? 0, Gpu, GpuTrack, gpuHot);
        var vram = gpu?.VramUsedGb is { } used ? string.Create(TelemetryFormat.Culture, $"VRAM {used:0.0}G") : null;
        DrawDetail(canvas, Middle, 203, null, vram, false);
        DrawDetail(canvas, Middle, 223, Celsius(gpu?.Temp), null, gpuHot);

        var ram = _data?.Ram;
        var ramUsed = ram is null ? TelemetryFormat.Missing : string.Create(TelemetryFormat.Culture, $"{ram.UsedGb:0.0}G");
        DrawGauge(canvas, 366, 166, "RAM", ramUsed, ram?.Percent ?? 0, Ram, RamTrack, false);
        DrawDetail(canvas, 366, 217, null, ram is null ? null : Percent(ram.Percent), false);
    }

    private void DrawGauge(Canvas canvas, float x, float y, string name, string value, int percent, Color color, Color track, bool hot)
    {
        const float radius = 49;
        const float start = 150;
        const float sweep = 240;

        _stroke.StrokeWidth = 7;
        _stroke.Color = hot ? AlertTrack : track;
        canvas.DrawArc(x - radius, y - radius, x + radius, y + radius, start, sweep, false, _stroke);
        if (percent > 0)
        {
            _stroke.Color = hot ? Alert : color;
            canvas.DrawArc(x - radius, y - radius, x + radius, y + radius, start, sweep * Math.Min(percent, 100) / 100, false, _stroke);
        }

        Font(Medium, 18);
        Centered(canvas, name, x, y - 12, color);
        Font(Bold, 28);
        Centered(canvas, value, x, y + 16, Primary);
    }

    private void DrawDetail(Canvas canvas, float x, float baseline, string? temperature, string? detail, bool hot)
    {
        Font(Regular, 16.5f);
        var tail = temperature is null ? detail ?? "" : detail is null ? "" : Separator + detail;
        var left = x - _text.MeasureText(temperature + tail) / 2;
        if (temperature is not null)
        {
            Text(canvas, temperature, left, baseline, hot ? Alert : Secondary);
            left += _text.MeasureText(temperature);
        }

        Text(canvas, tail, left, baseline, Secondary);
    }

    private void DrawClaude(Canvas canvas)
    {
        Font(Medium, 18);
        Text(canvas, "CLAUDE", 58, 268, Claude);
        DrawUsage(canvas, "HOJE", 297, _data?.Claude.Today);
        DrawUsage(canvas, "SEMANA", 334, _data?.Claude.Week);
    }

    private void DrawUsage(Canvas canvas, string name, float y, UsageTotal? usage)
    {
        const float left = 142;
        const float right = 402;

        Font(Regular, 18);
        Text(canvas, name, 58, y + 3, Secondary);

        Font(Medium, 19);
        var tokens = usage is null ? TelemetryFormat.Missing : TelemetryFormat.Tokens(usage.Tokens);
        Text(canvas, tokens, left, y - 10, Primary);
        if (usage is not null)
        {
            var x = left + _text.MeasureText(tokens);
            Text(canvas, Separator, x, y - 10, Secondary);
            Text(canvas, TelemetryFormat.Dollars(usage.CostUsd), x + _text.MeasureText(Separator), y - 10, Claude);
        }

        DrawLine(canvas, left, right, y, 5, ClaudeTrack);
        if (usage is { Percent: > 0 })
            DrawLine(canvas, left, left + (right - left) * Math.Min(usage.Percent, 100) / 100, y, 5, Claude);
    }

    private void DrawFan(Canvas canvas, FanRow fan)
    {
        Font(Medium, 17);
        Text(canvas, fan.Name, 104, fan.Y + 6, fan.Color);
        Text(canvas, fan.Percent is { } percent ? Percent(percent) : TelemetryFormat.Missing, 181, fan.Y + 6, Primary);

        DrawLine(canvas, FanRow.Left, FanRow.Right, fan.Y, 4, fan.Track);
        if (fan.Percent is null)
            return;

        DrawLine(canvas, FanRow.Left, fan.ThumbX, fan.Y, 4, fan.Color);
        if (IsReadOnly)
            return;

        _fill.Color = fan.Color;
        canvas.DrawCircle(fan.ThumbX, fan.Y, fan == _dragged ? 11 : 7.5f, _fill);
    }

    private void DrawAutoButton(Canvas canvas)
    {
        if (_autoPressed)
        {
            _fill.Color = Divider;
            canvas.DrawRoundRect(AutoButton, 9, 9, _fill);
        }

        _stroke.StrokeWidth = 1.5f;
        _stroke.Color = Color.ParseColor("#5A5C63");
        canvas.DrawRoundRect(AutoButton, 9, 9, _stroke);
        Font(Medium, 15);
        Centered(canvas, "AUTO", Middle, AutoButton.CenterY() + 5.5f, Secondary);
    }

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e is null || _state != LinkState.Live || IsReadOnly)
            return false;

        var scale = Math.Min(Width, Height) / Size;
        var x = (e.GetX() - (Width - Size * scale) / 2) / scale;
        var y = (e.GetY() - (Height - Size * scale) / 2) / scale;

        switch (e.ActionMasked)
        {
            case MotionEventActions.Down:
                _dragged = FanAt(x, y);
                _autoPressed = _dragged is null && IsOnAuto(x, y);
                if (_dragged is null && !_autoPressed)
                    return false;

                // Senão o Wear OS entende o arraste para a direita como "fechar o app".
                Parent?.RequestDisallowInterceptTouchEvent(true);
                _dragged?.DragTo(x);
                break;

            case MotionEventActions.Move:
                _dragged?.DragTo(x);
                _autoPressed = _autoPressed && IsOnAuto(x, y);
                break;

            case MotionEventActions.Up:
                if (_dragged is { } fan)
                {
                    fan.Hold();
                    Request(new FanCommand("set_fan", fan.Target, fan.Percent));
                }
                else if (_autoPressed)
                {
                    _cpuFan.Release();
                    _gpuFan.Release();
                    Request(new FanCommand("reset_fan"));
                }

                EndTouch();
                break;

            case MotionEventActions.Cancel:
                _dragged?.Release();
                EndTouch();
                break;
        }

        Invalidate();
        return true;
    }

    /// <summary>É assim que o gesto de fechar do Wear OS pergunta se a tela precisa do arraste para si.</summary>
    public override bool CanScrollHorizontally(int direction) => _dragged is not null;

    protected override void OnSizeChanged(int w, int h, int oldw, int oldh)
    {
        base.OnSizeChanged(w, h, oldw, oldh);
        var scale = Math.Min(w, h) / Size;
        var top = (h - Size * scale) / 2;
        SystemGestureExclusionRects = [new Rect(0, (int)(top + _cpuFan.Top * scale), w, (int)(top + _gpuFan.Bottom * scale))];
    }

    private void Request(FanCommand command)
    {
        PerformHapticFeedback(FeedbackConstants.VirtualKey);
        CommandRequested?.Invoke(command);
    }

    private void EndTouch()
    {
        _dragged = null;
        _autoPressed = false;
    }

    private FanRow? FanAt(float x, float y)
    {
        if (x is < FanRow.Left - 25 or > FanRow.Right + 45)
            return null;

        var fan = y >= _cpuFan.Top && y < _cpuFan.Bottom ? _cpuFan
            : y >= _gpuFan.Top && y < _gpuFan.Bottom ? _gpuFan
            : null;
        return fan?.Percent is null ? null : fan;
    }

    private static bool IsOnAuto(float x, float y) => y >= 408 && Math.Abs(x - Middle) < 65;

    private static string Percent(int? value) => value is { } percent ? $"{percent}%" : TelemetryFormat.Missing;

    private static string? Celsius(int? value) => value is { } degrees ? $"{degrees}°C" : null;

    private void Font(Typeface? typeface, float size)
    {
        _text.SetTypeface(typeface);
        _text.TextSize = size;
    }

    private void Text(Canvas canvas, string text, float x, float baseline, Color color)
    {
        _text.Color = color;
        canvas.DrawText(text, x, baseline, _text);
    }

    private void Centered(Canvas canvas, string text, float x, float baseline, Color color) =>
        Text(canvas, text, x - _text.MeasureText(text) / 2, baseline, color);

    private void DrawLine(Canvas canvas, float left, float right, float y, float width, Color color)
    {
        _stroke.StrokeWidth = width;
        _stroke.Color = color;
        canvas.DrawLine(left, y, right, y, _stroke);
    }

    /// <summary>Uma ventoinha: posição na tela e o valor mostrado, que durante o arraste é o do dedo.</summary>
    private sealed class FanRow(string target, string name, float y, Color color, Color track)
    {
        public const float Left = 228;
        public const float Right = 346;
        private const float HalfHeight = 14;

        private int? _reported;
        private int? _requested;
        private DateTime _holdUntil = DateTime.MaxValue;

        public string Target { get; } = target;
        public string Name { get; } = name;
        public float Y { get; } = y;
        public Color Color { get; } = color;
        public Color Track { get; } = track;
        public float Top => Y - HalfHeight;
        public float Bottom => Y + HalfHeight;
        public int? Percent => _requested ?? _reported;

        public float ThumbX =>
            Left + (Right - Left) * (Math.Clamp(Percent ?? 0, TelemetryFormat.MinFanPercent, TelemetryFormat.MaxFanPercent) - TelemetryFormat.MinFanPercent)
                / (TelemetryFormat.MaxFanPercent - TelemetryFormat.MinFanPercent);

        public void Update(int? percent)
        {
            _reported = percent;
            if (percent is null || DateTime.UtcNow >= _holdUntil)
                Release();
        }

        public void DragTo(float x)
        {
            var position = Math.Clamp((x - Left) / (Right - Left), 0, 1);
            _requested = (int)Math.Round(TelemetryFormat.MinFanPercent + position * (TelemetryFormat.MaxFanPercent - TelemetryFormat.MinFanPercent));
            _holdUntil = DateTime.MaxValue;
        }

        /// <summary>Segura o valor pedido até a rotação real chegar perto dele.</summary>
        public void Hold() => _holdUntil = DateTime.UtcNow + TelemetryFormat.FanSettleTime;

        public void Release()
        {
            _requested = null;
            _holdUntil = DateTime.MaxValue;
        }
    }
}
