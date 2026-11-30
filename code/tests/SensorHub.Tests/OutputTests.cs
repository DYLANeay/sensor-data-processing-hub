using System.Net;
using System.Net.Http;
using System.Text.Json;
using SensorHub.Core;
using SensorHub.Output;

namespace SensorHub.Tests;

// Same collection as CsvSensorSourceTests: both swap the process-wide Console streams,
// so xunit must not run them at the same time.
[Collection("Console")]
public class OutputTests : IDisposable
{
    private const string WebhookUrl = "https://discord.com/api/webhooks/000000000/mock-placeholder";

    private readonly string _logPath = Path.Combine(Path.GetTempPath(), $"sensorhub-{Guid.NewGuid()}", "hub.log");

    public void Dispose()
    {
        var directory = Path.GetDirectoryName(_logPath)!;
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }

    private static SensorReading Reading(string sensorId, SensorType type, double value, string unit,
        params Alert[] alerts) => new()
    {
        SensorId = sensorId,
        Type = type,
        Value = value,
        Unit = unit,
        Timestamp = new DateTime(2026, 11, 19, 8, 0, 0, DateTimeKind.Utc),
        Alerts = [.. alerts],
    };

    private static Alert Warning(string message) => new() { Severity = AlertSeverity.Warning, Message = message };

    [Fact]
    public void LogFile_WritesOneLinePerReadingWithAlerts()
    {
        var sink = new LogFileSink(_logPath); // directory does not exist yet: the sink creates it
        sink.Write(Reading("room-a", SensorType.Temperature, 75.123, "F", Warning("too hot")));
        sink.Write(Reading("room-a", SensorType.CO2, 610, "ppm"));
        sink.Close();

        var lines = File.ReadAllLines(_logPath);
        Assert.Equal(2, lines.Length);
        Assert.Equal("2026-11-19T08:00:00.0000000Z room-a Temperature 75.12 F | [Warning] too hot", lines[0]);
        Assert.Equal("2026-11-19T08:00:00.0000000Z room-a CO2 610 ppm", lines[1]);
    }

    [Fact]
    public void LogFile_AppendsToExistingFile()
    {
        var first = new LogFileSink(_logPath);
        first.Write(Reading("room-a", SensorType.CO2, 600, "ppm"));
        first.Close();

        var second = new LogFileSink(_logPath);
        second.Write(Reading("room-a", SensorType.CO2, 700, "ppm"));
        second.Close();

        Assert.Equal(2, File.ReadAllLines(_logPath).Length);
    }

    [Fact]
    public void LogFile_WriteAfterCloseThrows()
    {
        var sink = new LogFileSink(_logPath);
        sink.Close();

        Assert.Throws<ObjectDisposedException>(() => sink.Write(Reading("room-a", SensorType.CO2, 600, "ppm")));
    }

    [Fact]
    public void Discord_PostsOneRequestPerAlert()
    {
        var handler = new RecordingHandler();
        var sink = new DiscordWebhookSink(WebhookUrl, new HttpClient(handler));
        sink.Write(Reading("room-a", SensorType.Temperature, 85, "F", Warning("too hot"), Warning("even hotter")));
        sink.Close(); // not owning the client: Close() is safe (ownership is asserted in Discord_CloseDoesNotDisposeInjectedClient)

        Assert.Equal(2, handler.Requests.Count); // exactly one request per alert
        string[] expected = ["[Warning] too hot", "[Warning] even hotter"];
        for (var i = 0; i < handler.Requests.Count; i++)
        {
            Assert.Equal(HttpMethod.Post, handler.Requests[i].Method);
            Assert.Equal(WebhookUrl, handler.Requests[i].Uri.ToString());
            using var document = JsonDocument.Parse(handler.Requests[i].Body);
            Assert.Equal(expected[i], document.RootElement.GetProperty("content").GetString());
        }
    }

