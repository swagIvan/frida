namespace FridayAssistant;

public partial class MainWindow
{
    private WeatherPlace? _lastWeatherPlace;
    private int _weatherRequestId;

    private async Task<bool> HandleWeatherAsync(string command, bool deliberateFollowup)
    {
        bool canContinue = deliberateFollowup && _lastWeatherPlace is not null && DateTimeOffset.UtcNow <= _weatherUntil;
        if (!WeatherService.TryParse(command, canContinue, out var query)) return false;

        int requestId = ++_weatherRequestId;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(9));
            WeatherPlace? place = query.City is { } city
                ? await WeatherService.ResolveAsync(Http, city, timeout.Token)
                : WeatherService.SelectContext(_lastWeatherPlace, canContinue);
            if (_closing || requestId != _weatherRequestId) return true;
            if (place is null)
            {
                _weatherUntil = default;
                Speak("Не нашла этот город. Попробуй сказать «Погода в» и произнести полное название города.");
                return true;
            }

            string forecast = await WeatherService.ForecastAsync(Http, place, query.Day, timeout.Token);
            if (_closing || requestId != _weatherRequestId) return true;
            _previousAi = null;
            _lastWeatherPlace = place;
            _weatherUntil = DateTimeOffset.UtcNow.AddMinutes(2);
            Speak(forecast);
        }
        catch (Exception ex)
        {
            if (_closing || requestId != _weatherRequestId) return true;
            Log("Ошибка прогноза погоды: " + ex.Message);
            Speak("Не удалось получить погоду. Проверь интернет и попробуй ещё раз.");
        }
        return true;
    }
}
