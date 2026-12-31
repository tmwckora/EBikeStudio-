using EBike.Core.Protocol;
using EBike.Core.Transport;

namespace EBike.Core.Device;

/// <summary>
/// CAN link over a PEAK PCAN-USB channel. The drive streams 0x101..0x104 status
/// frames every 100 ms; the newest fault / HALL / wheel values are cached and
/// merged into a sample each time a 0x101 status frame arrives. Commands are
/// fire-and-forget 0x100 frames (the protocol defines no command acknowledgement).
/// </summary>
public sealed class CanDeviceLink : IDeviceLink
{
    private readonly PcanTransport _pcan;
    private readonly object _sync = new();

    private CancellationTokenSource? _cts;
    private Task? _rxTask;
    private long _tickOffset;
    private volatile bool _connected;

    private CanProtocol.Faults _faults;
    private CanProtocol.HallStatus? _hall;
    private CanProtocol.WheelStatus? _wheel;

    public CanDeviceLink(ushort channel = PcanTransportDefaultChannel)
    {
        _pcan = new PcanTransport(channel);
    }

    public const ushort PcanTransportDefaultChannel = 0x51;

    public string Name => $"CAN PCAN-USB（通道 0x{_pcan.Channel:X2} @ 500 kbit/s）";
    public bool IsConnected => _connected;

    public event Action<DeviceSample>? SampleReceived;
    public event Action<string>? Log;

    public Task ConnectAsync(CancellationToken ct = default)
    {
        if (_connected) return Task.CompletedTask;

        _pcan.Initialize();
        _tickOffset = Environment.TickCount64;
        _cts = new CancellationTokenSource();
        _rxTask = Task.Run(() => RxLoopAsync(_cts.Token));
        _connected = true;
        Log?.Invoke("PCAN 通道已開啟，等待狀態幀…");
        return Task.CompletedTask;
    }

    private async Task RxLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                bool any = false;
                while (_pcan.TryRead(out var frame))
                {
                    any = true;
                    Handle(frame);
                }
                if (!any) await Task.Delay(5, ct);
            }
        }
        catch (OperationCanceledException) { /* shutting down */ }
        catch (Exception ex)
        {
            Log?.Invoke("CAN 讀取錯誤：" + ex.Message);
        }
    }

    private void Handle(CanFrame frame)
    {
        if (CanProtocol.TryParseStatus(frame, out var status))
        {
            SampleReceived?.Invoke(BuildSample(status));
        }
        else if (CanProtocol.TryParseFaults(frame, out var faults))
        {
            lock (_sync) _faults = faults;
        }
        else if (CanProtocol.TryParseHall(frame, out var hall))
        {
            lock (_sync) _hall = hall;
        }
        else if (CanProtocol.TryParseWheel(frame, out var wheel))
        {
            lock (_sync) _wheel = wheel;
        }
    }

    private DeviceSample BuildSample(CanProtocol.Status s)
    {
        CanProtocol.Faults faults;
        CanProtocol.HallStatus? hall;
        CanProtocol.WheelStatus? wheel;
        lock (_sync)
        {
            faults = _faults;
            hall = _hall;
            wheel = _wheel;
        }

        return new DeviceSample
        {
            TickMs = Environment.TickCount64 - _tickOffset,
            State = s.State,
            Flags = s.Flags,
            MotorRpm = s.MotorRpm,
            EncoderRpm = s.EncoderRpm,
            WheelRpm = s.WheelRpm,
            SpeedKmh = hall?.SpeedKmh,
            Faults = faults.Current,
            FaultsOccurred = faults.Occurred,
            DistanceM = wheel?.DistanceM,
            WheelCircMm = wheel?.CircMm,
        };
    }

    public Task StartAsync(CancellationToken ct = default) => Send(CanProtocol.BuildStart());
    public Task StopAsync(CancellationToken ct = default) => Send(CanProtocol.BuildStop());
    public Task AckFaultAsync(CancellationToken ct = default) => Send(CanProtocol.BuildAckFault());

    public Task SetSpeedAsync(int rpm, ushort rampMs, CancellationToken ct = default)
        => Send(CanProtocol.BuildSetSpeed(rpm, rampMs));

    public Task SetWheelDiameterAsync(ushort mm, CancellationToken ct = default)
        => Send(CanProtocol.BuildSetWheelDia(mm));

    public Task SetWheelCircumferenceAsync(ushort mm, CancellationToken ct = default)
        => Send(CanProtocol.BuildSetWheelCirc(mm));

    private Task Send(CanFrame frame)
    {
        if (!_connected) throw new InvalidOperationException("CAN 尚未連線。");
        _pcan.Write(frame);
        return Task.CompletedTask;
    }

    public void Disconnect()
    {
        _connected = false;
        try { _cts?.Cancel(); } catch { /* ignore */ }
        try { _rxTask?.Wait(200); } catch { /* ignore */ }
        _cts?.Dispose();
        _cts = null;
        _pcan.Dispose();
    }

    public void Dispose() => Disconnect();
}