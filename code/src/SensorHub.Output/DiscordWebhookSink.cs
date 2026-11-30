using System.Text.Json;
using SensorHub.Core;

namespace SensorHub.Output;

/// <summary>Posts each alert of a reading to a Discord channel through a webhook.
/// The current implementation is a mock: it prints the HTTP request (URL + JSON
/// payload) to the console instead of sending it, so the demo works offline.</summary>
public sealed class DiscordWebhookSink : IOutputSink
{
    private readonly string _webhookUrl;

    public DiscordWebhookSink(string webhookUrl) => _webhookUrl = webhookUrl;

    public void Write(SensorReading reading)
    {
        foreach (var alert in reading.Alerts)
        {
            var content = $"[{alert.Severity}] {alert.Message}";
            Send(_webhookUrl, JsonSerializer.Serialize(new { content }));
        }
    }

    // Nothing to release: each request is stateless.
    public void Close() { }

    // The single seam a real HTTP client will replace later.
    private void Send(string url, string json) =>
        Console.Out.WriteLine($"Discord → POST {url} {json}");
}
