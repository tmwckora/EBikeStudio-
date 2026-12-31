using System.Runtime.InteropServices;
using System.Text;
using EBike.Core.Protocol;

namespace EBike.Core.Transport;

/// <summary>
/// P/Invoke bindings for PEAK's PCAN-Basic API (PCANBasic.dll). The driver ships
/// with the PCAN-USB adapter; no managed NuGet package is required. Only the
/// handful of functions needed for a classic-CAN link are bound here.
/// </summary>
internal static class PcanNative
{
    public const ushort PcanUsbBus1 = 0x51;
    public const ushort PcanBaud500K = 0x001C;
    public const byte PcanMessageStandard = 0x00;

    public const uint PcanErrorOk = 0x00000;
    public const uint PcanErrorQrcvEmpty = 0x00020;
    public const ushort PcanLanguageEnglish = 0x09;

    [StructLayout(LayoutKind.Sequential)]
    public struct TPCANMsg
    {
        public uint ID;
        public byte MSGTYPE;
        public byte LEN;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
        public byte[] DATA;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct TPCANTimestamp
    {
        public uint millis;
        public ushort millis_overflow;
        public ushort micros;
    }

    private const string Dll = "PCANBasic.dll";

    [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
    public static extern uint CAN_Initialize(ushort Channel, ushort Baudrate, byte HwType, uint IOPort, ushort Interrupt);

    [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
    public static extern uint CAN_Uninitialize(ushort Channel);

    [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
    public static extern uint CAN_Reset(ushort Channel);

    [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
    public static extern uint CAN_Write(ushort Channel, ref TPCANMsg MessageBuffer);

    [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
    public static extern uint CAN_Read(ushort Channel, out TPCANMsg MessageBuffer, IntPtr TimestampBuffer);

    [DllImport(Dll, CallingConvention = CallingConvention.StdCall, CharSet = CharSet.Ansi)]
    public static extern uint CAN_GetErrorText(uint Error, ushort Language, StringBuilder Buffer);

    public static string ErrorText(uint error)
    {
        var sb = new StringBuilder(256);
        try { CAN_GetErrorText(error, PcanLanguageEnglish, sb); } catch { /* fall through */ }
        string text = sb.ToString();
        return text.Length > 0 ? text : $"PCAN error 0x{error:X8}";
    }
}

/// <summary>
/// A classic-CAN transport over a PEAK PCAN-USB channel. "Connecting" initialises
/// the channel at 500 kbit/s; the drive then streams status frames which are read
/// with <see cref="TryRead"/>. Commands are written with <see cref="Write"/>.
/// </summary>
public sealed class PcanTransport : IDisposable
{
    private readonly ushort _channel;
    private bool _initialized;

    public PcanTransport(ushort channel = PcanNative.PcanUsbBus1)
    {
        _channel = channel;
    }

    public ushort Channel => _channel;
    public bool IsInitialized => _initialized;

    /// <summary>Human-readable channel names for the selection dialog.</summary>
    public static (ushort Channel, string Name)[] UsbChannels() => new[]
    {
        ((ushort)0x51, "PCAN-USB 1"),
        ((ushort)0x52, "PCAN-USB 2"),
        ((ushort)0x53, "PCAN-USB 3"),
        ((ushort)0x54, "PCAN-USB 4"),
    };

    public void Initialize()
    {
        uint result;
        try
        {
            result = PcanNative.CAN_Initialize(_channel, PcanNative.PcanBaud500K, 0, 0, 0);
        }
        catch (DllNotFoundException)
        {
            throw new InvalidOperationException(
                "找不到 PCANBasic.dll。請安裝 PEAK PCAN-USB 驅動程式（PCAN-Basic / PCAN-View）後重試。");
        }

        if (result != PcanNative.PcanErrorOk)
            throw new InvalidOperationException("PCAN 初始化失敗：" + PcanNative.ErrorText(result));

        _initialized = true;
    }

    public void Write(CanFrame frame)
    {
        EnsureInitialized();
        var msg = new PcanNative.TPCANMsg
        {
            ID = frame.Id,
            MSGTYPE = PcanNative.PcanMessageStandard,
            LEN = (byte)Math.Min(frame.Dlc, 8),
            DATA = new byte[8],
        };
        Array.Copy(frame.Data, msg.DATA, msg.LEN);

        uint result = PcanNative.CAN_Write(_channel, ref msg);
        if (result != PcanNative.PcanErrorOk)
            throw new InvalidOperationException("PCAN 寫入失敗：" + PcanNative.ErrorText(result));
    }

    /// <summary>Reads one standard frame if available; false when the receive queue is empty.</summary>
    public bool TryRead(out CanFrame frame)
    {
        frame = default;
        EnsureInitialized();

        var msg = new PcanNative.TPCANMsg { DATA = new byte[8] };
        uint result = PcanNative.CAN_Read(_channel, out msg, IntPtr.Zero);
        if (result == PcanNative.PcanErrorQrcvEmpty) return false;
        if (result != PcanNative.PcanErrorOk)
            throw new InvalidOperationException("PCAN 讀取失敗：" + PcanNative.ErrorText(result));

        if ((msg.MSGTYPE & PcanNative.PcanMessageStandard) != PcanNative.PcanMessageStandard) return false;

        int len = Math.Min(msg.LEN, (byte)8);
        var data = new byte[len];
        Array.Copy(msg.DATA, data, len);
        frame = new CanFrame(msg.ID, data);
        return true;
    }

    private void EnsureInitialized()
    {
        if (!_initialized) throw new InvalidOperationException("PCAN 通道尚未初始化。");
    }

    public void Dispose()
    {
        if (_initialized)
        {
            try { PcanNative.CAN_Uninitialize(_channel); } catch { /* ignore */ }
            _initialized = false;
        }
    }
}