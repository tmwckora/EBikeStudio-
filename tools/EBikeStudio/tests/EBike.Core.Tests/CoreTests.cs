using EBike.Core;
using Xunit;

namespace EBike.Core.Tests;

public class ParamsTests
{
    [Fact]
    public void Catalog_IdsAndKeysAreUnique()
    {
        var all = ParamCatalog.All;
        Assert.NotEmpty(all);
        Assert.Equal(all.Count, all.Select(d => d.Id).Distinct().Count());
        Assert.Equal(all.Count, all.Select(d => d.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void Catalog_DefaultsAreInRange()
    {
        foreach (var def in ParamCatalog.All)
        {
            Assert.True(def.InRange(def.Default), $"{def.Key} default out of range");
            Assert.True(def.Scale > 0);
        }
    }

    [Fact]
    public void Find_ResolvesByIdAndKey()
    {
        foreach (var def in ParamCatalog.All)
        {
            Assert.Same(def, ParamCatalog.Find(def.Id));
            Assert.Same(def, ParamCatalog.FindByKey(def.Key));
            Assert.Same(def, ParamCatalog.FindByKey(def.Key.ToUpperInvariant()));
        }
        Assert.Null(ParamCatalog.FindByKey("nope"));
    }

    [Fact]
    public void Scaling_ConvertsBothWays()
    {
        var def = ParamCatalog.Find(ParamId.LoadcellScaleX100)!;
        Assert.Equal(123.45, def.ToEngineering(12345), 6);
        Assert.Equal(12345, def.FromEngineering(123.45));
        Assert.Equal("123.45", def.FormatRaw(12345));
    }

    [Fact]
    public void InRange_ChecksBounds()
    {
        var def = ParamCatalog.Find(ParamId.WheelCircMm)!;
        Assert.True(def.InRange(def.Min));
        Assert.True(def.InRange(def.Max));
        Assert.False(def.InRange(def.Min - 1));
        Assert.False(def.InRange(def.Max + 1));
    }
}

public class TelemetryTests
{
    [Fact]
    public void DerivedValues_UseDocumentedScaling()
    {
        var t = new Telemetry(
            TickMs: 1000, Rpm: 300, SpeedKmhX10: 342, Count: 10, LoadcellRaw: 500_000,
            AccelX: 819, AccelY: -1638, AccelZ: 8192,
            Direction: 1, Flags: Telemetry.FlagLoadcellValid | Telemetry.FlagMoving);

        Assert.Equal(34.2, t.SpeedKmh, 6);
        // LSB values are integers, so allow one LSB of rounding (~1.2e-4 g).
        Assert.Equal(0.1, t.AccelXg, 4);
        Assert.Equal(-0.2, t.AccelYg, 4);
        Assert.Equal(1.0, t.AccelZg, 6);
        Assert.True(t.LoadcellValid);
        Assert.True(t.Moving);
    }

    [Fact]
    public void SimulatedSource_EmitsSamplesAndStopsCleanly()
    {
        using var sim = new SimulatedTelemetrySource(10);
        var gate = new ManualResetEventSlim(false);
        int count = 0;

        sim.TelemetryReceived += _ =>
        {
            if (Interlocked.Increment(ref count) >= 3) gate.Set();
        };

        Assert.False(sim.IsRunning);
        sim.Start();
        Assert.True(sim.IsRunning);

        Assert.True(gate.Wait(TimeSpan.FromSeconds(3)), "simulated source produced no samples");

        sim.Stop();
        Assert.False(sim.IsRunning);
    }
}

public class CsvTests
{
    [Fact]
    public void RecorderAndReader_RoundTrip()
    {
        string path = Path.Combine(Path.GetTempPath(), $"ebike_test_{Guid.NewGuid():N}.csv");
        try
        {
            var samples = new[]
            {
                new TelemetrySample(0.0, Make(0, 0, 120_000)),
                new TelemetrySample(0.05, Make(1, 300, 500_000)),
                new TelemetrySample(1.25, Make(2, -150, -42_000)),
            };

            using (var rec = new CsvRecorder(path))
            {
                foreach (var s in samples) rec.Write(s);
            }

            var read = CsvLog.Read(path);
            Assert.Equal(samples.Length, read.Count);
            for (int i = 0; i < samples.Length; i++)
            {
                Assert.Equal(samples[i].TimeSeconds, read[i].TimeSeconds, 3);
                Assert.Equal(samples[i].Telemetry, read[i].Telemetry);
            }
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void Reader_SkipsMalformedRows()
    {
        string path = Path.Combine(Path.GetTempPath(), $"ebike_test_{Guid.NewGuid():N}.csv");
        try
        {
            File.WriteAllLines(path, new[]
            {
                CsvRecorder.Header,
                "0.000,100,300,342,10,1,500000,819,-1638,8192,3",
                "garbage",
                "not,a,valid,row",
                "",
                "0.050,150,320,365,20,1,510000,800,-1000,8000,3",
            });

            var read = CsvLog.Read(path);
            Assert.Equal(2, read.Count);
            Assert.Equal(300, read[0].Telemetry.Rpm);
            Assert.Equal(320, read[1].Telemetry.Rpm);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private static Telemetry Make(uint tick, short rpm, int loadcell) => new(
        TickMs: tick, Rpm: rpm, SpeedKmhX10: (short)(rpm * 1.1),
        Count: rpm * 2, LoadcellRaw: loadcell,
        AccelX: 100, AccelY: -200, AccelZ: 8192,
        Direction: (sbyte)(rpm >= 0 ? 1 : -1),
        Flags: (byte)(Telemetry.FlagLoadcellValid | (rpm != 0 ? Telemetry.FlagMoving : 0)));
}
