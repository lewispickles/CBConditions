using System.Globalization;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Xml.Linq;

namespace CBConditions;

public record Ionosonde(
    string Code, string Name, double Lat, double Lon, DateTime TimeUtc,
    double? MufD, double? FoF2, double? FoEs, double Confidence, double DistanceKm);

/// <summary>Everything we know about current conditions, gathered from several public feeds.</summary>
public class Snapshot
{
    public DateTime FetchedUtc { get; set; }

    // hamqsl.com (N0NBH)
    public double? Sfi { get; set; }
    public double? SfiNoaa { get; set; }      // backup: NOAA 10.7 cm flux
    public double? AIndex { get; set; }
    public double? HamqslK { get; set; }
    public double? Sunspots { get; set; }
    public double? SolarWind { get; set; }
    public string? Noise { get; set; }
    public string? Band10Day { get; set; }
    public string? Band10Night { get; set; }
    public bool EsOpenEurope { get; set; }
    public string? EsDetail { get; set; }

    // NOAA SWPC
    public double? Kp { get; set; }
    public double? XRayFlux { get; set; }       // W/m², current 0.1-0.8 nm
    public double? XRayPeak1h { get; set; }     // max over last hour

    // KC2G / GIRO ionosondes
    public List<Ionosonde> Stations { get; set; } = new();

    public int SourcesOk { get; set; }
    public int SourcesTried { get; set; }
    public bool AnyData => SourcesOk > 0;
    public bool AllOk => SourcesOk == SourcesTried;

    // Which feeds succeeded on this fetch (failed ones get carried over from the previous snapshot).
    public bool HamqslOk, KpOk, XRayOk, IonoOk, SfiNoaaOk;

    // When each slow feed was last fetched successfully (UTC), for throttling.
    public DateTime HamqslAt, IonoAt, SfiNoaaAt;

    public double? KpBest => Kp ?? HamqslK;
    public double? SfiBest => Sfi ?? SfiNoaa;

    /// <summary>hamqsl's noise figure, or the same K-index based estimate if hamqsl is unavailable.</summary>
    public string? NoiseBest
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Noise)) return Noise;
            if (KpBest is not double k) return null;
            return k switch
            {
                < 2 => "S0-S1",
                < 3 => "S1-S2",
                < 4 => "S2-S3",
                < 5 => "S3-S4",
                < 6 => "S4-S6",
                < 7 => "S6-S9",
                _ => "S9+",
            };
        }
    }
}

public static class DataService
{
    static readonly string Version =
        Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";

    public static readonly HttpClient Http = CreateClient();

