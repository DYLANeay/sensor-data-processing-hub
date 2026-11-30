using System.Net.Http;
using System.Text;
using System.Text.Json;
using SensorHub.Core;

namespace SensorHub.Output;

/// <summary>Posts each alert of a reading to a Discord channel through a webhook,
/// with a real HTTP POST. Delivery failures (non-2xx status, network errors) are
/// reported on the error output and never stop the hub; tests inject their own
/// <see cref="HttpClient"/> so they stay offline.</summary>
public sealed class DiscordWebhookSink : IOutputSink
{
    private readonly string _webhookUrl;
    private readonly HttpClient _client;
    private readonly bool _ownsClient;

    public DiscordWebhookSink(string webhookUrl)
    {
        _webhookUrl = webhookUrl;
        // Short timeout so an unreachable webhook cannot stall the hub loop.
        _client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        _ownsClient = true;
    }

    // Test constructor: the injected client belongs to the caller, Close() will not dispose it.
    public DiscordWebhookSink(string webhookUrl, HttpClient client)
    {
        _webhookUrl = webhookUrl;
        _client = client;
        _ownsClient = false;
    }

    public void Write(SensorReading reading)
    {
        foreach (var alert in reading.Alerts)
        {
            var content = $"[{alert.Severity}] {alert.Message}";
            Send(_webhookUrl, JsonSerializer.Serialize(new { content }));
        }
    }

    public void Close()
    {
        if (_ownsClient) _client.Dispose();
    }

    // The hub loop must keep running even when Discord is unreachable: report, never throw.
    private void Send(string url, string json)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
            using var response = _client.Send(request);
            if (!response.IsSuccessStatusCode)
                Console.Error.WriteLine($"Discord webhook failed: {(int)response.StatusCode} {response.ReasonPhrase}");
        }
        catch (Exception exception) // DNS, timeout, TLS, ...: reported, never fatal
        {
            Console.Error.WriteLine($"Discord webhook failed: {exception.Message}");
        }
    }
}
