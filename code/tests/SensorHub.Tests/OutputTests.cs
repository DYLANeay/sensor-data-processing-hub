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
        var output = CaptureConsole(new DiscordWebhookSink(WebhookUrl), sink =>
            sink.Write(Reading("room-a", SensorType.Temperature, 85, "F", Warning("too hot"), Warning("even hotter"))));

        var lines = Normalize(output).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length); // exactly one POST line per alert
        Assert.All(lines, line =>
        {
            Assert.Contains("POST", line);
            Assert.Contains(WebhookUrl, line);
        });

        // The payload must be real JSON, not hand-concatenated text: each alert
        // keeps its own message.
        string[] expected = ["[Warning] too hot", "[Warning] even hotter"];
        for (var i = 0; i < lines.Length; i++)
        {
            using var document = JsonDocument.Parse(lines[i][lines[i].IndexOf('{')..]);
            Assert.Equal(expected[i], document.RootElement.GetProperty("content").GetString());
        }
    }

    [Fact]
    public void Discord_NoAlertsSendsNothing()
    {
        var output = CaptureConsole(new DiscordWebhookSink(WebhookUrl),
            sink => sink.Write(Reading("room-a", SensorType.CO2, 610, "ppm")));

        Assert.Empty(output);
    }

    [Fact]
    public void Discord_EscapesSpecialCharactersInMessage()
    {
        var output = CaptureConsole(new DiscordWebhookSink(WebhookUrl), sink =>
            sink.Write(Reading("room-a", SensorType.Temperature, 85, "F", Warning("too \"hot\"\nreally"))));

        // The newline is escaped in the JSON, so the printed request stays one line.
        var lines = Normalize(output).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Single(lines);

        // Parsed back, the message must round-trip with a real newline and quote.
        using var document = JsonDocument.Parse(lines[0][lines[0].IndexOf('{')..]);
        Assert.Equal("[Warning] too \"hot\"\nreally", document.RootElement.GetProperty("content").GetString());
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

    private static string CaptureConsole(Action<IOutputSink> act) =>
        CaptureConsole(new ConsoleDashboardSink(), act);

    private static string CaptureConsole(IOutputSink sink, Action<IOutputSink> act)
    {
        var original = Console.Out;
        var captured = new StringWriter();
        Console.SetOut(captured);
        try
        {
            act(sink);
            sink.Close();
            return captured.ToString();
        }
        finally
        {
            Console.SetOut(original);
        }
    }
}