    static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"CBConditions/{Version} (+https://github.com/lewispickles/CBConditions)");
        return http;
    }

    // These feeds change slowly; polling them every 30 s would just load small free services.
    static readonly TimeSpan HamqslEvery = TimeSpan.FromMinutes(15);
    static readonly TimeSpan IonoEvery = TimeSpan.FromMinutes(2);
    static readonly TimeSpan SfiEvery = TimeSpan.FromMinutes(15);

    public static async Task<Snapshot> FetchAsync(Settings settings, Snapshot? previous = null, bool force = false)
    {
        var now = DateTime.UtcNow;
        var snap = new Snapshot { FetchedUtc = now };
        bool Due(bool prevOk, DateTime prevAt, TimeSpan every) =>
            force || previous == null || !prevOk || now - prevAt >= every;

        bool hamqslDue = Due(previous?.HamqslOk ?? false, previous?.HamqslAt ?? default, HamqslEvery);
        bool ionoDue = Due(previous?.IonoOk ?? false, previous?.IonoAt ?? default, IonoEvery);
        bool sfiDue = Due(previous?.SfiNoaaOk ?? false, previous?.SfiNoaaAt ?? default, SfiEvery);

        var hamqsl = hamqslDue ? Run(snap, () => FetchHamQsl(snap)) : Task.FromResult(false);
        var kp = Run(snap, () => FetchKp(snap));
        var xray = Run(snap, () => FetchXRay(snap));
        var iono = ionoDue ? Run(snap, () => FetchIonosondes(snap, settings)) : Task.FromResult(false);
        var sfi = sfiDue ? Run(snap, () => FetchNoaaSfi(snap)) : Task.FromResult(false);
        await Task.WhenAll(hamqsl, kp, xray, iono, sfi);

        snap.HamqslOk = hamqsl.Result;
        snap.KpOk = kp.Result;
        snap.XRayOk = xray.Result;
        snap.IonoOk = iono.Result;
        snap.SfiNoaaOk = sfi.Result;
        if (snap.HamqslOk) snap.HamqslAt = now;
        if (snap.IonoOk) snap.IonoAt = now;
        if (snap.SfiNoaaOk) snap.SfiNoaaAt = now;

        // A feed that hiccups keeps its last good values instead of going blank.
        if (previous != null)
        {
            if (!snap.HamqslOk && previous.HamqslOk)
            {
                snap.Sfi = previous.Sfi; snap.AIndex = previous.AIndex; snap.HamqslK = previous.HamqslK;
                snap.Sunspots = previous.Sunspots; snap.SolarWind = previous.SolarWind; snap.Noise = previous.Noise;
                snap.Band10Day = previous.Band10Day; snap.Band10Night = previous.Band10Night;
                snap.EsOpenEurope = previous.EsOpenEurope; snap.EsDetail = previous.EsDetail;
                snap.HamqslOk = true; snap.HamqslAt = previous.HamqslAt;
            }
            if (!snap.KpOk && previous.KpOk) { snap.Kp = previous.Kp; snap.KpOk = true; }
            if (!snap.XRayOk && previous.XRayOk)
            {
                snap.XRayFlux = previous.XRayFlux; snap.XRayPeak1h = previous.XRayPeak1h; snap.XRayOk = true;
            }
            if (!snap.IonoOk && previous.IonoOk)
            {
                snap.Stations = previous.Stations; snap.IonoOk = true; snap.IonoAt = previous.IonoAt;
            }
            if (!snap.SfiNoaaOk && previous.SfiNoaaOk)
            {
                snap.SfiNoaa = previous.SfiNoaa; snap.SfiNoaaOk = true; snap.SfiNoaaAt = previous.SfiNoaaAt;
            }
        }

        // Feeds skipped by throttling count as fine; only real failures trigger a quick retry.
        snap.SourcesOk += (hamqslDue ? 0 : 1) + (ionoDue ? 0 : 1) + (sfiDue ? 0 : 1);
        snap.SourcesTried += (hamqslDue ? 0 : 1) + (ionoDue ? 0 : 1) + (sfiDue ? 0 : 1);
        return snap;
    }

    /// <summary>Runs one feed, retrying once after a short pause. Returns whether it succeeded.</summary>
    static async Task<bool> Run(Snapshot snap, Func<Task> work)
    {
        lock (snap) snap.SourcesTried++;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                await work();
                lock (snap) snap.SourcesOk++;
                return true;
            }
            catch
            {
                if (attempt == 0) await Task.Delay(3000);
            }
        }
        return false;   // one feed down shouldn't break the others
    }

    // ---------- NOAA 10.7 cm solar flux (backup for hamqsl) ----------
    static async Task FetchNoaaSfi(Snapshot snap)
    {
        using var doc = JsonDocument.Parse(
            await Http.GetStringAsync("https://services.swpc.noaa.gov/json/f107_cm_flux.json"));
        var latest = doc.RootElement.EnumerateArray()
            .Select(e => (t: e.TryGetProperty("time_tag", out var tt) ? Utc(tt.GetString()) : null, f: Num(e, "flux")))
            .Where(x => x.t.HasValue && x.f is > 0)
            .OrderByDescending(x => x.t)
            .FirstOrDefault();
        if (latest.f is null) throw new FormatException("no flux values");
        snap.SfiNoaa = latest.f;
    }

    static double? Num(string? s) =>
        double.TryParse(s?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

    static double? Num(JsonElement e, string prop)
    {
        if (!e.TryGetProperty(prop, out var p)) return null;
        return p.ValueKind switch
        {
            JsonValueKind.Number => p.GetDouble(),
            JsonValueKind.String => Num(p.GetString()),
            _ => null,
        };
    }

    static DateTime? Utc(string? s) =>
        DateTime.TryParse(s, CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d) ? d : null;

    // ---------- hamqsl.com solar XML ----------
    static async Task FetchHamQsl(Snapshot snap)
    {
        var xml = (await Http.GetStringAsync("https://www.hamqsl.com/solarxml.php")).Trim();
        var sd = XDocument.Parse(xml).Root?.Element("solardata") ?? throw new FormatException();
        string? V(string n) => sd.Element(n)?.Value.Trim();

        snap.Sfi = Num(V("solarflux"));
        snap.AIndex = Num(V("aindex"));
        snap.HamqslK = Num(V("kindex"));
        snap.Sunspots = Num(V("sunspots"));
        snap.SolarWind = Num(V("solarwind"));
        snap.Noise = V("signalnoise");

        foreach (var b in sd.Element("calculatedconditions")?.Elements("band") ?? Enumerable.Empty<XElement>())
        {
            if ((string?)b.Attribute("name") != "12m-10m") continue;
            if ((string?)b.Attribute("time") == "day") snap.Band10Day = b.Value.Trim();
            else snap.Band10Night = b.Value.Trim();
        }

        foreach (var p in sd.Element("calculatedvhfconditions")?.Elements("phenomenon") ?? Enumerable.Empty<XElement>())
        {
            if ((string?)p.Attribute("name") != "E-Skip") continue;
            var loc = (string?)p.Attribute("location") ?? "";
            if (!loc.StartsWith("europe")) continue;
            var val = p.Value.Trim();
            if (!val.Contains("Closed", StringComparison.OrdinalIgnoreCase))
            {
                snap.EsOpenEurope = true;
                var band = loc switch { "europe_6m" => "6m", "europe_4m" => "4m", _ => "2m" };
                snap.EsDetail ??= $"Es reported on {band} in Europe";
            }
        }
    }

    // ---------- NOAA Kp (1-minute estimated) ----------
    static async Task FetchKp(Snapshot snap)
    {
        using var doc = JsonDocument.Parse(
            await Http.GetStringAsync("https://services.swpc.noaa.gov/json/planetary_k_index_1m.json"));
        // The newest 1-minute values are provisional and can spike wildly (seen: 2,2,3,9),
        // so use the median of the last 30 minutes.
        var recent = doc.RootElement.EnumerateArray()
            .Select(e => Num(e, "estimated_kp") ?? Num(e, "kp_index"))
            .Where(k => k.HasValue)
            .Select(k => k!.Value)
            .TakeLast(30)
            .OrderBy(k => k)
            .ToList();
        if (recent.Count > 0) snap.Kp = recent[recent.Count / 2];
    }

    // ---------- NOAA GOES X-ray flux ----------
    static async Task FetchXRay(Snapshot snap)
    {
        using var doc = JsonDocument.Parse(
            await Http.GetStringAsync("https://services.swpc.noaa.gov/json/goes/primary/xrays-6-hour.json"));
        var longBand = doc.RootElement.EnumerateArray()
            .Where(e => e.TryGetProperty("energy", out var en) && en.GetString() == "0.1-0.8nm")
            .Select(e => (t: Utc(e.GetProperty("time_tag").GetString()), f: Num(e, "flux")))
            .Where(x => x.t.HasValue && x.f.HasValue && x.f > 0)
            .OrderBy(x => x.t)
            .ToList();
        if (longBand.Count == 0) return;
        snap.XRayFlux = longBand[^1].f;
        var cutoff = longBand[^1].t!.Value.AddHours(-1);
        snap.XRayPeak1h = longBand.Where(x => x.t >= cutoff).Max(x => x.f);
    }

    // ---------- KC2G ionosonde network (GIRO data) ----------
    static async Task FetchIonosondes(Snapshot snap, Settings settings)
    {
        using var doc = JsonDocument.Parse(await Http.GetStringAsync("https://prop.kc2g.com/api/stations.json"));
        var list = new List<Ionosonde>();
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            if (!e.TryGetProperty("station", out var st)) continue;
            var lat = Num(st, "latitude");
            var lon = Num(st, "longitude");
            var time = e.TryGetProperty("time", out var t) ? Utc(t.GetString()) : null;
            if (lat is null || lon is null || time is null) continue;
            var lonN = lon > 180 ? lon.Value - 360 : lon.Value;
            var dist = Geo.DistanceKm(settings.Latitude, settings.Longitude, lat.Value, lonN);
            if (dist > 2500) continue;

            list.Add(new Ionosonde(
                st.TryGetProperty("code", out var c) ? c.GetString() ?? "" : "",
                st.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
                lat.Value, lonN, time.Value,
                Num(e, "mufd"), Num(e, "fof2"), Num(e, "foes"),
                Num(e, "cs") ?? -1, dist));
        }
        snap.Stations = list;
    }
}

