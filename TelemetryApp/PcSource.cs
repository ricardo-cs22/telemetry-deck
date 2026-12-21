namespace TelemetryApp;

/// <summary>De qual PC vêm os dados: o do cabo USB ou o de casa, pelo Tailscale. A escolha fica salva no celular.</summary>
public static class PcSource
{
    private const string AddressKey = "home_address";
    private const string SelectedKey = "home_selected";
    private static readonly Uri Usb = new("ws://127.0.0.1:5000/ws");

    /// <summary>Endereço do PC de casa na rede do Tailscale; vazio enquanto não for informado.</summary>
    public static string HomeAddress
    {
        get => Preferences.Get(AddressKey, "");
        set => Preferences.Set(AddressKey, value);
    }

    public static bool IsHome
    {
        get => Preferences.Get(SelectedKey, false);
        set => Preferences.Set(SelectedKey, value);
    }

    /// <summary>De longe é sempre com TLS; o certificado também garante que é o PC certo.</summary>
    public static Uri Endpoint => IsHome ? new Uri($"wss://{HomeAddress}/ws") : Usb;

    /// <summary>Aceita o endereço como o Tailscale mostra, com ou sem https:// e barra no final.</summary>
    /// <returns>Só o nome do PC, ou nulo se o texto não for um endereço.</returns>
    public static string? ParseAddress(string text)
    {
        text = text.Trim();
        if (!text.Contains("://"))
            text = "https://" + text;

        return Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.HostNameType == UriHostNameType.Dns && uri.Host.Contains('.')
            ? uri.Authority
            : null;
    }
}
