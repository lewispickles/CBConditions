using System.Globalization;
using System.IO;
using System.Net;
using System.Text.Json;

namespace WidgetMaster.Components.Weather;

public record GeoPlace(string Label, string Place, double Latitude, double Longitude);

public enum Sky { Clear, PartCloud, Cloud, Fog, Drizzle, Rain, Icy, Snow, Storm }

public record WeatherHour(DateTime Time, double Temp, int WetChance, double Rain, int Code, double Wind, double Gust, int Humidity, bool Day)
{
    public Sky Sky => WeatherReport.SkyOf(Code);
}

/// <summary>Weather now plus the hours the card talks about: the rest of today, or the next 6 hours late in the evening.</summary>
public record WeatherReport(
    DateTime Now, double Temp, double FeelsLike, int Humidity, int Code, bool Day,
    double Wind, double Gust, double WindFrom, double High, double Low, List<WeatherHour> Ahead, bool RestOfToday)
{
    public Sky Sky => SkyOf(Code);

    // WMO weather codes
    public static Sky SkyOf(int code) => code switch
    {
        0 or 1 => Sky.Clear,
        2 => Sky.PartCloud,
        45 or 48 => Sky.Fog,
        51 or 53 or 55 => Sky.Drizzle,
        56 or 57 or 66 or 67 => Sky.Icy,
        61 or 63 or 65 or 80 or 81 or 82 => Sky.Rain,
        71 or 73 or 75 or 77 or 85 or 86 => Sky.Snow,
        95 or 96 or 99 => Sky.Storm,
        _ => Sky.Cloud,
    };

    public static string Describe(int code, bool day) => code switch
    {
        0 => day ? "Sunny" : "Clear",
        1 => day ? "Mostly sunny" : "Mostly clear",
        2 => "Partly cloudy",
        3 => "Cloudy",
        45 or 48 => "Fog",
        51 or 53 or 55 => "Drizzle",
        56 or 57 or 66 or 67 => "Freezing rain",
        61 => "Light rain",
        63 => "Rain",
        65 => "Heavy rain",
        71 or 77 => "Light snow",
        73 => "Snow",
        75 => "Heavy snow",
        80 or 81 => "Showers",
        82 => "Heavy showers",
        85 or 86 => "Snow showers",
        95 => "Thunderstorm",
        96 or 99 => "Thunder & hail",
        _ => "Cloudy",
    };
}

