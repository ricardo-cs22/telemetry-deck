using System.Runtime.InteropServices;

namespace TelemetryServer;

/// <summary>Volume geral do Windows, na saída de som padrão do momento.</summary>
internal static class SystemVolume
{
    /// <returns>Nulo se o PC estiver sem saída de som.</returns>
    public static (int Percent, bool Muted)? Read()
    {
        try
        {
            var endpoint = Open();
            endpoint.GetMasterVolumeLevelScalar(out var level);
            endpoint.GetMute(out var muted);
            return ((int)Math.Round(level * 100), muted);
        }
        catch (COMException)
        {
            return null;
        }
    }

    public static void Set(double percent)
    {
        var endpoint = Open();
        endpoint.SetMasterVolumeLevelScalar((float)(Math.Clamp(percent, 0, 100) / 100), 0);

        // Quem mexe no volume quer ouvir.
        endpoint.SetMute(false, 0);
    }

    public static void ToggleMute()
    {
        var endpoint = Open();
        endpoint.GetMute(out var muted);
        endpoint.SetMute(!muted, 0);
    }

    private static IAudioEndpointVolume Open()
    {
        const int Render = 0;
        const int Multimedia = 1;
        const int InProcessServer = 1;

        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        enumerator.GetDefaultAudioEndpoint(Render, Multimedia, out var device);
        var id = typeof(IAudioEndpointVolume).GUID;
        device.Activate(ref id, InProcessServer, 0, out var endpoint);
        return (IAudioEndpointVolume)endpoint;
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumerator;

    // Nas três interfaces, a ordem dos métodos é a do cabeçalho do Windows e não pode mudar.

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        void EnumAudioEndpoints(int flow, int states, out nint devices);
        void GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        void Activate(ref Guid id, int context, nint parameters, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        void RegisterControlChangeNotify(nint callback);
        void UnregisterControlChangeNotify(nint callback);
        void GetChannelCount(out int count);
        void SetMasterVolumeLevel(float decibels, nint context);
        void SetMasterVolumeLevelScalar(float level, nint context);
        void GetMasterVolumeLevel(out float decibels);
        void GetMasterVolumeLevelScalar(out float level);
        void SetChannelVolumeLevel(int channel, float decibels, nint context);
        void SetChannelVolumeLevelScalar(int channel, float level, nint context);
        void GetChannelVolumeLevel(int channel, out float decibels);
        void GetChannelVolumeLevelScalar(int channel, out float level);
        void SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, nint context);
        void GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
    }
}
