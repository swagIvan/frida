using System.Windows.Controls;

namespace FridayAssistant;

public partial class MainWindow
{
    private enum ListeningMode { Standard, OnDemand, Keyword }

    private ListeningMode _listeningMode;
    private bool _resumeListeningAfterOnDemand;

    private bool IsOnDemand => _listeningMode == ListeningMode.OnDemand;
    private bool IsEconomical => _listeningMode != ListeningMode.Standard;

    private void LoadListeningMode(int value)
    {
        _listeningMode = Enum.IsDefined(typeof(ListeningMode), value) ? (ListeningMode)value : ListeningMode.Standard;
        ListeningModeCombo.SelectedIndex = (int)_listeningMode;
    }

    private void RefreshListeningModeSettings()
    {
        ListenOnStartupCheck.IsEnabled = !IsOnDemand;
        WarmVoiceCombo.IsEnabled = !IsEconomical;
        NaturalVoice.SetIdleTime(IsEconomical ? 5 : SelectedVoiceIdleTime());
        ListeningModeHint.Text = _listeningMode switch
        {
            ListeningMode.OnDemand => "Вызов и диктовка по клавише. Распознавание загружается при обращении. Голос выгружается через 5 секунд.",
            ListeningMode.Keyword => "В фоне Фрида ждёт имя. Полное распознавание включается после обращения, голос выгружается через 5 секунд.",
            _ => "При включённом прослушивании распознавание готово к вызову по имени. Время хранения голоса можно выбрать ниже."
        };
        if (_listenFromTray is not null) _listenFromTray.Enabled = !IsOnDemand;
    }

    private async void ListeningMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || _loadingSettings || ListeningModeCombo.SelectedIndex < 0) return;
        var selected = (ListeningMode)ListeningModeCombo.SelectedIndex;
        var previous = _listeningMode;
        if (selected == previous) return;
        if (_starting || _hold is not null || _decodingHold)
        {
            ListeningModeCombo.SelectedIndex = (int)previous;
            ListeningModeFeedback.Text = "Дождись завершения распознавания и попробуй снова.";
            return;
        }

        _listeningMode = selected;
        if (!SaveSettings())
        {
            _listeningMode = previous;
            ListeningModeCombo.SelectedIndex = (int)previous;
            ListeningModeFeedback.Text = "Не удалось сохранить режим.";
            return;
        }

        bool restart = _isListening || (previous == ListeningMode.OnDemand &&
            (_resumeListeningAfterOnDemand || ListenOnStartupCheck.IsChecked == true));
        _resumeListeningAfterOnDemand = IsOnDemand && _isListening;
        if (_isListening) StopListening();
        RefreshListeningModeSettings();
        ListeningModeFeedback.Text = "Режим сохранён.";
        SetStatus("Готова", "#A0A4B4");
        if (!IsOnDemand && restart) await StartListeningAsync();
    }
}
