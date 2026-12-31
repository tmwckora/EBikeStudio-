using System.IO.Ports;

namespace EBike.Core.Transport;

/// <summary>
/// A thin wrapper over <see cref="SerialPort"/> for the ASPEP UART link.
/// The firmware runs USART3 at 921600 baud, 8N1 (see usart.c / t8 USART_SPEED).
/// Reads are non-blocking: <see cref="Read"/> returns whatever bytes are already
/// buffered (0 when none), so the link can poll in a loop without stalling.
/// </summary>
public sealed class SerialTransport : IDisposable
{
    public const int BaudRate = 921600;

    private readonly SerialPort _port;

    public SerialTransport(string portName)
    {
        _port = new SerialPort(portName, BaudRate, Parity.None, 8, StopBits.One)
        {
            ReadTimeout = 50,
            WriteTimeout = 500,
            Handshake = Handshake.None,
            DtrEnable = false,
            RtsEnable = false,
        };
    }

    public string PortName => _port.PortName;
    public bool IsOpen => _port.IsOpen;

    public static string[] GetPortNames() => SerialPort.GetPortNames();

    public void Open()
    {
        if (!_port.IsOpen) _port.Open();
        _port.DiscardInBuffer();
        _port.DiscardOutBuffer();
    }

    public void Close()
    {
        if (_port.IsOpen) _port.Close();
    }

    public void Write(byte[] buffer, int offset, int count) => _port.Write(buffer, offset, count);

    /// <summary>Reads up to <paramref name="count"/> buffered bytes; returns 0 when none await.</summary>
    public int Read(byte[] buffer, int offset, int count)
    {
        int available = _port.BytesToRead;
        if (available <= 0) return 0;
        int n = Math.Min(available, count);
        return _port.Read(buffer, offset, n);
    }

    public void Dispose()
    {
        try { Close(); } catch { /* ignore */ }
        _port.Dispose();
    }
}