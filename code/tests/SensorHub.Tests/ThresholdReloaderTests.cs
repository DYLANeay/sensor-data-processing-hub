using System.Collections.Concurrent;
using SensorHub.Configuration;
using SensorHub.Core;
using SensorHub.Processing;

namespace SensorHub.Tests;

public class ThresholdReloaderTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("sensorhub-reload-").FullName;
    private readonly ConcurrentQueue<string> _messages = new(); // the watcher reports from another thread
    private readonly ThresholdAlerter _temp = new(SensorType.Temperature, warningThreshold: 80.6, criticalThreshold: 84.2);
    private readonly ThresholdAlerter _co2 = new(SensorType.CO2, warningThreshold: 1000, criticalThreshold: 1200);
    private readonly ThresholdReloader _reloader;

    public ThresholdReloaderTests()
    {
        // Same rules as the running alerters, like right after startup.
        File.WriteAllText(ConfigPath, Config(Rule("Temperature", "80.6", "84.2"), Rule("CO2", "1000", "1200")));

        var chain = new TransformationChain();
        chain.Add(new UnitConverter(SensorType.Temperature, "C", "F", 1.8, 32)); // not an alerter: ignored
        chain.Add(_temp);
        chain.Add(_co2);
        _reloader = new ThresholdReloader(ConfigPath, chain, _messages.Enqueue);
    }

    public void Dispose()
    {
        _reloader.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    private string ConfigPath => Path.Combine(_dir, "config.json");

    private static string Rule(string sensorType, string warning, string critical) =>
        $$"""{ "type": "threshold", "settings": { "sensorType": "{{sensorType}}", "warningThreshold": "{{warning}}", "criticalThreshold": "{{critical}}" } }""";

    private static string Config(params string[] rules) => $$"""
        {
          "sources": [ { "type": "csv", "settings": { "path": "data.csv" } } ],
          "transformations": [
            { "type": "unitConverter", "settings": { "sensorType": "Temperature", "fromUnit": "C", "toUnit": "F", "factor": "1.8", "offset": "32" } },
            {{string.Join(",\n", rules)}}
          ],
          "sinks": [ { "type": "console" } ]
        }
        """;

    private void AssertUnchanged()
    {
        Assert.Equal(80.6, _temp.WarningThreshold);
        Assert.Equal(84.2, _temp.CriticalThreshold);
        Assert.Equal(1000, _co2.WarningThreshold);
        Assert.Equal(1200, _co2.CriticalThreshold);
    }

    // --- Reload() ---

    [Fact]
    public void Reload_AppliesNewValues()
    {
        File.WriteAllText(ConfigPath, Config(Rule("Temperature", "82", "86"), Rule("CO2", "1000", "1200")));

        Assert.True(_reloader.Reload());

        Assert.Equal(82, _temp.WarningThreshold);
        Assert.Equal(86, _temp.CriticalThreshold);
        Assert.Equal(1000, _co2.WarningThreshold); // untouched rule keeps its values
        Assert.Equal(1200, _co2.CriticalThreshold);
        var message = Assert.Single(_messages);
        Assert.Equal("Thresholds reloaded: Temperature warning 80.6 -> 82, critical 84.2 -> 86.", message);
    }

    [Fact]
    public void Reload_SameValues_ReportsNothing()
    {
        Assert.True(_reloader.Reload());

        AssertUnchanged();
        Assert.Empty(_messages);
    }

    public static TheoryData<string, string> InvalidConfigs => new()
    {
        { "{ \"sources\": [ ", "Invalid config file" },
        { Config(Rule("Temperature", "82", "86"), Rule("CO2", "abc", "1200")), "'warningThreshold' must be a number" },
        { Config(Rule("Temperature", "82", "86"), Rule("CO2", "1300", "1200")), "must not be greater than criticalThreshold" },
    };

    [Theory]
    [MemberData(nameof(InvalidConfigs))]
    public void Reload_InvalidFile_KeepsAllCurrentThresholds(string json, string expectedInMessage)
    {
        File.WriteAllText(ConfigPath, json);

        Assert.False(_reloader.Reload());

        AssertUnchanged(); // all or nothing: the valid Temperature change is not applied either
        var message = Assert.Single(_messages);
        Assert.Contains(expectedInMessage, message);
        Assert.EndsWith("Keeping the current thresholds.", message);
    }

    [Fact]
    public void Reload_UnexpectedError_IsReportedNotThrown()
    {
        // The reload runs on a timer thread, where an exception would end the
        // whole process. A null entry makes the factory throw a NullReferenceException.
        File.WriteAllText(ConfigPath, """
            { "sources": [ { "type": "csv" } ], "transformations": [ null ], "sinks": [ { "type": "console" } ] }
            """);

        Assert.False(_reloader.Reload());

        AssertUnchanged();
        Assert.EndsWith("Keeping the current thresholds.", Assert.Single(_messages));
    }

    [Fact]
    public void Reload_MissingFile_KeepsCurrentThresholds()
    {
        File.Delete(ConfigPath);

        Assert.False(_reloader.Reload());

        AssertUnchanged();
        Assert.Contains("not found", Assert.Single(_messages));
    }

    public static TheoryData<string> ChangedRuleSets => new()
    {
        Config(Rule("Temperature", "82", "86")),                                                         // CO2 rule removed
        Config(Rule("Temperature", "82", "86"), Rule("CO2", "1000", "1200"), Rule("Humidity", "60", "70")), // rule added
        Config(Rule("Humidity", "82", "86"), Rule("CO2", "1000", "1200")),                               // sensorType changed
        Config(Rule("CO2", "1000", "1200"), Rule("Temperature", "82", "86")),                            // rules swapped
    };

    [Theory]
    [MemberData(nameof(ChangedRuleSets))]
    public void Reload_AddedRemovedOrRetypedRule_IsRejected(string json)
    {
        File.WriteAllText(ConfigPath, json);

        Assert.False(_reloader.Reload());

        AssertUnchanged();
        var message = Assert.Single(_messages);
        Assert.Contains("restart the hub", message);
        Assert.EndsWith("Keeping the current thresholds.", message);
    }

    // --- Watching the file ---

    [Fact]
    public void Watcher_ReloadsWhenFileIsSaved()
    {
        _reloader.Start();

        File.WriteAllText(ConfigPath, Config(Rule("Temperature", "82", "86"), Rule("CO2", "900", "1100")));

        Assert.True(SpinWait.SpinUntil(() => _co2.WarningThreshold == 900, TimeSpan.FromSeconds(5)),
            "the new thresholds were not picked up within 5 s");
        Assert.Equal(82, _temp.WarningThreshold);
        Assert.Equal(1100, _co2.CriticalThreshold);
    }

    [Fact]
    public void Watcher_ReloadsWhenFileIsReplaced()
    {
        // Some editors save to a temporary file, then rename it over the original.
        _reloader.Start();
        var temporary = Path.Combine(_dir, "config.json.tmp");

        File.WriteAllText(temporary, Config(Rule("Temperature", "82", "86"), Rule("CO2", "1000", "1200")));
        File.Move(temporary, ConfigPath, overwrite: true);

        Assert.True(SpinWait.SpinUntil(() => _temp.WarningThreshold == 82, TimeSpan.FromSeconds(5)),
            "the new thresholds were not picked up within 5 s");
    }

    [Fact]
    public void Dispose_StopsWatching()
    {
        _reloader.Start();
        _reloader.Dispose();

        File.WriteAllText(ConfigPath, Config(Rule("Temperature", "82", "86"), Rule("CO2", "1000", "1200")));
        Thread.Sleep(1000); // longer than the reload delay

        AssertUnchanged();
    }
}
