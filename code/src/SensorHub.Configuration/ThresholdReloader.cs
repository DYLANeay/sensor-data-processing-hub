using SensorHub.Processing;

namespace SensorHub.Configuration;

/// <summary>Watches config.json while the hub runs and copies new warning and
/// critical thresholds into the running <see cref="ThresholdAlerter"/>s, so a
/// threshold change needs no restart.
/// Only the threshold values are reloaded. The n-th <c>threshold</c> entry of
/// the file goes to the n-th alerter of the chain; if rules were added, removed,
/// reordered or given another <c>sensorType</c>, nothing changes and a restart
/// is needed. An invalid file changes nothing either: either every threshold is
/// updated or none is. Every outcome is reported through <c>report</c>.</summary>
public sealed class ThresholdReloader : IDisposable
{
    /// <summary>Editors save in several writes: wait until the file is quiet.</summary>
    private static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(300);

    /// <summary>How many times to try a file the editor still has open.</summary>
    private const int MaxAttempts = 5;

    private readonly string _configPath;
    private readonly List<ThresholdAlerter> _alerters;
    private readonly Action<string> _report;
    private readonly FileSystemWatcher _watcher;
    private readonly Timer _timer;
    private readonly object _gate = new();
    private int _attempts;
    private bool _disposed;

    public ThresholdReloader(string configPath, TransformationChain chain, Action<string> report)
    {
        _configPath = Path.GetFullPath(configPath);
        _alerters = chain.Steps.OfType<ThresholdAlerter>().ToList();
        _report = report;
        _timer = new Timer(_ => OnQuiet(), null, Timeout.Infinite, Timeout.Infinite);

        _watcher = new FileSystemWatcher(Path.GetDirectoryName(_configPath)!, Path.GetFileName(_configPath))
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName | NotifyFilters.CreationTime,
        };
        _watcher.Changed += OnFileEvent;
        _watcher.Created += OnFileEvent;
        _watcher.Renamed += OnFileEvent; // saved as a temporary file, then renamed over config.json
    }

    /// <summary>Starts watching the file.</summary>
    public void Start() => _watcher.EnableRaisingEvents = true;

    /// <summary>Reads the file now and applies its thresholds.
    /// Returns false (and keeps every current threshold) if they could not be applied.</summary>
    public bool Reload()
    {
        lock (_gate)
        {
            try
            {
                Apply();
                return true;
            }
            catch (Exception e) // any error, see OnQuiet
            {
                ReportFailure(e);
                return false;
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        _watcher.Dispose();
        _timer.Dispose();
    }

    private void OnFileEvent(object sender, FileSystemEventArgs e)
    {
        // A rename away from config.json (e.g. to a backup) is not a new version.
        if (!string.Equals(e.Name, Path.GetFileName(_configPath), StringComparison.OrdinalIgnoreCase))
            return;

        lock (_gate)
        {
            if (_disposed) return;
            _attempts = 0;
            _timer.Change(Delay, Timeout.InfiniteTimeSpan); // restarts the wait at every event
        }
    }

    private void OnQuiet()
    {
        lock (_gate)
        {
            if (_disposed) return;
            try
            {
                Apply();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && ++_attempts < MaxAttempts)
            {
                _timer.Change(Delay, Timeout.InfiniteTimeSpan); // the editor still has the file: try again
            }
            catch (Exception e)
            {
                // Catch everything: this runs on a timer thread, where an
                // uncaught exception would end the whole hub.
                ReportFailure(e);
            }
        }
    }

    private void ReportFailure(Exception e) =>
        _report($"Thresholds not reloaded: {e.Message} Keeping the current thresholds.");

    /// <summary>Validates the whole file first, then updates the alerters.
    /// Throws without changing anything if the file cannot be used.</summary>
    private void Apply()
    {
        // Same loader and factory as at startup: same checks, same error messages.
        var config = new ConfigLoader().Load(_configPath);
        var rules = new TransformationFactory().CreateChain(config.Transformations).Steps.OfType<ThresholdAlerter>().ToList();

        if (rules.Count != _alerters.Count || rules.Zip(_alerters).Any(pair => pair.First.SensorType != pair.Second.SensorType))
            throw new InvalidOperationException(
                $"the threshold rules changed from [{Describe(_alerters)}] to [{Describe(rules)}]. " +
                "Only threshold values can change while the hub runs: restart the hub to add, remove, reorder or retype a rule.");

        var changes = new List<string>();
        foreach (var (rule, alerter) in rules.Zip(_alerters))
        {
            if (rule.WarningThreshold == alerter.WarningThreshold && rule.CriticalThreshold == alerter.CriticalThreshold)
                continue;

            changes.Add(FormattableString.Invariant(
                $"{alerter.SensorType} warning {alerter.WarningThreshold} -> {rule.WarningThreshold}, critical {alerter.CriticalThreshold} -> {rule.CriticalThreshold}"));
            alerter.UpdateThresholds(rule.WarningThreshold, rule.CriticalThreshold); // already validated: cannot throw
        }

        if (changes.Count > 0)
            _report($"Thresholds reloaded: {string.Join("; ", changes)}.");

        static string Describe(List<ThresholdAlerter> alerters) => string.Join(", ", alerters.Select(a => a.SensorType));
    }
}
