namespace TelemetryApp;

public partial class MainPage : ContentPage
{
    private const string Missing = TelemetryFormat.Missing;
    private const string Separator = "  ·  ";
    private static readonly IFormatProvider Culture = TelemetryFormat.Culture;
    private static readonly TimeSpan MediaSettleTime = TimeSpan.FromSeconds(2);

    private readonly TelemetryClient _client = LinkService.Client;
    private readonly FanRow _cpuFan;
    private readonly FanRow _gpuFan;
    private readonly HeldSlider _volume;
    private MediaInfo? _media;
    private DateTime _mediaHoldUntil;

    public MainPage()
    {
        InitializeComponent();
        EndpointLabel.Text = _client.Endpoint.Authority;
        EditAddressLabel.IsVisible = PcSource.IsHome;

        _cpuFan = new FanRow(CpuFanSlider, CpuFanSpan, CpuFanUnitSpan, CpuFanPercentLabel, percent => _client.SendAsync(new DeckCommand("set_fan", "cpu", percent)));
        _gpuFan = new FanRow(GpuFanSlider, GpuFanSpan, GpuFanUnitSpan, GpuFanPercentLabel, percent => _client.SendAsync(new DeckCommand("set_fan", "gpu", percent)));
        _volume = new HeldSlider(VolumeSlider, _ => { }, percent => _client.SendAsync(new DeckCommand("set_volume", Value: percent)));

        ShowConnection(false);
    }

    // A conexão é do serviço e sobrevive à tela; aqui só se liga e desliga a exibição.
    protected override void OnAppearing()
    {
        base.OnAppearing();
        _client.ConnectionChanged += OnConnectionChanged;
        _client.SnapshotReceived += OnSnapshotReceived;
        AutoSource.Switched += OnAutoSwitched;
        ShowConnection(_client.IsConnected);
    }

    protected override void OnDisappearing()
    {
        _client.ConnectionChanged -= OnConnectionChanged;
        _client.SnapshotReceived -= OnSnapshotReceived;
        AutoSource.Switched -= OnAutoSwitched;
        base.OnDisappearing();
    }

    private void OnConnectionChanged(bool connected) => Dispatcher.Dispatch(() => ShowConnection(connected));

    private void OnSnapshotReceived(TelemetrySnapshot snapshot) => Dispatcher.Dispatch(() => Show(snapshot));

    // O cabo entrou ou saiu e o PC mudou sozinho.
    private void OnAutoSwitched() => Dispatcher.Dispatch(Reload);

    private async void OnAutoClicked(object? sender, EventArgs e)
    {
        _cpuFan.Release();
        _gpuFan.Release();
        await _client.SendAsync(new DeckCommand("reset_fan"));
    }

    private async void OnPreviousClicked(object? sender, EventArgs e) => await _client.SendAsync(new DeckCommand("media_previous"));

    private async void OnNextClicked(object? sender, EventArgs e) => await _client.SendAsync(new DeckCommand("media_next"));

    private async void OnPlayClicked(object? sender, EventArgs e)
    {
        if (_media is { } media)
            Anticipate(media with { Playing = !media.Playing });
        await _client.SendAsync(new DeckCommand("media_toggle"));
    }

    private async void OnMuteClicked(object? sender, EventArgs e)
    {
        if (_media is { } media)
            Anticipate(media with { Muted = !media.Muted });
        await _client.SendAsync(new DeckCommand("toggle_mute"));
    }

    /// <summary>Mostra o efeito do toque na hora e ignora o PC até ele ter tempo de responder.</summary>
    private void Anticipate(MediaInfo media)
    {
        ShowMedia(media, readOnly: false);
        _mediaHoldUntil = DateTime.UtcNow + MediaSettleTime;
    }

    private async void OnSourceTapped(object? sender, TappedEventArgs e)
    {
        AutoSource.ChoseManually();
        if (PcSource.IsHome)
            Use(home: false);
        else if (PcSource.HomeAddress.Length > 0 || await AskHomeAddressAsync())
            Use(home: true);
    }

    private async void OnEditAddressTapped(object? sender, TappedEventArgs e)
    {
        if (await AskHomeAddressAsync())
            Use(home: true);
    }

    private async Task<bool> AskHomeAddressAsync()
    {
        var typed = await DisplayPromptAsync("PC de casa", "Endereço do PC no Tailscale", "Salvar", "Cancelar",
            placeholder: "pc-casa.tail1234.ts.net", keyboard: Keyboard.Url, initialValue: PcSource.HomeAddress);
        if (typed is null)
            return false;

        if (PcSource.ParseAddress(typed) is not { } address)
        {
            await DisplayAlertAsync("Endereço inválido", "Use o que o comando tailscale serve mostrou no PC, como pc-casa.tail1234.ts.net.", "OK");
            return false;
        }

        PcSource.HomeAddress = address;
        return true;
    }

