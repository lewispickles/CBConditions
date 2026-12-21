using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace WidgetMaster.Components.Bins;

public record BinAddress(string Id, string Label);

/// <summary>One collection: a date and the council's bin name (BLACK, GREEN or BROWN).</summary>
public record BinDay(DateOnly Date, string Bin);

/// <summary>What we keep on disk (bins.json) for the chosen address.</summary>
public class BinCache
{
    public string AddressId { get; set; } = "";
    public List<BinDay> Days { get; set; } = new();
    public DateTimeOffset? SourceModified { get; set; }
    public DateTime CheckedUtc { get; set; }
    public DateTime DownloadedUtc { get; set; }
}

/// <summary>
/// Leeds bin days from the council's open data (Open Government Licence v3):
/// https://datamillnorth.org/dataset/household-waste-collections
/// There's no lookup service: the two files cover all of Leeds, so they're streamed and filtered on this PC.
/// The postcode and address are never sent anywhere.
/// </summary>
public class BinService
{
    const string PremisesUrl = "https://opendata.leeds.gov.uk/downloads/bins/dm_premises.csv";   // ~23 MB
    const string JobsUrl = "https://opendata.leeds.gov.uk/downloads/bins/dm_jobs.csv";           // ~150 MB, about 3 months ahead

    static string CachePath => Path.Combine(Settings.Folder, "bins.json");

    readonly SemaphoreSlim _gate = new(1, 1);
    DateTime _retryAfterUtc;

    public BinCache Cache { get; private set; } = Load();

    /// <summary>Why the last refresh failed, or null.</summary>
    public string? Error { get; private set; }

    static BinCache Load()
    {
        try { return JsonSerializer.Deserialize<BinCache>(File.ReadAllText(CachePath)) ?? new(); }
        catch { return new(); }
    }

    public IReadOnlyList<string> BinsOn(string addressId, DateOnly date) =>
        Cache.AddressId != addressId ? Array.Empty<string>()
        : Cache.Days.Where(d => d.Date == date).Select(d => d.Bin).Distinct().OrderBy(b => b).ToList();

    /// <summary>Next collection dates from today, soonest first.</summary>
    public List<(DateOnly Date, IReadOnlyList<string> Bins)> Upcoming(string addressId, int count) =>
        Cache.AddressId != addressId ? new()
        : Cache.Days.Where(d => d.Date >= Clock.Today).Select(d => d.Date).Distinct().Order().Take(count)
               .Select(d => (d, BinsOn(addressId, d))).ToList();

    // ------------------------------------------------------------------ lookups

    public static string NormalizePostcode(string s) =>
        new(s.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    public static Task<List<BinAddress>> FindAddressesAsync(string postcode, CancellationToken ct = default) => Task.Run(async () =>
    {
        var wanted = NormalizePostcode(postcode);
        var found = new List<(int Number, string Name, BinAddress Address)>();
        await foreach (var line in LinesAsync(PremisesUrl, null, ct))
        {
            // id, building/flat, number, street, locality, town, postcode
            int comma = line.LastIndexOf(',');
            if (comma < 0 || line.Length - comma > 12 || NormalizePostcode(line[(comma + 1)..]) != wanted) continue;
            var f = SplitCsv(line);
            if (f.Count < 7) continue;
            var number = f[2];
            var place = string.Join(" ", new[] { f[1], number, Title(f[3]) }.Where(x => x.Length > 0));
            var label = f[4].Length > 0 ? $"{place}, {Title(f[4])}" : place;
            int.TryParse(new string(number.TakeWhile(char.IsDigit).ToArray()), out int n);
            found.Add((n, label, new BinAddress(f[0], label)));
        }
        return found.OrderBy(x => x.Number).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).Select(x => x.Address).ToList();
    }, ct);

    /// <summary>Downloads the dates for an address. Returns how many were found.</summary>
    public async Task<int> DownloadAsync(string addressId, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            DateTimeOffset? modified = null;
            var days = await Task.Run(async () =>
            {
                var list = new List<BinDay>();
                var prefix = addressId + ",";
                await foreach (var line in LinesAsync(JobsUrl, m => modified = m, ct))
                {
                    if (!line.StartsWith(prefix, StringComparison.Ordinal)) continue;
                    var f = SplitCsv(line);
                    if (f.Count >= 3 && DateOnly.TryParseExact(f[2], "dd/MM/yy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                        list.Add(new BinDay(d, f[1].ToUpperInvariant()));
                }
                return list.Distinct().OrderBy(d => d.Date).ToList();
            }, ct);

            // An address that vanishes from one file keeps the dates we already had.
            if (days.Count == 0 && Cache.AddressId == addressId) days = Cache.Days;
            Cache = new BinCache
            {
                AddressId = addressId, Days = days, SourceModified = modified,
                CheckedUtc = DateTime.UtcNow, DownloadedUtc = DateTime.UtcNow,
            };
            SaveCache();
            Error = null;
            return days.Count;
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// Keeps the dates fresh: checks once a day whether the council has published a new file, and downloads it at
    /// most every 3 days (it's big), or sooner if we're running out of dates. Returns true if the dates were updated.
    /// </summary>
    public async Task<bool> RefreshIfDueAsync(string addressId)
    {
        var now = DateTime.UtcNow;
        if (now < _retryAfterUtc) return false;
        bool have = Cache.AddressId == addressId && Cache.Days.Count > 0;
        if (have && now - Cache.CheckedUtc < TimeSpan.FromHours(20)) return false;
        _retryAfterUtc = now.AddHours(1);   // also stops overlapping calls and hammering after a failure
        try
        {
            if (have)
            {
                using var req = new HttpRequestMessage(HttpMethod.Head, JobsUrl);
                using var res = await Net.Http.SendAsync(req);
                res.EnsureSuccessStatusCode();
                bool changed = res.Content.Headers.LastModified != Cache.SourceModified;
                bool runningOut = Cache.Days[^1].Date < Clock.Today.AddDays(14);
                if (!changed || (!runningOut && now - Cache.DownloadedUtc < TimeSpan.FromDays(3)))
                {
                    Cache.CheckedUtc = now;
                    SaveCache();
                    Error = null;
                    return false;
                }
            }
            await DownloadAsync(addressId);
            return true;
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            return false;
        }
    }

    public void Clear()
    {
        Cache = new BinCache();
        try { File.Delete(CachePath); } catch { }
    }

    void SaveCache()
    {
        try
        {
            Directory.CreateDirectory(Settings.Folder);
            File.WriteAllText(CachePath, JsonSerializer.Serialize(Cache));
        }
        catch { }
    }

    // ------------------------------------------------------------------ csv

    static async IAsyncEnumerable<string> LinesAsync(string url, Action<DateTimeOffset?>? modified,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(15));   // slow connections: it's a big file
        using var res = await Net.Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        res.EnsureSuccessStatusCode();
        modified?.Invoke(res.Content.Headers.LastModified);
        await using var stream = await res.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8, true, 1 << 16);
        while (await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false) is { } line)
            yield return line;
    }

    static List<string> SplitCsv(string line)
    {
        var fields = new List<string>();
        var sb = new StringBuilder();
        bool quoted = false;
        foreach (char c in line)
        {
            if (c == '"') quoted = !quoted;
            else if (c == ',' && !quoted) { fields.Add(sb.ToString().Trim()); sb.Clear(); }
            else if (c != '\0') sb.Append(c);   // the council's file uses NUL for "blank"
        }
        fields.Add(sb.ToString().Trim());
        return fields;
    }

    static string Title(string s) => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(s.ToLowerInvariant());
}
