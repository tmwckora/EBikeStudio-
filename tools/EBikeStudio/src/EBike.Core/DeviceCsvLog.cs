using System.Globalization;

namespace EBike.Core;

/// <summary>
/// Appends hardware monitoring samples to a CSV file. A single superset header is
/// used for both UART and CAN modes; columns a mode does not produce are left empty.
/// </summary>
public sealed class DeviceCsvRecorder : IDisposable
{
    public const string Header =
        "time_s,tick_ms,state,motor_rpm,encoder_rpm,wheel_rpm,speed_kmh,bus_v,temp_c,faults,faults_occurred,distance_m,wheel_circ_mm,flags";

    private readonly StreamWriter _writer;

    public string FilePath { get; }

    public DeviceCsvRecorder(string filePath)
    {
        FilePath = filePath;
        _writer = new StreamWriter(filePath, append: false, System.Text.Encoding.UTF8);
        _writer.WriteLine(Header);
    }

    public void Write(double timeSeconds, DeviceSample s) => _writer.WriteLine(FormatRow(timeSeconds, s));

    public static string FormatRow(double timeSeconds, DeviceSample s)
    {
        var c = CultureInfo.InvariantCulture;
        return string.Create(c,
            $"{timeSeconds:0.000},{s.TickMs},{s.State},{Num(s.MotorRpm)},{Num(s.EncoderRpm)},{Num(s.WheelRpm)},{Num(s.SpeedKmh)},{Num(s.BusVoltageV)},{Num(s.TempC)},{s.Faults},{s.FaultsOccurred},{Opt(s.DistanceM)},{Opt(s.WheelCircMm)},{s.Flags}");
    }

    private static string Num(double? v) => v.HasValue ? v.Value.ToString("0.###", CultureInfo.InvariantCulture) : "";
    private static string Opt(uint? v) => v.HasValue ? v.Value.ToString(CultureInfo.InvariantCulture) : "";
    private static string Opt(ushort? v) => v.HasValue ? v.Value.ToString(CultureInfo.InvariantCulture) : "";

    public void Dispose()
    {
        _writer.Flush();
        _writer.Dispose();
    }
}