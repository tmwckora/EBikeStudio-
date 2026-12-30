namespace EBike.Core;

/// <summary>One telemetry sample as produced by the t8 node.</summary>
public readonly record struct Telemetry(
    uint TickMs,
    short Rpm,
    short SpeedKmhX10,
    int Count,
    int LoadcellRaw,
    short AccelX,
    short AccelY,
    short AccelZ,
    sbyte Direction,
    byte Flags)
{
    public const byte FlagLoadcellValid = 0x01;
    public const byte FlagMoving = 0x02;

    /// <summary>QMA6100P is configured for ±4 g in sensor.c (RANGE = 0x02).</summary>
    public const double AccelLsbPerG = 8192.0;

    public double SpeedKmh => SpeedKmhX10 / 10.0;
    public bool LoadcellValid => (Flags & FlagLoadcellValid) != 0;
    public bool Moving => (Flags & FlagMoving) != 0;

    public double AccelXg => AccelX / AccelLsbPerG;
    public double AccelYg => AccelY / AccelLsbPerG;
    public double AccelZg => AccelZ / AccelLsbPerG;
}

/// <summary>
/// Anything that can deliver telemetry samples: the simulated generator now,
/// a serial (USART5) source later.
/// </summary>
public interface ITelemetrySource
{
    string Name { get; }
    bool IsRunning { get; }
    event Action<Telemetry>? TelemetryReceived;
    void Start();
    void Stop();
}

/// <summary>
/// Generates plausible e-bike telemetry so the UI can be built and tested without hardware.
/// </summary>
public sealed class SimulatedTelemetrySource : ITelemetrySource, IDisposable
{
    private readonly object _sync = new();
    private readonly int _periodMs;
    private System.Threading.Timer? _timer;
    private readonly System.Diagnostics.Stopwatch _clock = new();
    private double _count;
    private uint _tickOffset;
    private readonly Random _noise = new(1234);

    public SimulatedTelemetrySource(int periodMs = 50)
    {
        _periodMs = Math.Clamp(periodMs, 10, 2000);
    }

    public string Name => "模擬訊號";
    public bool IsRunning { get; private set; }
    public event Action<Telemetry>? TelemetryReceived;

    public void Start()
    {
        lock (_sync)
        {
            if (IsRunning) return;
            IsRunning = true;
            _clock.Restart();
            _count = 0;
            _tickOffset = (uint)Environment.TickCount;
            _timer = new System.Threading.Timer(OnTick, null, 0, _periodMs);
        }
    }

    public void Stop()
    {
        lock (_sync)
        {
            IsRunning = false;
            _timer?.Dispose();
            _timer = null;
            _clock.Stop();
        }
    }

    public void Dispose() => Stop();

    private void OnTick(object? _)
    {
        Telemetry sample;
        lock (_sync)
        {
            if (!IsRunning) return;
            sample = NextSample(_clock.Elapsed.TotalSeconds, _periodMs / 1000.0);
        }
        TelemetryReceived?.Invoke(sample);
    }

    private Telemetry NextSample(double t, double dt)
    {
        // Speed profile: 0 -> ~320 rpm with a slow sinusoidal "pedalling" envelope.
        double envelope = 0.5 - 0.5 * Math.Cos(2 * Math.PI * t / 16.0);
        double rpm = 320.0 * envelope * (0.85 + 0.15 * Math.Sin(2 * Math.PI * t / 3.0));
        rpm += (_noise.NextDouble() - 0.5) * 2.0;

        short rpmSigned = (short)Math.Round(rpm);
        double wheelCircMm = 1900.0;
        double kmh = rpm * wheelCircMm * 60.0 / 1_000_000.0;
        _count += (rpm / 60.0) * 120.0 * dt; // 30 slots x4 edges per rev

        // Load cell: pedalling force follows cadence, plus small noise.
        double load = 120_000.0 + 380_000.0 * envelope * Math.Sin(2 * Math.PI * t / 1.5);
        load += (_noise.NextDouble() - 0.5) * 1500.0;

        double ax = 0.10 * Math.Sin(2 * Math.PI * t / 4.0);
        double ay = 0.15 * Math.Cos(2 * Math.PI * t / 5.0);
        double az = 1.0 + 0.08 * Math.Sin(2 * Math.PI * t / 0.8);

        byte flags = Telemetry.FlagLoadcellValid;
        if (rpmSigned != 0) flags |= Telemetry.FlagMoving;

        return new Telemetry(
            TickMs: unchecked((uint)Environment.TickCount - _tickOffset),
            Rpm: rpmSigned,
            SpeedKmhX10: (short)Math.Round(kmh * 10.0),
            Count: (int)Math.Round(_count),
            LoadcellRaw: (int)Math.Round(load),
            AccelX: (short)Math.Round(ax * Telemetry.AccelLsbPerG),
            AccelY: (short)Math.Round(ay * Telemetry.AccelLsbPerG),
            AccelZ: (short)Math.Round(az * Telemetry.AccelLsbPerG),
            Direction: rpmSigned > 0 ? (sbyte)1 : (sbyte)0,
            Flags: flags);
    }
}
