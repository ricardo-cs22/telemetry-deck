using Android.Content;
using Android.Graphics;
using Android.Views;
using AndroidX.Core.Graphics;
using TelemetryApp;
using Path = Android.Graphics.Path;

namespace TelemetryWatch;

/// <summary>
/// Painel redondo desenhado à mão. As medidas estão em uma tela de 480 x 480 e são escaladas para o relógio real.
/// Quando começa a tocar música no PC, ele dá lugar ao player, que tem um atalho de volta para as ventoinhas.
/// </summary>
public sealed class DeckView : View
{
    private enum Button { None, Auto, Player, Previous, Toggle, Next, Mute, Fans }

    private const float Size = 480;
    private const float Middle = Size / 2;
    private const float ButtonsY = 344;
    private const float SpeakerY = 401;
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
    private static readonly Color Outline = Color.ParseColor("#5A5C63");
    private static readonly Color Card = Color.ParseColor("#15161C");
    private static readonly Color CardEdge = Color.ParseColor("#2C2E37");
    private static readonly Color CardButton = Color.ParseColor("#2A2C35");
    private static readonly Color CardPressed = Color.ParseColor("#4A4D59");

    private static readonly Typeface? Regular = Typeface.Create("sans-serif", TypefaceStyle.Normal);
    private static readonly Typeface? Medium = Typeface.Create("sans-serif-medium", TypefaceStyle.Normal);
    private static readonly Typeface? Bold = Typeface.Create("sans-serif", TypefaceStyle.Bold);

    private static readonly RectF AutoButton = new(Middle - 34, 415, Middle + 34, 443);

    // Com música o AUTO divide a linha com o botão que volta ao player.
    private static readonly RectF AutoButtonLeft = new(Middle - 74, 415, Middle - 6, 443);
    private static readonly RectF PlayerButton = new(Middle + 6, 415, Middle + 74, 443);

    // Ícones em uma caixa de 24 x 24.
    private static readonly Path? PreviousIcon = PathParser.CreatePathFromPathData("M5.5 5h2.2v14H5.5zM19 5v14L8.8 12z");
    private static readonly Path? NextIcon = PathParser.CreatePathFromPathData("M16.3 5h2.2v14h-2.2zM5 5v14l10.2-7z");
    private static readonly Path? PlayIcon = PathParser.CreatePathFromPathData("M7.5 4.5v15l12.5-7.5z");
    private static readonly Path? PauseIcon = PathParser.CreatePathFromPathData("M6.3 5h3.9v14H6.3zM13.8 5h3.9v14h-3.9z");
    private static readonly Path? SpeakerIcon = PathParser.CreatePathFromPathData("M3.5 9.2v5.6h3.6L12 19V5L7.1 9.2z");
    private static readonly Path? NoteIcon = PathParser.CreatePathFromPathData("M19 3.5v12.2a2.9 2.4 0 1 1-1.8-2.2V7.3l-7 1.5v8.4a2.9 2.4 0 1 1-1.8-2.2V6z");
    private static readonly Path PlayerCard = CreatePlayerCard();

    /// <summary>Tempo que o player continua na tela depois de pausar. Uma aba esquecida em pausa não esconde o painel o dia todo.</summary>
    private static readonly TimeSpan PausedLimit = TimeSpan.FromMinutes(5);

    /// <summary>Depois de um toque, tempo para o PC responder antes de a tela voltar a acreditar nele.</summary>
    private static readonly TimeSpan MediaSettleTime = TimeSpan.FromSeconds(3);

    private readonly Paint _text = new(PaintFlags.AntiAlias | PaintFlags.SubpixelText);
    private readonly Paint _fill = new(PaintFlags.AntiAlias);
    private readonly Paint _stroke = new(PaintFlags.AntiAlias) { StrokeCap = Paint.Cap.Round };
    private readonly FanRow _cpuFan = new("cpu", "CPU FAN", 364, Cpu, CpuTrack);
    private readonly FanRow _gpuFan = new("gpu", "GPU FAN", 392, Gpu, GpuTrack);

