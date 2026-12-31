namespace EBike.Core.Device;

/// <summary>
/// A live connection to the drive over one physical port. Implementations raise
/// <see cref="SampleReceived"/> as monitoring data arrives and expose the basic
/// motion commands (start / stop / fault-ack / speed). CAN-only wheel settings
/// live on <see cref="CanDeviceLink"/>.
/// </summary>
public interface IDeviceLink : IDisposable
{
    string Name { get; }
    bool IsConnected { get; }

    event Action<DeviceSample>? SampleReceived;
    event Action<string>? Log;

    Task ConnectAsync(CancellationToken ct = default);
    void Disconnect();

    Task StartAsync(CancellationToken ct = default);
    Task StopAsync(CancellationToken ct = default);
    Task AckFaultAsync(CancellationToken ct = default);
    Task SetSpeedAsync(int rpm, ushort rampMs, CancellationToken ct = default);
}