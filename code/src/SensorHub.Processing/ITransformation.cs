using SensorHub.Core;

namespace SensorHub.Processing;

/// <summary>One step of the transformation chain.</summary>
public interface ITransformation
{
    /// <summary>Returns the readings that continue down the chain: usually just
    /// the (possibly changed) reading, but a step may add new ones, e.g. an
    /// aggregate of several sensors. A step that detects a problem adds an
    /// <see cref="Alert"/> to <c>reading.Alerts</c>.</summary>
    IReadOnlyList<SensorReading> Apply(SensorReading reading);
}
