using SensorHub.Core;

namespace SensorHub.Processing;

/// <summary>Runs the configured transformations in order on each reading.</summary>
public sealed class TransformationChain : ITransformation
{
    private readonly List<ITransformation> _steps = [];

    /// <summary>The steps, in the order they run (read-only).</summary>
    public IReadOnlyList<ITransformation> Steps => _steps.AsReadOnly();

    /// <summary>Adds a step at the end of the chain.</summary>
    public void Add(ITransformation step) => _steps.Add(step);

    /// <summary>Each step is applied to every reading the previous step
    /// returned, so readings added by a step also go through the later steps.</summary>
    public IReadOnlyList<SensorReading> Apply(SensorReading reading)
    {
        IReadOnlyList<SensorReading> readings = [reading];
        foreach (var step in _steps)
            readings = readings.SelectMany(step.Apply).ToList();
        return readings;
    }
}