    private void Use(bool home)
    {
        PcSource.IsHome = home;
        _client.SwitchTo(PcSource.Endpoint);
        Reload();
    }

    private void Reload()
    {
        // Página nova, para os números de um PC nunca aparecerem com o nome do outro.
        if (Window is { } window)
            window.Page = new MainPage();
    }

    private void ShowConnection(bool connected)
    {
        StatusLabel.Text = !connected ? "DESCONECTADO" : PcSource.IsHome ? "CASA" : "USB-C";
        StatusLabel.TextColor = Resource(connected ? "TextSecondary" : "Alert");
        StatusDot.Fill = new SolidColorBrush(Resource(connected ? "Gpu" : "Alert"));

        // Sem conexão os últimos números continuam na tela, mas apagados, para não passarem por atuais.
        Panel.Opacity = connected ? 1 : 0.4;
        AutoButton.IsEnabled = connected;
        MediaControls.IsEnabled = connected;
        if (!connected)
        {
            FpsLabel.Text = $"{Missing} FPS";
            ShowClaudeStatus(false);
            _cpuFan.Disable();
            _gpuFan.Disable();
            _volume.Disable();
        }
    }

    private void Show(TelemetrySnapshot data)
    {
        FpsLabel.Text = data.Fps > 0 ? $"{data.Fps} FPS" : $"{Missing} FPS";
        ShowCpu(data.Cpu);
        ShowGpu(data.Gpu);
        ShowRam(data.Ram);
        ShowClaude(data.Claude);
        _cpuFan.Show(data.Cpu.FanRpm, data.Cpu.FanPct, data.Remote);
        _gpuFan.Show(data.Gpu.FanRpm, data.Gpu.FanPct, data.Remote);
        AutoButton.IsVisible = !data.Remote;
        if (DateTime.UtcNow >= _mediaHoldUntil)
            ShowMedia(data.Media, data.Remote);
    }

    private void ShowCpu(CpuInfo cpu)
    {
        CpuNameSpan.Text = HardwareName(cpu.Name, "CPU");
        CpuLoadLabel.Text = $"{cpu.Load}%";
        CpuBar.Progress = cpu.Load / 100.0;
        var clock = cpu.ClockGhz is { } ghz ? string.Create(Culture, $"{ghz:0.0} GHz") : cpu.Name;
        ShowThermalDetail(CpuTempSpan, CpuDetailSpan, CpuBar, cpu.Temp, clock, "Cpu");
    }

    private void ShowGpu(GpuInfo gpu)
    {
        GpuNameSpan.Text = HardwareName(gpu.Name, "GPU");
        GpuLoadLabel.Text = $"{gpu.Load}%";
        GpuBar.Progress = gpu.Load / 100.0;
        var vram = gpu is { VramUsedGb: { } used, VramTotalGb: { } total }
            ? string.Create(Culture, $"VRAM {used:0.0} / {total:0.0} GB")
            : gpu.Name;
        ShowThermalDetail(GpuTempSpan, GpuDetailSpan, GpuBar, gpu.Temp, vram, "Gpu");
    }

    /// <summary>O modelo ao lado do título; nada quando o servidor não conhece o nome.</summary>
    private static string HardwareName(string? name, string title) =>
        string.IsNullOrWhiteSpace(name) || name == title ? "" : "   " + name;

    private void ShowRam(RamInfo ram)
    {
        RamUsedLabel.Text = string.Create(Culture, $"{ram.UsedGb:0.0} GB");
        RamBar.Progress = ram.Percent / 100.0;
        RamDetailLabel.Text = ram.Mhz is { } mhz ? $"{ram.Percent}%{Separator}{mhz} MHz" : $"{ram.Percent}%";
    }

    private void ShowClaude(ClaudeInfo claude)
    {
        // Sem janela de uso aberta não houve atividade recente.
        ShowClaudeStatus(claude is { Model: not null, ResetIn: not null });
        ShowUsage(claude.Today, TodayTokensSpan, TodayCostSpan, TodayPercentLabel, TodayBar);
        ShowUsage(claude.Week, WeekTokensSpan, WeekCostSpan, WeekPercentLabel, WeekBar);
    }

    private static void ShowUsage(UsageTotal? usage, Span tokens, Span cost, Label percent, MeterBar bar)
    {
        tokens.Text = usage is null ? Missing : TelemetryFormat.Tokens(usage.Tokens);
        cost.Text = usage is null ? "" : Separator + TelemetryFormat.Dollars(usage.CostUsd);
        percent.Text = usage is null ? Missing : $"{usage.Percent}%";
        bar.Progress = (usage?.Percent ?? 0) / 100.0;
    }