    private LinkState _state = LinkState.Connecting;
    private TelemetrySnapshot? _data;
    private FanRow? _dragged;
    private Button _pressed;
    private MediaInfo? _media;
    private DateTime _mediaHoldUntil;
    private DateTime _playerUntil;
    private bool _wasPlaying;
    private bool _playerOpen;

    public DeckView(Context context) : base(context)
    {
        _stroke.SetStyle(Paint.Style.Stroke);
    }

    /// <summary>PC visto de longe: ele recusaria os comandos, então a tela nem os oferece.</summary>
    private bool IsReadOnly => _data is { Remote: true };

    private bool ShowsPlayer => _playerOpen && _media is not null;

    /// <summary>Pedidos ao PC. O de ventoinha só sai ao soltar o controle, nunca durante o arraste.</summary>
    public event Action<DeckCommand>? CommandRequested;

    public void Show(LinkState state)
    {
        _state = state;
        if (state != LinkState.Live)
            EndTouch();

        Invalidate();
    }

    public void Show(TelemetrySnapshot data)
    {
        _data = data;
        if (IsReadOnly)
        {
            EndTouch();
            _mediaHoldUntil = default;
        }

        _cpuFan.Update(data.Cpu.FanPct);
        _gpuFan.Update(data.Gpu.FanPct);
        UpdatePlayer(IsReadOnly ? null : data.Media);
        Invalidate();
    }

    private void UpdatePlayer(MediaInfo? media)
    {
        var now = DateTime.UtcNow;

        // A tela nunca troca com o dedo nela.
        if (now < _mediaHoldUntil || _dragged is not null || _pressed != Button.None)
            return;

        _media = media;
        var playing = media is { Playing: true };
        if (playing)
        {
            _playerUntil = now + PausedLimit;
            if (!_wasPlaying)
                _playerOpen = true;
        }
        else if (media is null || now >= _playerUntil)
        {
            _playerOpen = false;
        }

        _wasPlaying = playing;
    }

    protected override void OnDraw(Canvas canvas)
    {
        canvas.DrawColor(Color.Black);
        var scale = Math.Min(Width, Height) / Size;
        canvas.Translate((Width - Size * scale) / 2, (Height - Size * scale) / 2);
        canvas.Scale(scale, scale);

        if (ShowsPlayer)
            DrawStatus(canvas, 34, 17);
        else
            DrawStatus(canvas, 57, 19);

        // Sem conexão os últimos números continuam na tela, mas apagados, para não passarem por atuais.
        if (_state != LinkState.Live)
            canvas.SaveLayerAlpha(0, ShowsPlayer ? 44 : 80, Size, Size, 90);

        if (ShowsPlayer && _media is { } media)
            DrawPlayer(canvas, media);
        else
            DrawPanel(canvas);
    }

    private void DrawPanel(Canvas canvas)
    {
        DrawHardwareNames(canvas);
        DrawGauges(canvas);
        DrawLine(canvas, 54, 420, Middle, 1.5f, Divider);
        DrawClaude(canvas);
        DrawFan(canvas, _cpuFan);
        DrawFan(canvas, _gpuFan);
        if (IsReadOnly)
            return;

        DrawAutoButton(canvas);
        if (_media is not null)
        {
            DrawOutlined(canvas, PlayerButton, _pressed == Button.Player);
            DrawIcon(canvas, NoteIcon, PlayerButton.CenterX(), PlayerButton.CenterY(), 19, Secondary);
        }
    }

    private void DrawStatus(Canvas canvas, float y, float size)
    {
        var (label, color) = _state switch
        {
            LinkState.Live => (IsReadOnly ? "CASA" : "USB-C", Online),
            LinkState.Connecting => ("CONECTANDO", Secondary),
            LinkState.NoPhone => ("SEM CELULAR", Alert),
            LinkState.AppClosed => ("ABRA NO CELULAR", Alert),
            _ => ("SEM PC", Alert)
        };

        Font(Regular, size);
        var width = _text.MeasureText(label);
        var left = Middle - (width + 18) / 2;
        _fill.Color = color;
        canvas.DrawCircle(left + 5, y, 5, _fill);
        Text(canvas, label, left + 18, y + size * 0.34f, _state is LinkState.Live or LinkState.Connecting ? Secondary : Alert);
    }

