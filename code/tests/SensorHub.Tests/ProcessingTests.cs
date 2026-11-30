using System.Globalization;
using SensorHub.Core;
using SensorHub.Processing;

namespace SensorHub.Tests;

public class ProcessingTests
{
    private static SensorReading Reading(double value, string unit = "C",
        SensorType type = SensorType.Temperature, string sensorId = "room-a") =>
        new()
        {
            SensorId = sensorId,
            Type = type,
            Value = value,
            Unit = unit,
            Timestamp = new DateTime(2026, 11, 19, 8, 0, 0, DateTimeKind.Utc),
        };

    [Fact]
    public void UnitConverter_ConvertsMatchingTypeAndUnit()
    {
        var result = new UnitConverter(SensorType.Temperature, "C", "F", 1.8, 32).Apply(Reading(100)).Single();

        Assert.Equal(212, result.Value, precision: 6);
        Assert.Equal("F", result.Unit);
        Assert.Equal("room-a", result.SensorId);
        Assert.Equal(SensorType.Temperature, result.Type);
        Assert.Equal(Reading(0).Timestamp, result.Timestamp);
    }

    [Fact]
    public void UnitConverter_LeavesOtherTypesAndUnitsUnchanged()
    {
        var converter = new UnitConverter(SensorType.Temperature, "C", "F", 1.8, 32);

        // A CO2 reading in ppm passes through even though a Temperature C->F
        // converter is configured, and so does a Temperature in another unit.
        var co2 = Reading(610, "ppm", SensorType.CO2);
        Assert.Same(co2, converter.Apply(co2).Single());

        var kelvin = Reading(294.15, "K");
        Assert.Same(kelvin, converter.Apply(kelvin).Single());
    }

    [Fact]
    public void Smoother_AveragesLastNValuesPerSensor()
    {
        var smoother = new MovingAverageSmoother(windowSize: 2);

        Assert.Equal(10, smoother.Apply(Reading(10)).Single().Value);
        Assert.Equal(15, smoother.Apply(Reading(20)).Single().Value);
        // A different sensor gets its own window and does not disturb room-a.
        Assert.Equal(100, smoother.Apply(Reading(100, sensorId: "room-b")).Single().Value);
        Assert.Equal(25, smoother.Apply(Reading(30)).Single().Value); // (20 + 30) / 2, 10 dropped
    }

    [Fact]
    public void Smoother_ReturnsNewInstanceWithCopiedProperties()
    {
        var input = Reading(21);
        input.Alerts.Add(new Alert { Severity = AlertSeverity.Warning, Message = "already there" });

        var result = new MovingAverageSmoother(3).Apply(input).Single();

        Assert.NotSame(input, result);
        Assert.Equal(21, result.Value);
        Assert.Equal(input.SensorId, result.SensorId);
        Assert.Equal(input.Type, result.Type);
        Assert.Equal(input.Unit, result.Unit);
        Assert.Equal(input.Timestamp, result.Timestamp);
        Assert.Same(input.Alerts, result.Alerts);
    }

