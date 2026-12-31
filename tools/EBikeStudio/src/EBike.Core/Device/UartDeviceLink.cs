using System.Buffers.Binary;
using EBike.Core.Protocol;
using EBike.Core.Transport;

namespace EBike.Core.Device;

/// <summary>
/// UART link implementing the controller side of ASPEP + MCP. On connect it performs
/// the BEACON / PING handshake, then polls a fixed register set each cycle to build
/// monitoring samples. Motion commands are sent as MCP execution / set frames and
/// acknowledged by the firmware's trailing status byte.
/// </summary>
public sealed class UartDeviceLink : IDeviceLink
{
    private readonly SerialTransport _serial;
    private readonly AspepFrameParser _parser = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly object _sync = new();

    private CancellationTokenSource? _cts;
    private Task? _rxTask;
    private Task? _pollTask;

    private TaskCompletionSource? _beaconTcs;
    private TaskCompletionSource? _pingTcs;
    private TaskCompletionSource<byte[]>? _pendingSync;

    private long _tickOffset;
    private volatile bool _connected;

    public int PollPeriodMs { get; set; } = 100;
    public TimeSpan ResponseTimeout { get; set; } = TimeSpan.FromMilliseconds(1000);

    public UartDeviceLink(string portName)
    {
        _serial = new SerialTransport(portName);
    }

    public string Name => $"UART ASPEP（{_serial.PortName} @ {SerialTransport.BaudRate}）";
    public bool IsConnected => _connected;

    public event Action<DeviceSample>? SampleReceived;
    public event Action<string>? Log;

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        if (_connected) return;

        _serial.Open();
        _tickOffset = Environment.TickCount64;
        _cts = new CancellationTokenSource();
        _rxTask = Task.Run(() => RxLoopAsync(_cts.Token));

        try
        {
            await HandshakeAsync(_cts.Token);
        }
        catch
        {
            Disconnect();
            throw;
        }

