namespace WidgetMaster.Components.CbConditions;

public enum Level { Closed, Poor, Fair, Good, Excellent }

public record ModeStatus(string Name, string Sub, Level Level, string Pill, string Note);

public class Assessment
{
    public int Score { get; init; }
    public Level Level { get; init; }
    public string Headline { get; init; } = "";
    public string Detail { get; init; } = "";

    public double? F2Muf { get; init; }
    public bool F2Estimated { get; init; }
    public string F2Source { get; init; } = "";
    public double? EsMuf { get; init; }
    public string EsSource { get; init; } = "";

    public List<ModeStatus> Modes { get; init; } = new();
    public string Tip { get; init; } = "";
    public string GoodFor { get; init; } = "";
}

/// <summary>
/// Simple, explainable model for 11m (27 MHz) skip from the UK/Europe.
///
/// F2 skip:  needs the F2 maximum usable frequency for a ~3000 km hop (MUF(3000)) to reach ~27 MHz.
///           We take MUF(3000) from the nearest fresh ionosondes, falling back to an estimate from
///           solar flux + sun elevation when none are reporting.
/// Sporadic-E: patchy E-layer clouds; MUF for a ~2000 km hop is roughly 5 × foEs.
/// Penalties: geomagnetic storms (Kp) weaken F2; big X-ray flares black out the daylit side.
/// </summary>
public static class Propagation
{
    public const double CbMHz = 27.185;   // middle of the CEPT band (ch 19 EU = 27.185)

    public static Level ToLevel(int score) => score switch
    {
        >= 80 => Level.Excellent,
        >= 60 => Level.Good,
        >= 40 => Level.Fair,
        >= 20 => Level.Poor,
        _ => Level.Closed,
    };

    static double Lerp(double x, params (double x, double y)[] pts)
    {
        if (x <= pts[0].x) return pts[0].y;
        for (int i = 1; i < pts.Length; i++)
        {
            if (x <= pts[i].x)
            {
                var (x0, y0) = pts[i - 1];
                var (x1, y1) = pts[i];
                return y0 + (y1 - y0) * (x - x0) / (x1 - x0);
            }
        }
        return pts[^1].y;
    }

    static string Short(string name) => name.Split(',')[0].Trim();

    static string Ago(DateTime utc, DateTime now)
    {
        var mins = (int)Math.Max(0, (now - utc).TotalMinutes);
        return mins < 60 ? $"{mins} min ago" : $"{mins / 60}h {mins % 60:00}m ago";
    }

