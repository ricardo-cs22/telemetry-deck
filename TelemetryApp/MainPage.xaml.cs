namespace TelemetryApp;

public partial class MainPage : ContentPage
{
    private const string Missing = TelemetryFormat.Missing;
    private const string Separator = "  ·  ";
    private static readonly IFormatProvider Culture = TelemetryFormat.Culture;

    private readonly TelemetryClient _client = LinkService.Client;
    private readonly FanRow _cpuFan;
    private readonly FanRow _gpuFan;

    public MainPage()
    {
        InitializeComponent();
        EndpointLabel.Text = _client.Endpoint.Authority;
        EditAddressLabel.IsVisible = PcSource.IsHome;

        _cpuFan = new FanRow(CpuFanSlider, CpuFanSpan, CpuFanUnitSpan, CpuFanPercentLabel, percent => _client.SetFanAsync("cpu", percent));
        _gpuFan = new FanRow(GpuFanSlider, GpuFanSpan, GpuFanUnitSpan, GpuFanPercentLabel, percent => _client.SetFanAsync("gpu", percent));

        ShowConnection(false);
    }

    // A conexão é do serviço e sobrevive à tela; aqui só se liga e desliga a exibição.
    protected override void OnAppearing()
    {
        base.OnAppearing();
        _client.ConnectionChanged += OnConnectionChanged;
        _client.SnapshotReceived += OnSnapshotReceived;
        ShowConnection(_client.IsConnected);
    }

    protected override void OnDisappearing()
    {
        _client.ConnectionChanged -= OnConnectionChanged;
        _client.SnapshotReceived -= OnSnapshotReceived;
        base.OnDisappearing();
    }

    private void OnConnectionChanged(bool connected) => Dispatcher.Dispatch(() => ShowConnection(connected));

    private void OnSnapshotReceived(TelemetrySnapshot snapshot) => Dispatcher.Dispatch(() => Show(snapshot));

    private async void OnAutoClicked(object? sender, EventArgs e)
    {
        _cpuFan.Release();
        _gpuFan.Release();
        await _client.ResetFansAsync();
    }

    private async void OnSourceTapped(object? sender, TappedEventArgs e)
    {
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
        if (!connected)
        {
            FpsLabel.Text = $"{Missing} FPS";
            ShowClaudeStatus(false);
            _cpuFan.Disable();
            _gpuFan.Disable();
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
    }

    private void ShowCpu(CpuInfo cpu)
    {
        CpuLoadLabel.Text = $"{cpu.Load}%";
        CpuBar.Progress = cpu.Load / 100.0;
        var clock = cpu.ClockGhz is { } ghz ? string.Create(Culture, $"{ghz:0.0} GHz") : cpu.Name;
        ShowThermalDetail(CpuTempSpan, CpuDetailSpan, CpuBar, cpu.Temp, clock, "Cpu");
    }

    private void ShowGpu(GpuInfo gpu)
    {
        GpuLoadLabel.Text = $"{gpu.Load}%";
        GpuBar.Progress = gpu.Load / 100.0;
        var vram = gpu is { VramUsedGb: { } used, VramTotalGb: { } total }
            ? string.Create(Culture, $"VRAM {used:0.0} / {total:0.0} GB")
            : gpu.Name;
        ShowThermalDetail(GpuTempSpan, GpuDetailSpan, GpuBar, gpu.Temp, vram, "Gpu");
    }

    private void ShowRam(RamInfo ram)
    {
        RamUsedLabel.Text = string.Create(Culture, $"{ram.UsedGb:0.0} GB");
        RamBar.Progress = ram.Percent / 100.0;
        RamDetailLabel.Text = ram.Mhz is { } mhz ? $"{ram.Percent}%{Separator}{mhz} MHz" : $"{ram.Percent}%";
    }

    private void ShowClaude(ClaudeInfo claude)
    {
        // Sem janela de uso aberta não houve atividade recente: os números são da última sessão.
        ShowClaudeStatus(claude is { Model: not null, ResetIn: not null });

        TokensSpan.Text = TelemetryFormat.Tokens(claude.TotalTokens);
        ContextLimitSpan.Text = $" / {TelemetryFormat.Tokens(claude.ContextLimit)}";
        CostLabel.Text = TelemetryFormat.Dollars(claude.CostUsd);
        PercentLabel.Text = $"{claude.Percent}%";
        TokensBar.Progress = claude.Percent / 100.0;
        BreakdownLabel.Text = string.Join(Separator,
            $"IN {TelemetryFormat.Tokens(claude.InputTokens)}",
            $"OUT {TelemetryFormat.Tokens(claude.OutputTokens)}",
            $"CACHE {TelemetryFormat.Tokens(claude.CacheReadTokens)}");
        ResetLabel.Text = claude.ResetIn ?? Missing;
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

    /// <summary>Uma ventoinha no painel: rótulos, slider e o envio do comando ao soltar.</summary>
    private sealed class FanRow
    {
        private readonly Slider _slider;
        private readonly Span _rpm;
        private readonly Span _unit;
        private readonly Label _percentLabel;
        private bool _dragging;
        private DateTime _holdUntil;

        public FanRow(Slider slider, Span rpm, Span unit, Label percentLabel, Func<int, Task> send)
        {
            _slider = slider;
            _rpm = rpm;
            _unit = unit;
            _percentLabel = percentLabel;

            slider.DragStarted += (_, _) => _dragging = true;
            slider.ValueChanged += (_, e) =>
            {
                if (_dragging)
                    _percentLabel.Text = $"{Math.Round(e.NewValue)}%";
            };
            slider.DragCompleted += async (_, _) =>
            {
                _dragging = false;
                _holdUntil = DateTime.UtcNow + TelemetryFormat.FanSettleTime;
                var percent = (int)Math.Round(slider.Value);
                _percentLabel.Text = $"{percent}%";
                await send(percent);
            };
        }

        public void Show(int? rpm, int? percent, bool readOnly)
        {
            _rpm.Text = rpm?.ToString(Culture) ?? "";
            _unit.Text = rpm is not null ? " RPM" : percent is null ? "sem sensor" : "-- RPM";
            _slider.IsEnabled = percent is not null && !readOnly;
            if (_dragging || DateTime.UtcNow < _holdUntil)
                return;

            _percentLabel.Text = percent is { } current ? $"{current}%" : Missing;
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