    /// <summary>Os modelos da CPU e da GPU, numa linha entre o estado e os medidores.</summary>
    private void DrawHardwareNames(Canvas canvas)
    {
        const float maxWidth = 330;

        var cpu = Known(_data?.Cpu.Name, "CPU");
        var gpu = Known(_data?.Gpu.Name, "GPU");
        if (cpu is null && gpu is null)
            return;

        Font(Regular, 14.5f);
        var line = cpu is null || gpu is null ? cpu ?? gpu! : cpu + Separator + gpu;

        // Na borda redonda falta largura: a marca da placa de vídeo é o que sai primeiro.
        if (_text.MeasureText(line) > maxWidth && gpu is not null && gpu.IndexOf(' ') is > 0 and var space)
            line = cpu is null ? gpu[(space + 1)..] : cpu + Separator + gpu[(space + 1)..];

        Centered(canvas, line, Middle, 86, Secondary);
    }

    private static string? Known(string? name, string placeholder) =>
        string.IsNullOrWhiteSpace(name) || name == placeholder ? null : name;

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
        var area = _media is null ? AutoButton : AutoButtonLeft;
        DrawOutlined(canvas, area, _pressed == Button.Auto);
        Font(Medium, 15);
        Centered(canvas, "AUTO", area.CenterX(), area.CenterY() + 5.5f, Secondary);
    }

    private void DrawOutlined(Canvas canvas, RectF area, bool pressed)
    {
        if (pressed)
        {
            _fill.Color = Divider;
            canvas.DrawRoundRect(area, 9, 9, _fill);
        }

        _stroke.StrokeWidth = 1.5f;
        _stroke.Color = Outline;
        canvas.DrawRoundRect(area, 9, 9, _stroke);
    }

    private void DrawPlayer(Canvas canvas, MediaInfo media)
    {
        var cpu = _data?.Cpu;
        var cpuHot = cpu?.Temp >= TelemetryFormat.ThermalAlertCelsius;
        DrawEdgeGauge(canvas, 180, 55, $"CPU {Percent(cpu?.Load)}", cpu?.Load ?? 0, Cpu, CpuTrack, cpuHot);

        var gpu = _data?.Gpu;
        var gpuHot = gpu?.Temp >= TelemetryFormat.ThermalAlertCelsius;
        DrawEdgeGauge(canvas, 246, 48, $"GPU {Percent(gpu?.Load)}", gpu?.Load ?? 0, Gpu, GpuTrack, gpuHot);

        var ram = _data?.Ram;
        var ramUsed = ram is null ? TelemetryFormat.Missing : string.Create(TelemetryFormat.Culture, $"{ram.UsedGb:0.0}G");
        DrawEdgeGauge(canvas, 305, 55, $"RAM {ramUsed}", ram?.Percent ?? 0, Ram, RamTrack, false);

        // Só cabe um detalhe da GPU: a temperatura toma o lugar da VRAM quando vira alerta.
        Font(Regular, 16);
        var vram = gpu?.VramUsedGb is { } used ? string.Create(TelemetryFormat.Culture, $"VRAM {used:0.0}G") : "";
        Centered(canvas, gpuHot ? Celsius(gpu?.Temp) ?? "" : vram, Middle, 112, gpuHot ? Alert : Secondary);
        Centered(canvas, Celsius(cpu?.Temp) ?? "", 84, 246, cpuHot ? Alert : Cpu);
        Centered(canvas, ram is null ? "" : Percent(ram.Percent), 396, 246, Ram);

        Font(Medium, 16);
        Centered(canvas, "CLAUDE TOKENS", Middle, 143, Claude);
        DrawPlayerUsage(canvas, "HOJE: ", 184, _data?.Claude.Today);
        DrawPlayerUsage(canvas, "SEMANA: ", 229, _data?.Claude.Week);

        _fill.Color = Card;
        canvas.DrawPath(PlayerCard, _fill);
        _stroke.StrokeWidth = 1.5f;
        _stroke.Color = CardEdge;
        canvas.DrawPath(PlayerCard, _stroke);

        DrawTrack(canvas, media);
        DrawRoundButton(canvas, Button.Previous, 152, 32, PreviousIcon, media.CanPrevious);
        DrawRoundButton(canvas, Button.Toggle, Middle, 37, media.Playing ? PauseIcon : PlayIcon, true);
        DrawRoundButton(canvas, Button.Next, 328, 32, NextIcon, media.CanNext);
        if (media.Volume is not null)
            DrawSpeaker(canvas, media.Muted);
        DrawFansPill(canvas);
    }

    /// <summary>Medidor junto à borda do relógio, com o texto acompanhando a curva por dentro.</summary>
    private void DrawEdgeGauge(Canvas canvas, float start, float sweep, string label, int percent, Color color, Color track, bool hot)
    {
        const float radius = 189;
        const float baseline = 151;

        _stroke.StrokeWidth = 12;
        _stroke.Color = hot ? AlertTrack : track;
        canvas.DrawArc(Ring(radius), start, sweep, false, _stroke);
        if (percent > 0)
        {
            _stroke.Color = hot ? Alert : color;
            canvas.DrawArc(Ring(radius), start, sweep * Math.Min(percent, 100) / 100, false, _stroke);
        }

        // "RAM 128.0G" precisa caber na mesma curva que "GPU 7%".
        const float longest = 122;
        Font(Bold, 25);
        var width = _text.MeasureText(label);
        if (width > longest)
            _text.TextSize *= longest / width;
        Curved(canvas, label, baseline, start + sweep / 2, true, hot ? Alert : color);
    }

    private void DrawPlayerUsage(Canvas canvas, string name, float y, UsageTotal? usage)
    {
        const float left = 126;
        const float right = 354;

        var x = left;
        Font(Regular, 17);
        Text(canvas, name, x, y - 12, Secondary);
        x += _text.MeasureText(name);
        Font(Medium, 17);
        var tokens = usage is null ? TelemetryFormat.Missing : TelemetryFormat.Tokens(usage.Tokens);
        Text(canvas, tokens, x, y - 12, Primary);
        x += _text.MeasureText(tokens + " ");
        if (usage is not null)
        {
            Font(Regular, 16);
            // Sem os centavos, um custo de três dígitos ainda deixa espaço para a porcentagem.
            var cost = usage.CostUsd < 100 ? TelemetryFormat.Dollars(usage.CostUsd) : string.Create(TelemetryFormat.Culture, $"${usage.CostUsd:0}");
            Text(canvas, $"({cost})", x, y - 12, Secondary);
            Font(Medium, 16);
            var percent = Percent(usage.Percent);
            Text(canvas, percent, right - _text.MeasureText(percent), y - 12, Claude);
        }

        DrawLine(canvas, left, right, y, 8, ClaudeTrack);
        if (usage is { Percent: > 0 })
            DrawLine(canvas, left, left + (right - left) * Math.Min(usage.Percent, 100) / 100, y, 8, Claude);
    }

    private void DrawTrack(Canvas canvas, MediaInfo media)
    {
        const float y = 291;
        const float iconSpace = 26;
        const float longest = 320;

        Font(Medium, 20);
        var title = Shorten(media.Title, longest - iconSpace);
        var titleWidth = _text.MeasureText(title);
        Font(Regular, 20);
        var artist = media.Artist is null ? "" : Shorten(Separator + media.Artist, longest - iconSpace - titleWidth);

        var left = Middle - (iconSpace + titleWidth + _text.MeasureText(artist)) / 2;
        DrawIcon(canvas, NoteIcon, left + 9, y - 7, 23, Primary);
        Text(canvas, artist, left + iconSpace + titleWidth, y, Secondary);
        Font(Medium, 20);
        Text(canvas, title, left + iconSpace, y, Primary);
    }

    private void DrawRoundButton(Canvas canvas, Button button, float x, float radius, Path? icon, bool enabled)
    {
        var main = button == Button.Toggle;
        var pressed = _pressed == button;
        _fill.Color = main ? pressed ? Secondary : Color.White : pressed ? CardPressed : CardButton;
        canvas.DrawCircle(x, ButtonsY, radius, _fill);
        DrawIcon(canvas, icon, x, ButtonsY, radius * 1.05f, main ? Card : enabled ? Primary : Outline);
    }

    private void DrawSpeaker(Canvas canvas, bool muted)
    {
        var color = _pressed == Button.Mute ? Color.White : Secondary;
        DrawIcon(canvas, SpeakerIcon, Middle, SpeakerY, 26, color);
        _stroke.StrokeWidth = 2;
        _stroke.Color = color;
        if (muted)
        {
            canvas.DrawLine(Middle + 5, SpeakerY - 4, Middle + 13, SpeakerY + 4, _stroke);
            canvas.DrawLine(Middle + 13, SpeakerY - 4, Middle + 5, SpeakerY + 4, _stroke);
            return;
        }

        foreach (var radius in (ReadOnlySpan<float>)[6, 11])
            canvas.DrawArc(Middle + 1 - radius, SpeakerY - radius, Middle + 1 + radius, SpeakerY + radius, -42, 84, false, _stroke);
    }

    /// <summary>As duas ventoinhas em uma linha; o toque abre o painel com os controles delas.</summary>
    private void DrawFansPill(Canvas canvas)
    {
        const float radius = 196;
        const float iconSpace = 22;

        var fans = _cpuFan.Percent is null && _gpuFan.Percent is null
            ? "FANS: sem sensor"
            : $"FANS: CPU {Percent(_cpuFan.Percent)}{Separator}GPU {Percent(_gpuFan.Percent)}";
        Font(Medium, 15);
        var angle = Degrees(_text.MeasureText(fans) + iconSpace, radius);

        _stroke.StrokeWidth = 27;
        _stroke.Color = _pressed == Button.Fans ? CardPressed : CardButton;
        canvas.DrawArc(Ring(radius - 5), 90 - angle / 2, angle, false, _stroke);
        Curved(canvas, fans, radius, 90 + Degrees(iconSpace, radius) / 2, false, Primary);

        // Engrenagem na ponta direita, onde a curva termina.
        var end = (90 - angle / 2 + 2) * MathF.PI / 180;
        var x = Middle + (radius - 5) * MathF.Cos(end);
        var y = Middle + (radius - 5) * MathF.Sin(end);
        _stroke.StrokeWidth = 2.2f;
        _stroke.Color = Primary;
        canvas.DrawCircle(x, y, 4.6f, _stroke);
        for (var tooth = 0; tooth < 8; tooth++)
        {
            var (sin, cos) = MathF.SinCos(tooth * MathF.PI / 4);
            canvas.DrawLine(x + 5.8f * cos, y + 5.8f * sin, x + 7.2f * cos, y + 7.2f * sin, _stroke);
        }
    }

    /// <summary>A metade de baixo do relógio, com os cantos arredondados e a base acompanhando a borda.</summary>
    private static Path CreatePlayerCard()
    {
        var card = new Path();
        card.AddRoundRect(34, 258, Size - 34, Size + 60, 50, 50, Path.Direction.Cw!);
        var circle = new Path();
        circle.AddCircle(Middle, Middle, 216, Path.Direction.Cw!);
        card.InvokeOp(circle, Path.Op.Intersect!);
        return card;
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
                _dragged = ShowsPlayer ? null : FanAt(x, y);
                _pressed = _dragged is null ? ButtonAt(x, y) : Button.None;
                if (_dragged is null && _pressed == Button.None)
                    return false;

                // Senão o Wear OS entende o arraste para a direita como "fechar o app".
                Parent?.RequestDisallowInterceptTouchEvent(true);
                _dragged?.DragTo(x);
                break;

            case MotionEventActions.Move:
                _dragged?.DragTo(x);
                if (ButtonAt(x, y) != _pressed)
                    _pressed = Button.None;
                break;

            case MotionEventActions.Up:
                if (_dragged is { } fan)
                {
                    fan.Hold();
                    Request(new DeckCommand("set_fan", fan.Target, fan.Percent));
                }
                else
                {
                    Press(_pressed);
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

    private void Press(Button button)
    {
        switch (button)
        {
            case Button.Auto:
                _cpuFan.Release();
                _gpuFan.Release();
                Request(new DeckCommand("reset_fan"));
                break;
            case Button.Previous:
                Request(new DeckCommand("media_previous"));
                break;
            case Button.Next:
                Request(new DeckCommand("media_next"));
                break;
            case Button.Toggle when _media is { } media:
                Anticipate(media with { Playing = !media.Playing });
                Request(new DeckCommand("media_toggle"));
                break;
            case Button.Mute when _media is { } media:
                Anticipate(media with { Muted = !media.Muted });
                Request(new DeckCommand("toggle_mute"));
                break;
            case Button.Fans:
            case Button.Player:
                _playerOpen = button == Button.Player;
                _playerUntil = DateTime.UtcNow + PausedLimit;
                PerformHapticFeedback(FeedbackConstants.VirtualKey);
                break;
        }
    }

    /// <summary>Mostra o efeito do toque na hora e ignora o PC até ele ter tempo de responder.</summary>
    private void Anticipate(MediaInfo media)
    {
        _media = media;
        _wasPlaying = media.Playing;
        _playerUntil = DateTime.UtcNow + PausedLimit;
        _mediaHoldUntil = DateTime.UtcNow + MediaSettleTime;
    }

    private void Request(DeckCommand command)
    {
        PerformHapticFeedback(FeedbackConstants.VirtualKey);
        CommandRequested?.Invoke(command);
    }

    private void EndTouch()
    {
        _dragged = null;
        _pressed = Button.None;
    }

    private Button ButtonAt(float x, float y)
    {
        var side = x - Middle;
        if (!ShowsPlayer)
        {
            return y < 408 || Math.Abs(side) > 95 ? Button.None
                : _media is null ? Math.Abs(side) < 65 ? Button.Auto : Button.None
                : side < 0 ? Button.Auto : Button.Player;
        }

        // A linha das ventoinhas acompanha a borda de baixo; o alto-falante fica logo acima dela.
        var fromCenter = MathF.Sqrt(side * side + (y - Middle) * (y - Middle));
        if (fromCenter > 174 && y > 385)
            return Button.Fans;
        if (y > ButtonsY + 40)
            return Math.Abs(side) < 45 && _media is { Volume: not null } ? Button.Mute : Button.None;
        if (y < ButtonsY - 40)
            return Button.None;

        return Math.Abs(side) <= 42 ? Button.Toggle
            : Math.Abs(side) > 132 ? Button.None
            : side < 0 ? _media is { CanPrevious: true } ? Button.Previous : Button.None
            : _media is { CanNext: true } ? Button.Next : Button.None;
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

    /// <summary>Texto sobre um círculo centrado no relógio: para fora na parte de cima, para dentro na de baixo.</summary>
    private void Curved(Canvas canvas, string text, float radius, float middleAngle, bool clockwise, Color color)
    {
        var half = Degrees(_text.MeasureText(text), radius) / 2 + 1;
        using var path = new Path();
        path.AddArc(Ring(radius), clockwise ? middleAngle - half : middleAngle + half, clockwise ? half * 2 : -half * 2);
        _text.Color = color;
        _text.TextAlign = Paint.Align.Center;
        canvas.DrawTextOnPath(text, path, 0, 0, _text);
        _text.TextAlign = Paint.Align.Left;
    }

    private void DrawIcon(Canvas canvas, Path? icon, float x, float y, float size, Color color)
    {
        if (icon is null)
            return;

        canvas.Save();
        canvas.Translate(x - size / 2, y - size / 2);
        canvas.Scale(size / 24, size / 24);
        _fill.Color = color;
        canvas.DrawPath(icon, _fill);
        canvas.Restore();
    }

    /// <summary>Corta com reticências o que não couber, na fonte atual.</summary>
    private string Shorten(string text, float width)
    {
        if (_text.MeasureText(text) <= width)
            return text;

        var room = width - _text.MeasureText("…");
        var count = room <= 0 ? 0 : _text.BreakText(text, true, room, null);
        return count == 0 ? "" : text[..count].TrimEnd() + "…";
    }

    private static RectF Ring(float radius) => new(Middle - radius, Middle - radius, Middle + radius, Middle + radius);

    private static float Degrees(float length, float radius) => length / radius * 180 / MathF.PI;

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
