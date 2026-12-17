using System.Net.Http;
using System.Reflection;

namespace WidgetMaster;

public static class Net
{
    public static readonly string Version =
        Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";

    /// <summary>One shared client for every component.</summary>
    public static readonly HttpClient Http = Create();

    static HttpClient Create()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"WidgetMaster/{Version} (+https://github.com/{Updater.Repo})");
        return http;
    }
}