        _connected = true;
        Log?.Invoke("ASPEP 已連線");
        _pollTask = Task.Run(() => PollLoopAsync(_cts.Token));
    }

    private async Task HandshakeAsync(CancellationToken ct)
    {
        // BEACON: the performer answers with its matched capabilities.
        bool beaconOk = false;
        for (int attempt = 0; attempt < 6 && !beaconOk; attempt++)
        {
            var tcs = NewSignal();
            lock (_sync) _beaconTcs = tcs;
            WriteRaw(Aspep.BuildBeacon());
            beaconOk = await WaitSignal(tcs, TimeSpan.FromMilliseconds(400), ct);
        }
        if (!beaconOk) throw new TimeoutException("未收到韌體 BEACON 回應（請確認 UART 接線與鮑率 921600）。");

        // PING: moves the performer from CONFIGURED to CONNECTED.
        bool pingOk = false;
        for (int attempt = 0; attempt < 4 && !pingOk; attempt++)
        {
            var tcs = NewSignal();
            lock (_sync) _pingTcs = tcs;
            WriteRaw(Aspep.BuildPing(0));
            pingOk = await WaitSignal(tcs, TimeSpan.FromMilliseconds(500), ct);
        }
        if (!pingOk) throw new TimeoutException("未收到韌體 PING 回應，ASPEP 連線失败。");
    }

    private async Task RxLoopAsync(CancellationToken ct)
    {
        var buf = new byte[1024];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                int n = _serial.Read(buf, 0, buf.Length);
                if (n > 0)
                {
                    _parser.Push(buf.AsSpan(0, n));
                    while (_parser.TryRead(out var frame)) Dispatch(frame);
                }
                else
                {
                    await Task.Delay(2, ct);
                }
            }
        }
        catch (OperationCanceledException) { /* shutting down */ }
        catch (Exception ex)
        {
            Log?.Invoke("UART 讀取錯誤：" + ex.Message);
        }
    }

    private void Dispatch(AspepFrame frame)
    {
        switch (frame.Type)
        {
            case Aspep.TypeBeacon:
                lock (_sync) _beaconTcs?.TrySetResult();
                break;
            case Aspep.TypePing:
                lock (_sync) _pingTcs?.TrySetResult();
                break;
            case Aspep.TypeSync:
                lock (_sync) _pendingSync?.TrySetResult(frame.Payload);
                break;
            case Aspep.TypeNack:
                Log?.Invoke("收到 ASPEP NACK");
                lock (_sync) _pendingSync?.TrySetException(new IOException("ASPEP NACK"));
                break;
            default:
                Log?.Invoke($"收到未預期的 ASPEP 封包型別 0x{frame.Type:X}");
                break;
        }
    }

    private async Task PollLoopAsync(CancellationToken ct)
    {
        var request = Mcp.BuildGet(UartPollSet.Ids);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var reply = await SendMcpAsync(request, ct);
                var data = Mcp.ParseGetReply(reply, UartPollSet.Sizes);
                if (data is not null)
                {
                    SampleReceived?.Invoke(ParseSample(data));
                }
                else
                {
                    Log?.Invoke("MCP 回應格式或狀態錯誤");
                }
            }
            catch (OperationCanceledException) { break; }
            catch (TimeoutException) { Log?.Invoke("輪詢逾時"); }
            catch (Exception ex) { Log?.Invoke("輪詢錯誤：" + ex.Message); }

            try { await Task.Delay(PollPeriodMs, ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    private DeviceSample ParseSample(byte[] d)
    {
        // Layout follows UartPollSet.Sizes = {1,4,2,2,4,2}.
        byte state = d[0];
        int speedMeas = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(1));
        ushort busV = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(5));
        short tempC = BinaryPrimitives.ReadInt16LittleEndian(d.AsSpan(7));
        uint faults = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(9));
        short encRaw = BinaryPrimitives.ReadInt16LittleEndian(d.AsSpan(13));

        byte flags = 0;
        if (state == 6) flags |= 0x01;          // RUN
        if (faults != 0) flags |= 0x02;         // fault active

        return new DeviceSample
        {
            TickMs = Environment.TickCount64 - _tickOffset,
            State = state,
            MotorRpm = speedMeas,               // MC_REG_SPEED_MEAS is already rpm
            EncoderRpm = encRaw * 6.0,          // MC_REG_ENCODER_SPEED is rpm/6
            BusVoltageV = busV,
            TempC = tempC,
            Faults = faults,
            Flags = flags,
        };
    }

    private async Task<byte[]> SendMcpAsync(byte[] mcpFrame, CancellationToken ct)
    {
        await _sendLock.WaitAsync(ct);
        try
        {
            var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_sync) _pendingSync = tcs;

            var data = Aspep.BuildData(mcpFrame);
            _serial.Write(data, 0, data.Length);

            var done = await Task.WhenAny(tcs.Task, Task.Delay(ResponseTimeout, ct));
            if (done != tcs.Task) throw new TimeoutException("MCP 回應逾時");
            return await tcs.Task;
        }
        finally
        {
            lock (_sync) _pendingSync = null;
            _sendLock.Release();
        }
    }

    private async Task ExecAsync(ushort command, CancellationToken ct)
    {
        var reply = await SendMcpAsync(Mcp.BuildExec(command), ct);
        byte status = Mcp.StatusOf(reply);
        if (status != Mcp.CmdOk) throw new InvalidOperationException(Mcp.ErrorText(status));
    }

    public Task StartAsync(CancellationToken ct = default) => ExecAsync(Mcp.StartMotor, ct);
    public Task StopAsync(CancellationToken ct = default) => ExecAsync(Mcp.StopMotor, ct);
    public Task AckFaultAsync(CancellationToken ct = default) => ExecAsync(Mcp.FaultAck, ct);

    public async Task SetSpeedAsync(int rpm, ushort rampMs, CancellationToken ct = default)
    {
        var reply = await SendMcpAsync(Mcp.BuildSetSpeedRamp(rpm, rampMs), ct);
        byte status = Mcp.StatusOf(reply);
        if (status != Mcp.CmdOk) throw new InvalidOperationException(Mcp.ErrorText(status));
    }

    private void WriteRaw(byte[] data) => _serial.Write(data, 0, data.Length);

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static async Task<bool> WaitSignal(TaskCompletionSource tcs, TimeSpan timeout, CancellationToken ct)
    {
        var done = await Task.WhenAny(tcs.Task, Task.Delay(timeout, ct));
        return done == tcs.Task;
    }

    public void Disconnect()
    {
        _connected = false;
        try { _cts?.Cancel(); } catch { /* ignore */ }
        try { _rxTask?.Wait(200); } catch { /* ignore */ }
        try { _pollTask?.Wait(200); } catch { /* ignore */ }
        _cts?.Dispose();
        _cts = null;
        _serial.Close();
    }

    public void Dispose()
    {
        Disconnect();
        _serial.Dispose();
        _sendLock.Dispose();
    }
}