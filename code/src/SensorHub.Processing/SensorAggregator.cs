using SensorHub.Core;

namespace SensorHub.Processing;

/// <summary>Combines readings of <c>sensorType</c> from several sensors: keeps
/// the latest value of each sensor and, next to every such reading, adds a
/// reading <c>sensorId</c> (e.g. "all-rooms") holding the average of those
/// latest values. The original reading passes through unchanged. Only sensors
/// whose latest value has the same unit as the incoming reading are averaged,
/// so place this step after any unit conversion.</summary>
public sealed class SensorAggregator : ITransformation
{
    private readonly SensorType _sensorType;
    private readonly string _sensorId;
    private readonly Dictionary<string, SensorReading> _latest = new();

    public SensorAggregator(SensorType sensorType, string sensorId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sensorId);
        _sensorType = sensorType;
        _sensorId = sensorId;
    }

    public IReadOnlyList<SensorReading> Apply(SensorReading reading)
    {
        // Our own output must not be averaged into the next average.
        if (reading.Type != _sensorType || reading.SensorId == _sensorId)
            return [reading];

        _latest[reading.SensorId] = reading;
        var average = _latest.Values
            .Where(r => string.Equals(r.Unit, reading.Unit, StringComparison.OrdinalIgnoreCase))
            .Average(r => r.Value);

        return
        [
            reading,
            new SensorReading
            {
                SensorId = _sensorId,
                Type = reading.Type,
                Value = average,
                Unit = reading.Unit,
                Timestamp = reading.Timestamp,
            },
        ];
    }
}
