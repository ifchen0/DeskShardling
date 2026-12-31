using System.Globalization;
using System.Text.Json;

namespace DeskShardling;

/// <summary>
/// The weather outside, for built-in lines tagged rain, hot or cold and the drawings husks take. Fetched at
/// start and then once an hour, sooner after a failure: the place from the IP address (geojs.io, once a run), then the
/// current weather there (Open-Meteo); neither needs a key. Nothing else is sent. Until the first answer, or
/// with the last one hours old, it is unknown: rain then never holds, and hot and cold fall back to summer and winter.
/// </summary>
internal static class Weather
{
    private const string PlaceUrl = "https://get.geojs.io/v1/ip/geo.json";
    private const string WeatherUrl = "https://api.open-meteo.com/v1/forecast?latitude={0}&longitude={1}&current=temperature_2m,weather_code";
    private static readonly TimeSpan Every = TimeSpan.FromHours(1);
    private static readonly TimeSpan Retry = TimeSpan.FromMinutes(5);  // after a failure: just woken, the network may not be up yet
    private static readonly TimeSpan Keep = TimeSpan.FromHours(3);    // a reading older than this says nothing about now
    private const double Hot = 30, Cold = 15;  // °C

    private static readonly HttpClient Http = CreateClient();
    private static (double Lat, double Lon)? _place;
    private static Now? _now;
    private static DateTime _asked = DateTime.MinValue;
    private static int _busy;
    private static bool _failed;                        // the last try; only the first failure in a row is logged

    /// <summary>What was last fetched: raining or not, the temperature in °C, and when that was.</summary>
    private sealed record Now(bool Rain, double Temp, DateTime At);

    private static Now? Current => Volatile.Read(ref _now) is { } w && DateTime.UtcNow - w.At < Keep ? w : null;

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("DeskShardling");
        return http;
    }

    /// <summary>The last reading (raining, °C), for a line's caption; null while unknown.</summary>
    public static (bool Rain, double Temp)? Reading => Current is { } w ? (w.Rain, w.Temp) : null;

    /// <summary>For tests: nothing being fetched, and how long until the next try.</summary>
    internal static (bool Idle, TimeSpan Next) State => (Volatile.Read(ref _busy) == 0, _asked + Every - DateTime.UtcNow);

    /// <summary>Raining now; false while unknown.</summary>
    public static bool Rain => Current?.Rain ?? false;

    /// <summary>A hot day; while unknown, summer (as north of the equator).</summary>
    public static bool IsHot(DateTime now) => Current is { } w ? w.Temp >= Hot : now.Month is >= 6 and <= 8;

    /// <summary>A cold day; while unknown, winter (as north of the equator).</summary>
    public static bool IsCold(DateTime now) => Current is { } w ? w.Temp <= Cold : now.Month is 12 or <= 2;

    /// <summary>Start fetching in the background if the last answer is over an hour old, or the last failure a few minutes.</summary>
    public static void Refresh()
    {
        if (DateTime.UtcNow - _asked < Every || Interlocked.Exchange(ref _busy, 1) == 1) return;
        _asked = DateTime.UtcNow;
        _ = Task.Run(async () =>
        {
            string? failure = null;
            try
            {
                _place ??= await Place();
                if (_place is not { } p) { failure = "no place for this address"; return; }
                string url = string.Format(CultureInfo.InvariantCulture, WeatherUrl, p.Lat, p.Lon);
                using var doc = JsonDocument.Parse(await Http.GetStringAsync(url));
                var cur = doc.RootElement.GetProperty("current");
                int code = cur.GetProperty("weather_code").GetInt32();
                Volatile.Write(ref _now, new Now(Raining(code), cur.GetProperty("temperature_2m").GetDouble(), DateTime.UtcNow));
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException
                                          or KeyNotFoundException or InvalidOperationException or FormatException)
            {
                // Offline or an unexpected answer: keep what was known and try again soon.
                failure = $"{e.GetType().Name}: {e.Message}";
            }
            finally
            {
                if (failure != null)
                {
                    _asked = DateTime.UtcNow - Every + Retry;
                    if (!_failed) Log.Write($"weather: {failure}");
                }
                _failed = failure != null;
                Volatile.Write(ref _busy, 0);
            }
        });
    }

    private static async Task<(double, double)?> Place()
    {
        using var doc = JsonDocument.Parse(await Http.GetStringAsync(PlaceUrl));
        var r = doc.RootElement;
        // geojs gives the coordinates as strings.
        return double.TryParse(r.GetProperty("latitude").GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double lat) &&
               double.TryParse(r.GetProperty("longitude").GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double lon)
            ? (lat, lon) : null;
    }

    /// <summary>WMO weather codes for drizzle, rain, rain showers and thunderstorms.</summary>
    private static bool Raining(int code) => code is >= 51 and <= 67 or >= 80 and <= 82 or >= 95;
}
