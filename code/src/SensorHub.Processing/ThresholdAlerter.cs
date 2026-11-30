using System.Globalization;
using SensorHub.Core;

namespace SensorHub.Processing;

/// <summary>Raises an alert when a reading of <c>sensorType</c> goes above
/// <c>warningThreshold</c>, or a critical alert above <c>criticalThreshold</c>.
/// The reading itself passes through unchanged. Thresholds are compared to
/// the value as it is at this point in the chain, so place this step after
/// any unit conversion and use thresholds in the converted unit.
/// The thresholds can be changed while the hub runs (<see cref="UpdateThresholds"/>).</summary>
public sealed class ThresholdAlerter : ITransformation
{
    /// <summary>Both thresholds in one immutable object: an update replaces the
    /// whole object in one step, so a reading checked on another thread never
    /// sees the new warning together with the old critical.</summary>
    private sealed record Limits(double Warning, double Critical);

    private readonly SensorType _sensorType;
    private volatile Limits _limits;

    public ThresholdAlerter(SensorType sensorType, double warningThreshold, double criticalThreshold)
    {
        _sensorType = sensorType;
        _limits = CheckedLimits(warningThreshold, criticalThreshold);
    }

    public SensorType SensorType => _sensorType;

    public double WarningThreshold => _limits.Warning;

    public double CriticalThreshold => _limits.Critical;

    /// <summary>Replaces both thresholds; the next reading uses the new values.
    /// Throws <see cref="ArgumentException"/> and keeps the current values if
    /// <paramref name="warningThreshold"/> is greater than <paramref name="criticalThreshold"/>.</summary>
    public void UpdateThresholds(double warningThreshold, double criticalThreshold) =>
        _limits = CheckedLimits(warningThreshold, criticalThreshold);

    public IReadOnlyList<SensorReading> Apply(SensorReading reading)
    {
        if (reading.Type != _sensorType) return [reading];

        var limits = _limits; // read once: both values come from the same update
        if (reading.Value > limits.Critical)
        {
            reading.Alerts.Add(MakeAlert(AlertSeverity.Critical, limits.Critical));
        }
        else if (reading.Value > limits.Warning)
        {
            reading.Alerts.Add(MakeAlert(AlertSeverity.Warning, limits.Warning));
        }

        return [reading];

        // Invariant culture so "25.5" never becomes "25,5" on a Norwegian machine.
        Alert MakeAlert(AlertSeverity severity, double threshold)
        {
            var level = severity.ToString().ToLowerInvariant();
            return new Alert
            {
                Severity = severity,
                Timestamp = DateTime.UtcNow,
                Message = FormattableString.Invariant(
                    $"{reading.SensorId} {reading.Type} {reading.Value:0.##} {reading.Unit} is above {level} {threshold:0.##}"),
            };
        }
    }

    private static Limits CheckedLimits(double warningThreshold, double criticalThreshold)
    {
        if (warningThreshold > criticalThreshold)
            throw new ArgumentException(string.Create(CultureInfo.InvariantCulture,
                $"warningThreshold ({warningThreshold}) must not be greater than criticalThreshold ({criticalThreshold})."));
        return new Limits(warningThreshold, criticalThreshold);
    }
}
