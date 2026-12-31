using System.Buffers.Binary;

namespace EBike.Core.Protocol;

/// <summary>
/// Host-side helpers for the ST Motor Control Protocol (MCP) carried inside ASPEP
/// data packets. An MCP frame is a 2-byte little-endian header (command in the
/// high bits, motor number in the low 3 bits) followed by a command-specific
/// payload. Every reply ends with a single status byte (0 = MCP_CMD_OK).
/// </summary>
public static class Mcp
{
    // Commands (mcp.h).
    public const ushort GetVersion = 0x00;
    public const ushort SetDataElement = 0x08;
    public const ushort GetDataElement = 0x10;
    public const ushort StartMotor = 0x18;
    public const ushort StopMotor = 0x20;
    public const ushort StopRamp = 0x28;
    public const ushort StartStop = 0x30;
    public const ushort FaultAck = 0x38;
    public const ushort SwReset = 0x78;

    public const byte CmdOk = 0x00;

    // Motor number encoded in the low 3 bits of the header / DataID (motor1 = 1).
    public const byte Motor1 = 1;

    // Data type field (bits 3..5 of a DataID).
    public const byte Type8Bit = 0x08;
    public const byte Type16Bit = 0x10;
    public const byte Type32Bit = 0x18;
    public const byte TypeRaw = 0x28;

    // Motor-1 register DataIDs (register_interface.h constants | Motor1).
    public const ushort RegStatus = 0x48 | Motor1;          // (1<<6)|8bit  -> MCI state (u8)
    public const ushort RegBusVoltage = 0x590 | Motor1;     // (22<<6)|16bit-> bus volts (u16)
    public const ushort RegHeatsTemp = 0x5D0 | Motor1;      // (23<<6)|16bit-> heatsink °C (i16)
    public const ushort RegSpeedMeas = 0x58 | Motor1;       // (1<<6)|32bit -> mech rpm (i32)
    public const ushort RegSpeedRef = 0x98 | Motor1;        // (2<<6)|32bit -> speed ref rpm (i32)
    public const ushort RegFaultsFlags = 0x18 | Motor1;     // (0<<6)|32bit -> faults (u32)
    public const ushort RegEncoderSpeed = 0xB10 | Motor1;   // (44<<6)|16bit-> encoder rpm/6 (i16)
    public const ushort RegSpeedRamp = 0x1A8 | Motor1;      // (6<<6)|raw   -> speed ramp struct

    /// <summary>Builds the 2-byte MCP header for a command targeting motor 1.</summary>
    public static ushort Header(ushort command, byte motor = Motor1) => (ushort)(command | motor);

    /// <summary>Builds a complete MCP frame (header + payload).</summary>
    public static byte[] Frame(ushort command, ReadOnlySpan<byte> payload, byte motor = Motor1)
    {
        var frame = new byte[2 + payload.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(frame, Header(command, motor));
        payload.CopyTo(frame.AsSpan(2));
        return frame;
    }

    /// <summary>Builds a GET_DATA_ELEMENT request for the supplied register DataIDs.</summary>
    public static byte[] BuildGet(params ushort[] dataIds)
    {
        var payload = new byte[dataIds.Length * 2];
        for (int i = 0; i < dataIds.Length; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(i * 2), dataIds[i]);
        return Frame(GetDataElement, payload);
    }

    /// <summary>Builds a no-payload execution command (START / STOP / FAULT_ACK / ...).</summary>
    public static byte[] BuildExec(ushort command) => Frame(command, ReadOnlySpan<byte>.Empty);

    /// <summary>
    /// Builds a SET_DATA_ELEMENT frame writing MC_REG_SPEED_RAMP: a raw structure of
    /// [u16 size=6][i32 target rpm][u16 ramp duration ms]. Duration 0 applies immediately.
    /// </summary>
    public static byte[] BuildSetSpeedRamp(int rpm, ushort durationMs)
    {
        var payload = new byte[2 + 2 + 4 + 2]; // DataID + size + rpm + duration
        int o = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(o), RegSpeedRamp); o += 2;
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(o), 6); o += 2;
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(o), rpm); o += 4;
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(o), durationMs);
        return Frame(SetDataElement, payload);
    }

    /// <summary>Reads the trailing MCP status byte of a reply payload.</summary>
    public static byte StatusOf(ReadOnlySpan<byte> reply) => reply.Length == 0 ? (byte)0xFF : reply[^1];

    /// <summary>
    /// Parses a GET reply whose registers were requested in <paramref name="sizes"/> order.
    /// Returns the raw register bytes (status byte stripped) or null on a bad reply.
    /// </summary>
    public static byte[]? ParseGetReply(ReadOnlySpan<byte> reply, int[] sizes)
    {
        int expected = 0;
        foreach (int s in sizes) expected += s;
        if (reply.Length != expected + 1) return null;
        if (reply[^1] != CmdOk) return null;
        return reply[..expected].ToArray();
    }

    /// <summary>Maps an MCP error code to a human-readable message.</summary>
    public static string ErrorText(byte code) => code switch
    {
        0x00 => "OK",
        0x01 => "命令被拒絕 (NOK)",
        0x02 => "未知命令",
        0x03 => "未知 DataID",
        0x04 => "唯讀暫存器",
        0x05 => "未知暫存器",
        0x06 => "字串格式錯誤",
        0x07 => "資料型別錯誤",
        0x08 => "同步回應空間不足",
        0x09 => "非同步回應空間不足",
        0x0A => "RAW 格式錯誤",
        0x0B => "唯寫暫存器",
        0x0C => "暫存器存取錯誤",
        0x0D => "回呼未註冊",
        _ => $"未知錯誤 0x{code:X2}",
    };
}

/// <summary>The set of registers polled each cycle in UART mode, in request order.</summary>
public static class UartPollSet
{
    /// <summary>DataIDs sent in each GET_DATA_ELEMENT request.</summary>
    public static readonly ushort[] Ids =
    {
        Mcp.RegStatus, Mcp.RegSpeedMeas, Mcp.RegBusVoltage, Mcp.RegHeatsTemp, Mcp.RegFaultsFlags, Mcp.RegEncoderSpeed,
    };

    /// <summary>Byte width of each register value, matching <see cref="Ids"/> order.</summary>
    public static readonly int[] Sizes = { 1, 4, 2, 2, 4, 2 };
}