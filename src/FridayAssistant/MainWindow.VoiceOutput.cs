using System.IO;
using System.Speech.Synthesis;
using System.Windows;
using System.Windows.Controls;
using NAudio.Wave;

namespace FridayAssistant;

public partial class MainWindow
{
    private string? _voiceOutputId;
    private bool _refreshingVoiceOutputs;

    private void RefreshVoiceOutputs()
    {
        _refreshingVoiceOutputs = true;
        try
        {
            var devices = new List<VoiceOutputDevice> { new(null, "Как в Windows") };
            try { devices.AddRange(VoiceOutput.ListDevices()); }
            catch (Exception ex) when (VoiceOutput.IsDeviceError(ex))
            {
                Log("Не удалось обновить список устройств вывода.");
            }
            var selected = devices.FirstOrDefault(device => device.Id == _voiceOutputId);
            if (selected is null)
            {
                selected = new VoiceOutputDevice(_voiceOutputId, "Отключённое устройство");
                devices.Add(selected);
                VoiceOutputFeedback.Text = "Устройство отключено. Используется выход Windows.";
            }
            else VoiceOutputFeedback.Text = "";

            VoiceOutputCombo.ItemsSource = devices;
            VoiceOutputCombo.SelectedItem = selected;
        }
        finally { _refreshingVoiceOutputs = false; }
    }

    private void RefreshVoiceOutputs_Click(object sender, RoutedEventArgs e) => RefreshVoiceOutputs();

    private void VoiceOutput_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshingVoiceOutputs || _loadingSettings || VoiceOutputCombo.SelectedItem is not VoiceOutputDevice device ||
            device.Id == _voiceOutputId) return;
        string? previous = _voiceOutputId;
        _voiceOutputId = device.Id;
        if (SaveSettings()) VoiceOutputFeedback.Text = "Устройство вывода сохранено.";
        else
        {
            _voiceOutputId = previous;
            RefreshVoiceOutputs();
            VoiceOutputFeedback.Text = "Не удалось сохранить устройство вывода.";
        }
    }

    private static async Task SpeakSystemOnOutputAsync(string text, string outputId, CancellationToken cancellation,
        Action<double> playbackLevel)
    {
        byte[] wave = await Task.Run(() =>
        {
            using var buffer = new MemoryStream();
            using var speech = new SpeechSynthesizer { Rate = 0, Volume = 100 };
            SelectRussianVoice(speech);
            speech.SetOutputToWaveStream(buffer);
            speech.Speak(text);
            speech.SetOutputToNull();
            return buffer.ToArray();
        }, cancellation);
        cancellation.ThrowIfCancellationRequested();
        using var stream = new MemoryStream(wave, writable: false);
        using var reader = new WaveFileReader(stream);
        await VoiceOutput.PlayAsync(reader, outputId, cancellation, playbackLevel);
    }
}