/// <summary>
/// Forecast from Open-Meteo (https://open-meteo.com, CC BY 4.0, free for non-commercial use, no key).
/// Postcodes are turned into a location once by postcodes.io.
/// </summary>
public static class WeatherService
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Full postcode or just the first half (LS1). Null if it doesn't exist.</summary>
    public static async Task<GeoPlace?> FindPlaceAsync(string postcode)
    {
        var pc = new string(postcode.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
        if (pc.Length < 2) return null;
        bool full = pc.Length >= 5;
        using var res = await Net.Http.GetAsync($"https://api.postcodes.io/{(full ? "postcodes" : "outcodes")}/{pc}");
        if (res.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest) return null;
        res.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        var r = doc.RootElement.GetProperty("result");
        if (r.GetProperty("latitude").ValueKind != JsonValueKind.Number) return null;   // e.g. Channel Islands
        var district = r.GetProperty("admin_district");
        var place = district.ValueKind == JsonValueKind.Array ? (district.GetArrayLength() > 0 ? district[0].GetString() : null) : district.GetString();
        var label = r.GetProperty(full ? "postcode" : "outcode").GetString()!;
        return new GeoPlace(label, place ?? label, r.GetProperty("latitude").GetDouble(), r.GetProperty("longitude").GetDouble());
    }

    public static async Task<WeatherReport> FetchAsync(double lat, double lon)
    {
        // Dev aid: WIDGETMASTER_WEATHER = a saved response to show instead.
        var file = Environment.GetEnvironmentVariable("WIDGETMASTER_WEATHER");
        // Two decimals is about 1 km: plenty for a forecast, and doesn't give away the address.
        var json = file != null ? await File.ReadAllTextAsync(file) : await Net.Http.GetStringAsync(
            $"https://api.open-meteo.com/v1/forecast?latitude={lat.ToString("0.00", Inv)}&longitude={lon.ToString("0.00", Inv)}" +
            "&current=temperature_2m,apparent_temperature,relative_humidity_2m,weather_code,wind_speed_10m,wind_gusts_10m,wind_direction_10m,is_day" +
            "&hourly=temperature_2m,precipitation_probability,precipitation,weather_code,wind_speed_10m,wind_gusts_10m,relative_humidity_2m,is_day" +
            "&daily=temperature_2m_max,temperature_2m_min&wind_speed_unit=mph&timezone=Europe%2FLondon&forecast_days=2");
        return Parse(json);
    }

    public static WeatherReport Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var c = doc.RootElement.GetProperty("current");
        var h = doc.RootElement.GetProperty("hourly");
        var d = doc.RootElement.GetProperty("daily");
        static double Num(JsonElement e) => e.ValueKind == JsonValueKind.Number ? e.GetDouble() : 0;
        double Cur(string n) => Num(c.GetProperty(n));
        double At(string n, int i) => Num(h.GetProperty(n)[i]);
        static DateTime Time(JsonElement e) => DateTime.Parse(e.GetString()!, Inv);

        var now = Time(c.GetProperty("time"));
        var thisHour = now.Date.AddHours(now.Hour);
        var times = h.GetProperty("time");
        var hours = new List<WeatherHour>();
        for (int i = 0; i < times.GetArrayLength(); i++)
        {
            var t = Time(times[i]);
            if (t < thisHour) continue;
            hours.Add(new WeatherHour(t, At("temperature_2m", i), (int)At("precipitation_probability", i), At("precipitation", i),
                (int)At("weather_code", i), At("wind_speed_10m", i), At("wind_gusts_10m", i), (int)At("relative_humidity_2m", i), At("is_day", i) > 0));
        }
        var today = hours.Where(x => x.Time.Date == now.Date).ToList();
        bool rest = today.Count >= 6;
        return new WeatherReport(now, Cur("temperature_2m"), Cur("apparent_temperature"), (int)Cur("relative_humidity_2m"),
            (int)Cur("weather_code"), Cur("is_day") > 0, Cur("wind_speed_10m"), Cur("wind_gusts_10m"), Cur("wind_direction_10m"),
            Math.Max(Num(d.GetProperty("temperature_2m_max")[0]), Cur("temperature_2m")), Math.Min(Num(d.GetProperty("temperature_2m_min")[0]), Cur("temperature_2m")),
            rest ? today : hours.Take(6).ToList(), rest);
    }

    // ------------------------------------------------------------------ what to say

    public static string Clock12(DateTime t) => t.ToString("htt", Inv).ToLowerInvariant();

    /// <summary>One headline for anything wet: the worst likely kind, its peak chance and when.</summary>
    public static (string Kind, int Chance, DateTime When) Wet(WeatherReport r)
    {
        var peak = r.Ahead.MaxBy(h => h.WetChance)!;
        var likely = r.Ahead.Where(h => h.WetChance >= 20).Select(h => h.Sky).Append(r.Sky).ToList();
        var kind = likely.Contains(Sky.Storm) ? "STORM" : likely.Contains(Sky.Snow) ? "SNOW" : likely.Contains(Sky.Icy) ? "ICE" : "RAIN";
        // The chance is for anything falling, so don't let a day of mostly rain claim "STORM 95%".
        if (kind != "RAIN" && likely.Any(s => s is Sky.Rain or Sky.Drizzle)) kind = "RAIN/" + kind;
        return (kind, peak.WetChance, peak.Time);
    }

    /// <summary>Bad weather worth a warning strip, worst first. Empty on an ordinary day.</summary>
    public static List<string> Warnings(WeatherReport r)
    {
        var list = new List<string>();
        void Add(Func<WeatherHour, bool> match, bool now, string what)
        {
            var first = r.Ahead.FirstOrDefault(match);
            if (now) list.Add($"{what} now");
            else if (first != null) list.Add($"{what} {(first.Time <= r.Now ? "this hour" : "from " + Clock12(first.Time))}");
        }
        Add(h => h.Sky == Sky.Storm && h.WetChance >= 20, r.Sky == Sky.Storm, "Thunderstorms");
        Add(h => h.Sky == Sky.Snow && h.WetChance >= 30, r.Sky == Sky.Snow, "Snow");
        Add(h => h.Sky == Sky.Icy && h.WetChance >= 30, r.Sky == Sky.Icy, "Freezing rain");
        var gust = r.Ahead.MaxBy(h => h.Gust)!;
        double top = Math.Max(gust.Gust, r.Gust);
        if (top >= 40) list.Add($"{(top >= 60 ? "Dangerous" : "Strong")} gusts up to {top:0} mph{(r.Gust >= gust.Gust ? " now" : $" around {Clock12(gust.Time)}")}");
        Add(h => (h.Code is 65 or 82 || h.Rain >= 4) && h.WetChance >= 30, r.Code is 65 or 82, "Heavy rain");
        Add(h => h.Sky == Sky.Fog, r.Sky == Sky.Fog, "Fog");
        return list;
    }

    public static string Compass(double degrees) =>
        new[] { "N", "NE", "E", "SE", "S", "SW", "W", "NW" }[(int)Math.Round(((degrees % 360) + 360) % 360 / 45) % 8];
}