    public static Assessment Assess(Snapshot s, Settings cfg, DateTime nowUtc)
    {
        double elev = Geo.SolarElevation(nowUtc, cfg.Latitude, cfg.Longitude);
        bool daylight = elev > -0.833;

        // ---------------- F2 MUF ----------------
        double? f2 = null;
        bool estimated = false;
        string f2Source = "";

        var fresh = s.Stations
            .Where(st => st.MufD is > 0
                         && (nowUtc - st.TimeUtc).TotalMinutes <= 90
                         && st.DistanceKm <= 1800
                         && (st.Confidence < 0 || st.Confidence >= 40))
            .OrderBy(st => st.DistanceKm)
            .Take(4)
            .ToList();

        if (fresh.Count > 0)
        {
            double wSum = 0, mSum = 0;
            foreach (var st in fresh)
            {
                double w = 1.0 / (st.DistanceKm + 300) * (st.Confidence < 0 ? 0.6 : st.Confidence / 100.0);
                wSum += w;
                mSum += w * st.MufD!.Value;
            }
            f2 = mSum / wSum;
            var nearest = fresh[0];
            f2Source = $"{Short(nearest.Name)} · {Ago(nearest.TimeUtc, nowUtc)}" +
                       (fresh.Count > 1 ? $" · +{fresh.Count - 1} more" : "");
        }
        else if (s.SfiBest is double sfi)
        {
            // Rough mid-latitude estimate when no ionosonde is reporting.
            double noon = 12 + 0.14 * sfi;
            double dayFactor = Math.Clamp((elev + 6) / 25.0, 0, 1);
            f2 = noon * (0.45 + 0.55 * dayFactor);
            estimated = true;
            f2Source = "estimated from solar flux (no ionosonde reporting)";
        }

        double f2Score = f2 is double m
            ? Lerp(m, (18, 0), (22, 12), (25, 38), (27, 58), (29, 72), (32, 88), (35, 100))
            : 0;

        // ---------------- Sporadic-E ----------------
        double? esMuf = null;
        string esSource = "";
        var esStations = s.Stations
            .Where(st => st.FoEs is > 0
                         && (nowUtc - st.TimeUtc).TotalMinutes <= 60
                         && st.DistanceKm <= 1800)
            .OrderByDescending(st => st.FoEs)
            .ToList();
        if (esStations.Count > 0)
        {
            var top = esStations[0];
            esMuf = top.FoEs!.Value * 5.0;
            esSource = $"{Short(top.Name)} foEs {top.FoEs:0.0} MHz";
        }

        double esScore = esMuf is double e
            ? Lerp(e, (15, 0), (20, 15), (25, 45), (27, 62), (30, 80), (34, 95))
            : 0;
        if (s.EsOpenEurope)
        {
            esScore = Math.Max(esScore, 90);
            esSource = s.EsDetail ?? "Es reported in Europe";
        }

        // ---------------- Penalties ----------------
        double kp = s.KpBest ?? 0;
        double geoPenalty = kp >= 7 ? 45 : kp >= 6 ? 30 : kp >= 5 ? 15 : kp >= 4 ? 5 : 0;

        double xr = s.XRayPeak1h ?? s.XRayFlux ?? 0;
        double flarePenalty = !daylight ? 0 : xr >= 1e-4 ? 45 : xr >= 5e-5 ? 25 : xr >= 1e-5 ? 10 : 0;

        bool esDominant = esScore > f2Score - geoPenalty;
        double raw = Math.Max(f2Score - geoPenalty, esScore) - flarePenalty;
        int score = (int)Math.Round(Math.Clamp(raw, 0, 100));
        var level = ToLevel(score);

        // ---------------- Wording ----------------
        string headline = level switch
        {
            Level.Excellent => "Skip is wide open",
            Level.Good => "Skip is open",
            Level.Fair => "Marginal skip — try SSB",
            Level.Poor => "Weak, mostly closed",
            _ => "Band closed — locals only",
        };

        string detail;
        if (level <= Level.Poor)
        {
            detail = f2 is double mm
                ? $"F2 MUF {mm:0.0} MHz is below 27 MHz, so signals pass through the ionosphere instead of coming back down."
                : "No skip expected. Ground-wave (local) contacts are unaffected.";
        }
        else if (esDominant)
        {
            detail = "Sporadic-E: short skip ~800–2000 km. Think France, Spain, Italy, Germany, Scandinavia.";
        }
        else
        {
            detail = f2 >= 32
                ? "F2: long skip 3000 km+. Europe, Med, Middle East; afternoons can reach the Americas."
                : "F2: skip ~2500–4000 km. Southern & Eastern Europe, Med, North Africa.";
        }

        if (geoPenalty >= 15) detail += $" Geomagnetic storm (Kp {kp:0}) is weakening signals.";
        if (flarePenalty >= 10) detail += " A solar flare is causing fades on the daylit side.";

        // ---------------- Modes ----------------
        int ssbScore = Math.Min(100, score + 8);   // SSB has ~10 dB advantage: weak openings show on SSB first
        int fmScore = Math.Max(0, score - 5);
        var ssbLevel = ToLevel(ssbScore);
        var fmLevel = ToLevel(fmScore);

        var modes = new List<ModeStatus>
        {
            new("SSB", "USB / LSB", ssbLevel, PillDx(ssbLevel),
                ssbLevel switch
                {
                    >= Level.Good => "Great time for DX. Call CQ on 27.555 USB.",
                    Level.Fair => "Listen on 27.555 USB; weak openings show here first.",
                    Level.Poor => "Occasional weak DX. Local SSB on ch 36–40 is fine.",
                    _ => "No DX. Local SSB nets on ch 36–40 work as normal.",
                }),
            new("EU CEPT", "FM / AM · 40 ch", fmLevel, PillDx(fmLevel),
                fmLevel >= Level.Fair
                    ? "Skip coming in. Ch 19 & AM will be busy with European stations."
                    : "Quiet; good for local chat on ch 19 and friends."),
            new("UK FM", "27/81 · 40 ch", Level.Good, score >= 40 ? "BEST LOCAL" : "LOCAL",
                score >= 40
                    ? "Little used abroad, so it's the clearest band for locals while skip is in."
                    : "Ideal for local ground-wave chat."),
        };

        string goodFor = level switch
        {
            >= Level.Good => "Good time for: DX on SSB & FM/AM · local chat on UK FM",
            Level.Fair => "Good time for: SSB DX (listen first) · local chat",
            _ => "Good time for: local chat on any band · DX unlikely",
        };

        return new Assessment
        {
            Score = score,
            Level = level,
            Headline = headline,
            Detail = detail,
            F2Muf = f2,
            F2Estimated = estimated,
            F2Source = f2Source,
            EsMuf = esMuf,
            EsSource = esSource,
            Modes = modes,
            Tip = BuildTip(s, cfg, nowUtc, daylight, level, kp),
            GoodFor = goodFor,
        };
    }

