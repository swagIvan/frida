using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FridayAssistant;

internal sealed record WeatherPlace(string Name, double Latitude, double Longitude, string? Region = null);
internal readonly record struct WeatherQuery(string? City, int Day);

internal static partial class WeatherService
{
    public static readonly WeatherPlace DefaultPlace = new("Иваново", 57.0000, 40.9739);

    private static readonly Dictionary<string, WeatherPlace> LocalCities = new(StringComparer.OrdinalIgnoreCase)
    {
        ["иваново"] = DefaultPlace,
        ["москва"] = new("Москва", 55.7522, 37.6156),
        ["санкт-петербург"] = new("Санкт-Петербург", 59.9386, 30.3141),
    };

    private static readonly Dictionary<string, string> NameForms = new(StringComparer.OrdinalIgnoreCase)
    {
        ["москве"] = "москва", ["москвы"] = "москва", ["москву"] = "москва",
        ["иванове"] = "иваново", ["иванова"] = "иваново",
        ["питер"] = "санкт-петербург", ["питере"] = "санкт-петербург", ["питера"] = "санкт-петербург",
        ["петербург"] = "санкт-петербург", ["петербурге"] = "санкт-петербург", ["петербурга"] = "санкт-петербург",
        ["санкт петербург"] = "санкт-петербург", ["санкт петербурге"] = "санкт-петербург", ["санкт петербурга"] = "санкт-петербург",
        ["казани"] = "казань", ["самаре"] = "самара", ["самары"] = "самара",
        ["калуге"] = "калуга", ["екатеринбурге"] = "екатеринбург",
        ["нижнем новгороде"] = "нижний новгород", ["нижнего новгорода"] = "нижний новгород",
        ["великом новгороде"] = "великий новгород", ["ростове на дону"] = "ростов-на-дону",
        ["ростова на дону"] = "ростов-на-дону", ["ростов на дону"] = "ростов-на-дону",
        ["новосибирске"] = "новосибирск", ["владивостоке"] = "владивосток", ["краснодаре"] = "краснодар",
        ["воронеже"] = "воронеж", ["перми"] = "пермь", ["уфе"] = "уфа", ["уфы"] = "уфа",
        ["астрахани"] = "астрахань", ["твери"] = "тверь", ["рязани"] = "рязань", ["туле"] = "тула",
        ["тюмени"] = "тюмень", ["торжке"] = "торжок", ["париже"] = "париж", ["лондоне"] = "лондон",
        ["берлине"] = "берлин", ["нью йорке"] = "нью-йорк", ["нью йорк"] = "нью-йорк",
        ["дубае"] = "дубай", ["дубая"] = "дубай", ["стамбуле"] = "стамбул", ["минске"] = "минск",
        ["киеве"] = "киев", ["алматы"] = "алматы", ["ереване"] = "ереван", ["тбилиси"] = "тбилиси",
    };

    [GeneratedRegex(@"^(?:(?:а|скажи|расскажи|узнай|проверь|покажи|открой|какая|какую|какой|будет|сейчас|мне) )*(?:погод[аыуе]|прогноз(?: погоды)?|температур[ау])(?: (?<tail>.+))?$")]
    private static partial Regex RequestPattern();

    [GeneratedRegex(@"^(?:в|во|для) (?:(?:городе|города|город|г) )?(?<city>[\p{L}\p{N}][\p{L}\p{N} ]{1,69})$")]
    private static partial Regex CityPattern();

    [GeneratedRegex(@"\b(?:(?:на|к) )?(?<day>послезавтра|завтра|сегодня|сейчас)\b")]
    private static partial Regex DayPattern();

    [GeneratedRegex(@"(?<!\p{L})(?:будет|пожалуйста)(?!\p{L})")]
    private static partial Regex Fillers();

    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex Separators();

    public static bool TryParse(string command, bool allowFollowup, out WeatherQuery query)
    {
        query = default;
        string normalized = Fold(command);
        Match request = RequestPattern().Match(normalized);
        string tail;
        if (request.Success) tail = request.Groups["tail"].Value;
        else
        {
            if (!allowFollowup) return false;
            tail = normalized.StartsWith("а ", StringComparison.Ordinal) ? normalized[2..] : normalized;
            if (!DayPattern().IsMatch(tail) && !CityPattern().IsMatch(tail)) return false;
        }

        int day = DayPattern().Match(tail).Groups["day"].Value switch
        {
            "завтра" => 1,
            "послезавтра" => 2,
            _ => 0,
        };
        tail = Fold(Fillers().Replace(DayPattern().Replace(tail, " "), " "));
        if (tail is "" or "на улице")
        {
            query = new WeatherQuery(null, day);
            return true;
        }

        Match city = CityPattern().Match(tail);
        if (!city.Success) return false;
        query = new WeatherQuery(city.Groups["city"].Value, day);
        return true;
    }

    internal static WeatherPlace SelectContext(WeatherPlace? previous, bool followup) =>
        followup && previous is not null ? previous : DefaultPlace;

    internal static string NormalizeCity(string city)
    {
        string key = Fold(city);
        return NameForms.GetValueOrDefault(key, key);
    }