    [Fact]
    public void Smoother_RejectsWindowBelowOne()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new MovingAverageSmoother(0));
    }

    [Theory]
    [InlineData(1001, AlertSeverity.Critical)]
    [InlineData(1000, AlertSeverity.Warning)] // exactly on critical: only above warning
    [InlineData(600, AlertSeverity.Warning)]
    [InlineData(400, null)] // exactly on the warning threshold is fine
    [InlineData(300, null)]
    public void ThresholdAlerter_AlertsAboveThresholds(double value, AlertSeverity? expectedSeverity)
    {
        var alerter = new ThresholdAlerter(SensorType.CO2, warningThreshold: 400, criticalThreshold: 1000);
        var reading = Reading(value, "ppm", SensorType.CO2);

        var result = alerter.Apply(reading).Single();

        Assert.Same(reading, result); // reading passes through unchanged
        Assert.Equal(value, result.Value);
        Assert.Equal(expectedSeverity is null ? 0 : 1, reading.Alerts.Count);
        if (expectedSeverity is not null)
            Assert.Equal(expectedSeverity, reading.Alerts.Single().Severity);
    }

    [Fact]
    public void ThresholdAlerter_RejectsWarningAboveCritical()
    {
        Assert.Throws<ArgumentException>(() =>
            new ThresholdAlerter(SensorType.Temperature, warningThreshold: 80, criticalThreshold: 70));
    }

    [Fact]
    public void ThresholdAlerter_IgnoresOtherSensorTypes()
    {
        var alerter = new ThresholdAlerter(SensorType.CO2, warningThreshold: 400, criticalThreshold: 1000);
        var reading = Reading(5000, "C", SensorType.Temperature); // way above any CO2 threshold

        var result = alerter.Apply(reading).Single();

        Assert.Same(reading, result);
        Assert.Empty(reading.Alerts);
    }

    [Fact]
    public void ThresholdAlerter_MessageIsCultureInvariant()
    {
        var original = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("nb-NO");
        try
        {
            var reading = Reading(26.25);
            new ThresholdAlerter(SensorType.Temperature, warningThreshold: 25, criticalThreshold: 25.5)
                .Apply(reading);

            Assert.Equal("room-a Temperature 26.25 C is above critical 25.5", reading.Alerts.Single().Message);
            Assert.Equal(AlertSeverity.Critical, reading.Alerts.Single().Severity);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public void ThresholdAlerter_ExposesItsRule()
    {
        var alerter = new ThresholdAlerter(SensorType.CO2, warningThreshold: 400, criticalThreshold: 1000);

        Assert.Equal(SensorType.CO2, alerter.SensorType);
        Assert.Equal(400, alerter.WarningThreshold);
        Assert.Equal(1000, alerter.CriticalThreshold);
    }

    [Fact]
    public void ThresholdAlerter_UsesNewThresholdsAfterUpdate()
    {
        var alerter = new ThresholdAlerter(SensorType.CO2, warningThreshold: 400, criticalThreshold: 1000);
        var before = Reading(600, "ppm", SensorType.CO2);
        alerter.Apply(before);
        Assert.Equal(AlertSeverity.Warning, Assert.Single(before.Alerts).Severity);

        // Raised above 600: the same value no longer alerts.
        alerter.UpdateThresholds(warningThreshold: 700, criticalThreshold: 1000);
        var raised = Reading(600, "ppm", SensorType.CO2);
        alerter.Apply(raised);
        Assert.Empty(raised.Alerts);

        // Lowered below 600: now critical, and the message names the new threshold.
        alerter.UpdateThresholds(warningThreshold: 300, criticalThreshold: 500);
        var lowered = Reading(600, "ppm", SensorType.CO2);
        alerter.Apply(lowered);
        var alert = Assert.Single(lowered.Alerts);
        Assert.Equal(AlertSeverity.Critical, alert.Severity);
        Assert.EndsWith("is above critical 500", alert.Message);
        Assert.Equal(300, alerter.WarningThreshold);
        Assert.Equal(500, alerter.CriticalThreshold);
    }

    [Fact]
    public void ThresholdAlerter_UpdateRejectsWarningAboveCritical_AndKeepsValues()
    {
        var alerter = new ThresholdAlerter(SensorType.CO2, warningThreshold: 400, criticalThreshold: 1000);

        Assert.Throws<ArgumentException>(() => alerter.UpdateThresholds(warningThreshold: 900, criticalThreshold: 800));

        Assert.Equal(400, alerter.WarningThreshold);
        Assert.Equal(1000, alerter.CriticalThreshold);
    }

    [Fact]
    public void Chain_ExposesStepsInOrder()
    {
        var converter = new UnitConverter(SensorType.Temperature, "C", "F", 1.8, 32);
        var alerter = new ThresholdAlerter(SensorType.Temperature, warningThreshold: 80, criticalThreshold: 90);
        var chain = new TransformationChain();
        chain.Add(converter);
        chain.Add(alerter);

        Assert.Equal<ITransformation>([converter, alerter], chain.Steps);
    }

    [Fact]
    public void Chain_RunsStepsInOrderAndCollectsAlerts()
    {
        // Convert to F first, then alert above 80 F: 30 C = 86 F -> Warning.
        var chain = new TransformationChain();
        chain.Add(new UnitConverter(SensorType.Temperature, "C", "F", 1.8, 32));
        chain.Add(new ThresholdAlerter(SensorType.Temperature, warningThreshold: 80, criticalThreshold: 90));

        var reading = chain.Apply(Reading(30)).Single();

        Assert.Equal(86, reading.Value, precision: 6);
        Assert.Equal("F", reading.Unit);
        var alert = Assert.Single(reading.Alerts);
        Assert.Equal(AlertSeverity.Warning, alert.Severity);
    }

    [Fact]
    public void Aggregator_AddsAverageOfLatestValuePerSensor()
    {
        var aggregator = new SensorAggregator(SensorType.Temperature, "all-rooms");

        var first = aggregator.Apply(Reading(20));
        Assert.Equal(20, first[1].Value); // only room-a seen so far
        aggregator.Apply(Reading(30, sensorId: "sim-01"));
        var readings = aggregator.Apply(Reading(22)); // room-a's 22 replaces its 20

        Assert.Equal(["room-a", "all-rooms"], readings.Select(r => r.SensorId));
        Assert.Equal(22, readings[0].Value); // the original passes through
        Assert.Equal(26, readings[1].Value); // (22 + 30) / 2
        Assert.Equal(SensorType.Temperature, readings[1].Type);
        Assert.Equal("C", readings[1].Unit);
    }

    [Fact]
    public void Aggregator_LeavesOtherTypesAndItsOwnOutputAlone()
    {
        var aggregator = new SensorAggregator(SensorType.Temperature, "all-rooms");
        var co2 = Reading(610, "ppm", SensorType.CO2);
        var own = Reading(99, sensorId: "all-rooms");

        Assert.Same(co2, aggregator.Apply(co2).Single());
        Assert.Same(own, aggregator.Apply(own).Single());
        Assert.Equal(20, aggregator.Apply(Reading(20))[1].Value); // 99 was not remembered
    }

    [Fact]
    public void Aggregator_OnlyAveragesSensorsWithTheSameUnit()
    {
        var aggregator = new SensorAggregator(SensorType.Temperature, "all-rooms");
        aggregator.Apply(Reading(80, "F", sensorId: "sim-01"));

        Assert.Equal(20, aggregator.Apply(Reading(20, "C"))[1].Value);
    }

    [Fact]
    public void Aggregator_AverageGetsItsOwnAlertsFromLaterSteps()
    {
        var chain = new TransformationChain();
        chain.Add(new SensorAggregator(SensorType.Temperature, "all-rooms"));
        chain.Add(new ThresholdAlerter(SensorType.Temperature, warningThreshold: 25, criticalThreshold: 30));
        chain.Apply(Reading(20, sensorId: "sim-01"));

        var readings = chain.Apply(Reading(31)); // room-a critical, average 25.5 warning

        Assert.Equal(AlertSeverity.Critical, readings[0].Alerts.Single().Severity);
        Assert.Equal(AlertSeverity.Warning, readings[1].Alerts.Single().Severity);
    }

    [Fact]
    public void Chain_WithNoStepsReturnsReadingUnchanged()
    {
        var input = Reading(21);
        var reading = new TransformationChain().Apply(input).Single();

        Assert.Same(input, reading);
        Assert.Empty(reading.Alerts);
    }

    [Fact]
    public void Chain_ReadingsAddedByAStepGoThroughTheLaterSteps()
    {
        var chain = new TransformationChain();
        chain.Add(new AddsACopy());
        chain.Add(new ThresholdAlerter(SensorType.Temperature, warningThreshold: 25, criticalThreshold: 30));

        var readings = chain.Apply(Reading(26));

        Assert.Equal(["room-a", "copy"], readings.Select(r => r.SensorId));
        Assert.All(readings, r => Assert.Single(r.Alerts));
    }

    // Keeps the reading and adds a second one, like an aggregator would.
    private sealed class AddsACopy : ITransformation
    {
        public IReadOnlyList<SensorReading> Apply(SensorReading reading) =>
            [reading, Reading(reading.Value, reading.Unit, reading.Type, sensorId: "copy")];
    }
}