    static string PillDx(Level l) => l switch
    {
        Level.Excellent => "DX EXCELLENT",
        Level.Good => "DX GOOD",
        Level.Fair => "DX FAIR",
        Level.Poor => "DX POOR",
        _ => "LOCAL ONLY",
    };

    static string BuildTip(Snapshot s, Settings cfg, DateTime nowUtc, bool daylight, Level level, double kp)
    {
        var local = nowUtc.ToLocalTime();
        int month = local.Month;
        string T(DateTime? utc) => utc?.ToLocalTime().ToString("HH:mm") ?? "?";

        if (kp >= 6)
            return $"Geomagnetic storm (Kp {kp:0}). F2 skip suffers, but listen for raspy aurora signals from the north.";

        if (s.EsOpenEurope)
            return "Sporadic-E is being reported in Europe right now. Openings can be loud but short-lived, so get on the air!";

        if (month is >= 5 and <= 8)
            return "Sporadic-E season (May–Aug): openings can pop up suddenly, often mid-morning and early evening.";

        if (!daylight)
        {
            var sunrise = Geo.NextCrossing(nowUtc, cfg.Latitude, cfg.Longitude, rising: true);
            return $"F2 skip needs daylight. Sunrise is {T(sunrise)}; check again from late morning.";
        }

        var sunset = Geo.NextCrossing(nowUtc, cfg.Latitude, cfg.Longitude, rising: false);
        if (month is >= 11 or <= 2)
            return level >= Level.Fair
                ? $"Winter F2 peaks around midday and fades towards sunset ({T(sunset)}). Make the most of it."
                : $"Winter F2 is best around midday. Sunset {T(sunset)}; after that it's locals only.";

        return level >= Level.Fair
            ? $"Daytime F2 is in. Openings usually fade an hour or two after sunset ({T(sunset)})."
            : $"Keep an ear on 27.555 USB; F2 can open later in the day. Sunset {T(sunset)}.";
    }

    public static string XRayClass(double? flux)
    {
        if (flux is not double f || f <= 0) return "–";
        (string letter, double b) = f switch
        {
            >= 1e-4 => ("X", 1e-4),
            >= 1e-5 => ("M", 1e-5),
            >= 1e-6 => ("C", 1e-6),
            >= 1e-7 => ("B", 1e-7),
            _ => ("A", 1e-8),
        };
        return $"{letter}{f / b:0.0}";
    }
}