public static class Geo
{
    public static double Rad(double d) => d * Math.PI / 180;
    public static double Deg(double r) => r * 180 / Math.PI;

    public static double DistanceKm(double lat1, double lon1, double lat2, double lon2)
    {
        var dLat = Rad(lat2 - lat1);
        var dLon = Rad(lon2 - lon1);
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                Math.Cos(Rad(lat1)) * Math.Cos(Rad(lat2)) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 6371 * 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
    }

    /// <summary>Solar elevation angle in degrees (accurate to ~0.5°, plenty for daylight decisions).</summary>
    public static double SolarElevation(DateTime utc, double lat, double lon)
    {
        double d = (utc - new DateTime(2000, 1, 1, 12, 0, 0, DateTimeKind.Utc)).TotalDays;
        double g = Rad((357.529 + 0.98560028 * d) % 360);
        double q = (280.459 + 0.98564736 * d) % 360;
        double l = Rad(q + 1.915 * Math.Sin(g) + 0.020 * Math.Sin(2 * g));
        double e = Rad(23.439 - 0.00000036 * d);
        double ra = Math.Atan2(Math.Cos(e) * Math.Sin(l), Math.Cos(l));
        double dec = Math.Asin(Math.Sin(e) * Math.Sin(l));
        double gmst = (18.697374558 + 24.06570982441908 * d) % 24;
        double ha = Rad(gmst * 15 + lon) - ra;
        return Deg(Math.Asin(Math.Sin(Rad(lat)) * Math.Sin(dec) + Math.Cos(Rad(lat)) * Math.Cos(dec) * Math.Cos(ha)));
    }

    /// <summary>Next time (UTC) after <paramref name="fromUtc"/> the sun crosses the horizon going up or down.</summary>
    public static DateTime? NextCrossing(DateTime fromUtc, double lat, double lon, bool rising)
    {
        const double horizon = -0.833;
        double prev = SolarElevation(fromUtc, lat, lon);
        for (int m = 2; m <= 36 * 60; m += 2)
        {
            var t = fromUtc.AddMinutes(m);
            double cur = SolarElevation(t, lat, lon);
            if (rising && prev < horizon && cur >= horizon) return t;
            if (!rising && prev >= horizon && cur < horizon) return t;
            prev = cur;
        }
        return null;
    }
}
