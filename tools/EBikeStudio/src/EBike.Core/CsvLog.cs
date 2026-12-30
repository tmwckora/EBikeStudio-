using System.Globalization;

namespace EBike.Core;

/// <summary>A telemetry sample positioned on the recording timeline (seconds).</summary>
public readonly record struct TelemetrySample(double TimeSeconds, Telemetry Telemetry);

/// <summary>Appends telemetry rows to a CSV file while recording is active.</summary>
public sealed class CsvRecorder : IDisposable
{
    public const string Header = "time_s,tick_ms,rpm,speed_kmh_x10,count,dir,loadcell_raw,accel_x,accel_y,accel_z,flags";

    private readonly StreamWriter _writer;

    public string FilePath { get; }

    public CsvRecorder(string filePath)
    {
        FilePath = filePath;
        _writer = new StreamWriter(filePath, append: false, System.Text.Encoding.UTF8);
        _writer.WriteLine(Header);
    }

    public void Write(TelemetrySample sample)
    {
        _writer.WriteLine(FormatRow(sample));
    }

    public static string FormatRow(TelemetrySample sample)
    {
        var t = sample.Telemetry;
        var c = CultureInfo.InvariantCulture;
        return string.Create(c,
            $"{sample.TimeSeconds:0.000},{t.TickMs},{t.Rpm},{t.SpeedKmhX10},{t.Count},{t.Direction},{t.LoadcellRaw},{t.AccelX},{t.AccelY},{t.AccelZ},{t.Flags}");
    }

    public void Dispose()
    {
        _writer.Flush();
        _writer.Dispose();
    }
}

public static class CsvLog
{
    /// <summary>Reads a CSV written by <see cref="CsvRecorder"/>. Malformed rows are skipped.</summary>
    public static List<TelemetrySample> Read(string path)
    {
        var result = new List<TelemetrySample>();
        var c = CultureInfo.InvariantCulture;

        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith("time_s", StringComparison.Ordinal))
            {
                continue;
            }

            var f = line.Split(',');
            if (f.Length < 11) continue;

            try
            {
                result.Add(new TelemetrySample(
                    TimeSeconds: double.Parse(f[0], c),
                    Telemetry: new Telemetry(
                        TickMs: uint.Parse(f[1], c),
                        Rpm: short.Parse(f[2], c),
                        SpeedKmhX10: short.Parse(f[3], c),
                        Count: int.Parse(f[4], c),
                        LoadcellRaw: int.Parse(f[6], c),
                        AccelX: short.Parse(f[7], c),
                        AccelY: short.Parse(f[8], c),
                        AccelZ: short.Parse(f[9], c),
                        Direction: sbyte.Parse(f[5], c),
                        Flags: byte.Parse(f[10], c))));
            }
            catch (FormatException)
            {
                // skip corrupt row
            }
            catch (OverflowException)
            {
                // skip corrupt row
            }
        }

        return result;
    }
}
