using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace FridayAssistant;

internal sealed record VoiceOutputDevice(string? Id, string Name)
{
    public override string ToString() => Name;
}

internal static class VoiceOutput
{
    internal static bool IsDeviceError(Exception ex) => ex is COMException or
        UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException;

    public static List<VoiceOutputDevice> ListDevices()
    {
        using var enumerator = new MMDeviceEnumerator();
        var devices = new List<VoiceOutputDevice>();
        foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            using (device) devices.Add(new VoiceOutputDevice(device.ID, device.FriendlyName));
        }
        return devices;
    }

    public static async Task PlayAsync(IWaveProvider audio, string? outputId, CancellationToken cancellation,
        Action<double>? playbackLevel = null)
    {
        cancellation.ThrowIfCancellationRequested();
        IWaveProvider provider = playbackLevel is null ? audio : new SpeechLevelMeter(audio, playbackLevel);
        using var endpoint = FindEndpoint(outputId);
        using var player = CreatePlayer(endpoint, provider);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        player.PlaybackStopped += (_, e) =>
        {
            if (e.Exception is not null) finished.TrySetException(e.Exception);
            else finished.TrySetResult();
        };

        try
        {
            cancellation.ThrowIfCancellationRequested();
            player.Play();
            await finished.Task.WaitAsync(cancellation);
        }
        finally
        {
            player.Stop();
            playbackLevel?.Invoke(0);
        }
    }

    private static MMDevice? FindEndpoint(string? id)
    {
        if (id is null) return null;
        MMDevice? endpoint = null;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            endpoint = enumerator.GetDevice(id);
            if (endpoint.State == DeviceState.Active && endpoint.DataFlow == DataFlow.Render)
                return endpoint;
        }
        catch (Exception ex) when (IsDeviceError(ex)) { }
        endpoint?.Dispose();
        return null;
    }

    private static IWavePlayer CreatePlayer(MMDevice? endpoint, IWaveProvider provider)
    {
        if (endpoint is not null)
        {
            WasapiOut? selected = null;
            try
            {
                selected = new WasapiOut(endpoint, AudioClientShareMode.Shared, true, 90);
                selected.Init(provider);
                return selected;
            }
            catch (Exception ex) when (IsDeviceError(ex)) { selected?.Dispose(); }
        }

        var defaultPlayer = new WaveOutEvent { DesiredLatency = 90, NumberOfBuffers = 3 };
        try
        {
            defaultPlayer.Init(provider);
            return defaultPlayer;
        }
        catch
        {
            defaultPlayer.Dispose();
            throw;
        }
    }
}