    public static async Task<WeatherPlace?> ResolveAsync(HttpClient http, string city, CancellationToken cancellation)
    {
        string key = NormalizeCity(city);
        if (LocalCities.TryGetValue(key, out WeatherPlace? place)) return place;

        foreach (string query in LocationQueries(key))
        {
            string language = query.All(char.IsAscii) ? "en" : "ru";
            string url = $"https://geocoding-api.open-meteo.com/v1/search?count=10&language={language}&name=" + Uri.EscapeDataString(query);
            using var response = JsonDocument.Parse(await http.GetStringAsync(url, cancellation).ConfigureAwait(false));
            if (!response.RootElement.TryGetProperty("results", out JsonElement results)) continue;

            WeatherPlace? best = null;
            long bestScore = -1;
            foreach (var row in results.EnumerateArray())
            {
                string? name = ReadString(row, "name");
                if (name is null || !row.TryGetProperty("latitude", out JsonElement latitude) ||
                    !row.TryGetProperty("longitude", out JsonElement longitude)) continue;
                string? kind = ReadString(row, "feature_code");
                if (kind is not null && !kind.StartsWith("PPL", StringComparison.Ordinal)) continue;
                // The API uses prefix matching. Require a full name match rather than read the weather of a similar town.
                if (NormalizeCity(name) != NormalizeCity(query)) continue;

                long population = row.TryGetProperty("population", out JsonElement value) && value.TryGetInt64(out long size) ? size : 0;
                long score = population + (kind == "PPLC" ? 1_000_000L : 0L);
                if (score <= bestScore) continue;
                string? region = ReadString(row, "country");
                best = new WeatherPlace(name, latitude.GetDouble(), longitude.GetDouble(), region);
                bestScore = score;
            }
            if (best is not null) return best;
        }
        return null;
    }

    private static IEnumerable<string> LocationQueries(string key)
    {
        if (key.Length >= 2) yield return key;
        if (key.Length < 4) yield break;
        string stem = key[..^1];
        switch (key[^1])
        {
            case 'е': yield return stem; yield return stem + "а"; yield return stem + "ь"; break;
            case 'и': yield return stem + "ь"; yield return stem + "я"; yield return stem + "а"; break;
            case 'у': yield return stem + "а"; yield return stem; break;
            case 'ю': yield return stem + "ь"; yield return stem + "я"; break;
            case 'ы': yield return stem + "а"; break;
            case 'я': yield return stem + "ь"; yield return stem + "й"; break;
        }
    }

    public static async Task<string> ForecastAsync(HttpClient http, WeatherPlace place, int day, CancellationToken cancellation)
    {
        string coordinates = FormattableString.Invariant($"latitude={place.Latitude}&longitude={place.Longitude}");
        const string endpoint = "https://api.open-meteo.com/v1/forecast?";
        string product = day == 0
            ? "&current=temperature_2m,apparent_temperature,weather_code,wind_speed_10m"
            : "&daily=weather_code,temperature_2m_min,temperature_2m_max&forecast_days=3";
        using var response = JsonDocument.Parse(await http.GetStringAsync(endpoint + coordinates + "&timezone=auto" + product,
            cancellation).ConfigureAwait(false));

        string location = place.Region is { Length: > 0 } region ? $"{place.Name}, {region}" : place.Name;
        if (day == 0)
        {
            var current = response.RootElement.GetProperty("current");
            string weather = Describe(current.GetProperty("weather_code").GetInt32());
            double temperature = current.GetProperty("temperature_2m").GetDouble();
            double feelsLike = current.GetProperty("apparent_temperature").GetDouble();
            double wind = current.GetProperty("wind_speed_10m").GetDouble();
            return $"{location}. Сейчас {weather}, {Degrees(temperature)}. Ощущается как {Degrees(feelsLike)}. Ветер {Math.Round(wind)} километров в час.";
        }

        var daily = response.RootElement.GetProperty("daily");
        string forecast = Describe(daily.GetProperty("weather_code")[day].GetInt32());
        double minimum = daily.GetProperty("temperature_2m_min")[day].GetDouble();
        double maximum = daily.GetProperty("temperature_2m_max")[day].GetDouble();
        return $"{location}. {(day == 1 ? "Завтра" : "Послезавтра")} {forecast}. Минимум {Degrees(minimum)}, максимум {Degrees(maximum)}.";
    }

    private static string? ReadString(JsonElement row, string property) =>
        row.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string Fold(string text) => Separators().Replace(text.ToLowerInvariant().Replace('ё', 'е'), " ").Trim();

    private static string Degrees(double temperature)
    {
        int rounded = (int)Math.Round(temperature);
        int positive = Math.Abs(rounded);
        string unit = positive % 100 is >= 11 and <= 14 ? "градусов" : (positive % 10) switch
        {
            1 => "градус",
            2 or 3 or 4 => "градуса",
            _ => "градусов",
        };
        return (rounded < 0 ? "минус " : "") + positive.ToString(CultureInfo.InvariantCulture) + " " + unit;
    }

    private static string Describe(int code) => code switch
    {
        0 => "ясно", 1 => "преимущественно ясно", 2 => "переменная облачность", 3 => "пасмурно",
        45 or 48 => "туман", 51 or 53 or 55 => "морось", 56 or 57 => "ледяная морось",
        61 or 63 or 65 => "дождь", 66 or 67 => "ледяной дождь", 71 or 73 or 75 => "снег",
        77 => "снежные зёрна", 80 or 81 or 82 => "ливень", 85 or 86 => "снегопад",
        95 => "гроза", 96 or 99 => "гроза с градом", _ => "без данных об облачности",
    };
}