    [Fact]
    public void Discord_NoAlertsSendsNothing()
    {
        var handler = new RecordingHandler();
        var sink = new DiscordWebhookSink(WebhookUrl, new HttpClient(handler));
        sink.Write(Reading("room-a", SensorType.CO2, 610, "ppm"));
        sink.Close();

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public void Discord_EscapesSpecialCharactersInMessage()
    {
        var handler = new RecordingHandler();
        var sink = new DiscordWebhookSink(WebhookUrl, new HttpClient(handler));
        sink.Write(Reading("room-a", SensorType.Temperature, 85, "F", Warning("too \"hot\"\nreally")));
        sink.Close();

        var request = Assert.Single(handler.Requests);
        // Parsed back, the message must round-trip with a real newline and quote.
        using var document = JsonDocument.Parse(request.Body);
        Assert.Equal("[Warning] too \"hot\"\nreally", document.RootElement.GetProperty("content").GetString());
    }

    [Fact]
    public void Discord_FailedPostDoesNotThrow()
    {
        var handler = new RecordingHandler();
        var sink = new DiscordWebhookSink(WebhookUrl, new HttpClient(handler));
        var reading = Reading("room-a", SensorType.Temperature, 85, "F", Warning("too hot"));

        // A non-2xx response (Discord answers 429 when rate-limited) is reported once, never thrown.
        handler.Failure = FailureMode.ServerError;
        var error = CaptureConsoleError(() => sink.Write(reading));
        Assert.Single(Normalize(error).Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains("Discord webhook failed: 500", error);

        // A network-level failure (DNS, timeout, TLS, ...) is reported the same way.
        handler.Failure = FailureMode.Throw;
        error = CaptureConsoleError(() => sink.Write(reading));
        Assert.Single(Normalize(error).Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains("Discord webhook failed:", error);
        sink.Close();
    }

    [Fact]
    public void Discord_CloseDoesNotDisposeInjectedClient()
    {
        var handler = new RecordingHandler();
        var client = new HttpClient(handler);
        var sink = new DiscordWebhookSink(WebhookUrl, client);
        sink.Close();

        // Using the injected client directly must still work; this throws
        // ObjectDisposedException if Close() wrongly disposed it.
        using var _ = client.Send(new HttpRequestMessage(HttpMethod.Post, WebhookUrl));
    }

    [Fact]
    public void Dashboard_ShowsOnlyLatestReadingPerSensorAndType()
    {
        var output = CaptureConsole(sink =>
        {
            sink.Write(Reading("room-a", SensorType.Temperature, 70, "F"));
            sink.Write(Reading("room-a", SensorType.CO2, 610, "ppm"));
            sink.Write(Reading("room-a", SensorType.Temperature, 72.5, "F"));
        });

        var lastTable = LastTable(output);
        Assert.Contains("72.5", lastTable);
        Assert.DoesNotContain(" 70 ", lastTable); // the old temperature was replaced
        Assert.Contains("610", lastTable);         // CO2 of the same sensor kept its own row
        Assert.Contains("Active alerts:\n  none", Normalize(lastTable));
        Assert.Contains("Recent alerts (last 5):\n  none", Normalize(lastTable));
    }

    [Fact]
    public void Dashboard_ShowsAlertsOfLatestReadings()
    {
        var output = CaptureConsole(sink =>
            sink.Write(Reading("room-a", SensorType.Temperature, 80, "F", Warning("room-a Temperature 80 F is above warning 74"))));

        Assert.Contains("Active alerts:\n  [Warning] room-a Temperature 80 F is above warning 74", Normalize(output));
    }

    [Fact]
    public void Dashboard_AlertStaysInRecentAfterValueGoesBackToNormal()
    {
        var output = CaptureConsole(sink =>
        {
            sink.Write(Reading("room-a", SensorType.Temperature, 85, "F", Warning("spike")));
            sink.Write(Reading("room-a", SensorType.Temperature, 72, "F")); // back to normal
        });

        var lastTable = Normalize(LastTable(output));
        Assert.Contains("Active alerts:\n  none", lastTable);  // no longer active...
        Assert.Contains("[Warning] spike", lastTable);          // ...but still listed under recent
    }

    [Fact]
    public void Dashboard_KeepsOnlyTheLastFiveAlertsNewestFirst()
    {
        var output = CaptureConsole(sink =>
        {
            for (var i = 1; i <= 7; i++)
                sink.Write(Reading("room-a", SensorType.CO2, 1500, "ppm", Warning($"alert {i}")));
        });

        var recent = Normalize(LastTable(output)).Split("Recent alerts (last 5):\n")[1];
        var messages = recent.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l[(l.IndexOf(']') + 2)..]);
        Assert.Equal(["alert 7", "alert 6", "alert 5", "alert 4", "alert 3"], messages);
    }

    private static string LastTable(string output) =>
        output[output.LastIndexOf("=== Sensor Hub Dashboard ===", StringComparison.Ordinal)..];

    // Console.WriteLine uses "\r\n" on Windows.
    private static string Normalize(string text) => text.Replace("\r\n", "\n");

    private static string CaptureConsole(Action<IOutputSink> act)
    {
        var original = Console.Out;
        var captured = new StringWriter();
        Console.SetOut(captured);
        try
        {
            var sink = new ConsoleDashboardSink();
            act(sink);
            sink.Close();
            return captured.ToString();
        }
        finally
        {
            Console.SetOut(original);
        }
    }

    // Console.Error is swapped exactly like Console.Out above.
    private static string CaptureConsoleError(Action act)
    {
        var original = Console.Error;
        var captured = new StringWriter();
        Console.SetError(captured);
        try
        {
            act();
            return captured.ToString();
        }
        finally
        {
            Console.SetError(original);
        }
    }

    // Records every request the sink sends; answers 204 No Content (what Discord
    // really returns), or a failure on demand for the error-path test.
    private enum FailureMode { None, ServerError, Throw }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<(HttpMethod Method, Uri Uri, string Body)> Requests { get; } = [];

        public FailureMode Failure { get; set; }

        // HttpClient.Send (used by the sink) goes through the synchronous Send,
        // which the base class does not forward to SendAsync by itself.
        protected override HttpResponseMessage Send(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : request.Content.ReadAsStringAsync(cancellationToken).GetAwaiter().GetResult();
            Requests.Add((request.Method, request.RequestUri!, body));
            return Failure switch
            {
                FailureMode.Throw => throw new HttpRequestException("connection refused"),
                FailureMode.ServerError => new HttpResponseMessage(HttpStatusCode.InternalServerError),
                _ => new HttpResponseMessage(HttpStatusCode.NoContent),
            };
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(Send(request, cancellationToken));
    }
}