    private void ShowMedia(MediaInfo? media, bool readOnly)
    {
        var artworkChanged = media?.ArtworkId != _media?.ArtworkId;
        _media = media;

        MediaPanel.IsVisible = media is not null;
        Grid.SetColumn(FanPanel, media is null ? 0 : 1);
        Grid.SetColumnSpan(FanPanel, media is null ? 2 : 1);
        if (artworkChanged)
            ArtworkImage.Source = media?.ArtworkId is { } id ? ImageSource.FromUri(_client.ArtworkUri(id)) : null;
        if (media is null)
            return;

        MediaStateSpan.Text = media.Playing ? "Tocando: " : "Pausado: ";
        MediaTitleSpan.Text = media.Title;
        MediaArtistSpan.Text = media.Artist is null ? "" : Separator + media.Artist;

        MediaControls.IsVisible = !readOnly;
        PlayButton.Source = media.Playing ? "media_pause.png" : "media_play.png";
        SetEnabled(PreviousButton, media.CanPrevious);
        SetEnabled(NextButton, media.CanNext);

        MuteButton.IsVisible = VolumeSlider.IsVisible = media.Volume is not null;
        MuteButton.Source = media.Muted ? "volume_off.png" : "volume_on.png";
        _volume.Show(media.Volume, readOnly);
    }

    private static void SetEnabled(ImageButton button, bool enabled)
    {
        button.IsEnabled = enabled;
        button.Opacity = enabled ? 1 : 0.35;
    }

    private void ShowClaudeStatus(bool active)
    {
        ClaudeStatusLabel.Text = active ? "CLAUDE ATIVO" : "CLAUDE INATIVO";
        ClaudeDot.Fill = new SolidColorBrush(Resource(active ? "Claude" : "TextSecondary"));
    }

    private void ShowThermalDetail(Span temperatureSpan, Span detailSpan, MeterBar bar, int? temperature, string? detail, string normalColor)
    {
        var alert = temperature >= TelemetryFormat.ThermalAlertCelsius;
        bar.BarColor = Resource(alert ? "Alert" : normalColor);
        temperatureSpan.TextColor = Resource(alert ? "Alert" : "TextSecondary");
        temperatureSpan.Text = temperature is { } celsius ? $"{celsius}°C" : "";
        detailSpan.Text = temperature is null ? detail ?? Missing : Separator + (detail ?? Missing);
    }

    private Color Resource(string key) => (Color)Resources[key];

    /// <summary>Uma ventoinha no painel: rotação, percentual e slider.</summary>
    private sealed class FanRow(Slider slider, Span rpm, Span unit, Label percentLabel, Func<int, Task> send)
    {
        private readonly HeldSlider _slider = new(slider, percent => percentLabel.Text = percent is { } value ? $"{value}%" : Missing, send);

        public void Show(int? speed, int? percent, bool readOnly)
        {
            rpm.Text = speed?.ToString(Culture) ?? "";
            unit.Text = speed is not null ? " RPM" : percent is null ? "sem sensor" : "-- RPM";
            _slider.Show(percent, readOnly);
        }

        public void Release() => _slider.Release();

        public void Disable() => _slider.Disable();
    }

    /// <summary>Slider que só envia ao soltar e depois segura o valor pedido até o PC chegar nele.</summary>
    private sealed class HeldSlider
    {
        private readonly Slider _slider;
        private readonly Action<int?> _display;
        private bool _dragging;
        private DateTime _holdUntil;

        public HeldSlider(Slider slider, Action<int?> display, Func<int, Task> send)
        {
            _slider = slider;
            _display = display;

            slider.DragStarted += (_, _) => _dragging = true;
            slider.ValueChanged += (_, e) =>
            {
                if (_dragging)
                    display((int)Math.Round(e.NewValue));
            };
            slider.DragCompleted += async (_, _) =>
            {
                _dragging = false;
                _holdUntil = DateTime.UtcNow + TelemetryFormat.FanSettleTime;
                var percent = (int)Math.Round(slider.Value);
                display(percent);
                await send(percent);
            };
        }

        public void Show(int? percent, bool readOnly)
        {
            _slider.IsEnabled = percent is not null && !readOnly;
            if (_dragging || DateTime.UtcNow < _holdUntil)
                return;

            _display(percent);
            _slider.Value = Math.Clamp(percent ?? 0, _slider.Minimum, _slider.Maximum);
        }

        public void Release() => _holdUntil = default;

        public void Disable()
        {
            _dragging = false;
            _slider.IsEnabled = false;
        }
    }
}
