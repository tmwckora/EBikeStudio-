using System.Buffers.Binary;

namespace EBike.Core.Protocol;

/// <summary>A classic CAN 2.0A frame (11-bit standard ID, up to 8 data bytes).</summary>
public readonly record struct CanFrame(uint Id, byte[] Data)
{
    public int Dlc => Data.Length;
}

/// <summary>
/// Codec for the drive's CAN application protocol (can_motor.h). Classic CAN,
/// 11-bit standard IDs, 500 kbit/s. Command frames go host-&gt;drive on 0x100;
/// the drive periodically reports status on 0x101..0x104.
/// </summary>
public static class CanProtocol
{
    public const uint CmdId = 0x100;
    public const uint StatusId = 0x101;
    public const uint StatusFaultId = 0x102;
    public const uint HallStatusId = 0x103;
    public const uint WheelStatusId = 0x104;

    public const byte OpStop = 0x00;
    public const byte OpStart = 0x01;
    public const byte OpSetSpeed = 0x02;
    public const byte OpAckFault = 0x03;
    public const byte OpSetWheelDia = 0x04;
    public const byte OpSetWheelCirc = 0x05;

    public const int StatusPeriodMs = 100;
    public const ushort DefaultRampMs = 1000;

    // Application limits (drive_parameters.h / can_motor.c).
    public const int MaxSpeedRpm = 4500;
    public const int DefaultSpeedRpm = 1440;
    public const ushort MinWheelDiaMm = 50;
    public const ushort MaxWheelDiaMm = 3200;
    public const ushort MinWheelCircMm = 100;
    public const ushort MaxWheelCircMm = 10000;

    private static CanFrame Cmd(byte op) => new(CmdId, new byte[] { op, 0, 0, 0, 0, 0, 0, 0 });

    public static CanFrame BuildStop() => Cmd(OpStop);
    public static CanFrame BuildStart() => Cmd(OpStart);
    public static CanFrame BuildAckFault() => Cmd(OpAckFault);

    /// <summary>SET_SPEED: int16 rpm at bytes 1..2, uint16 ramp ms at bytes 3..4 (0 = keep).</summary>
    public static CanFrame BuildSetSpeed(int rpm, ushort rampMs)
    {
        rpm = Math.Clamp(rpm, 0, MaxSpeedRpm);
        var data = new byte[8];
        data[0] = OpSetSpeed;
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(1), (short)rpm);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(3), rampMs);
        return new CanFrame(CmdId, data);
    }

    /// <summary>SET_WHEEL_DIA: uint16 diameter mm at bytes 1..2 (firmware reads data[1]).</summary>
    public static CanFrame BuildSetWheelDia(ushort mm)
    {
        mm = Math.Clamp(mm, MinWheelDiaMm, MaxWheelDiaMm);
        var data = new byte[8];
        data[0] = OpSetWheelDia;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(1), mm);
        return new CanFrame(CmdId, data);
    }

    /// <summary>SET_WHEEL_CIRC: uint16 circumference mm at bytes 1..2 (firmware reads data[1]).</summary>
    public static CanFrame BuildSetWheelCirc(ushort mm)
    {
        mm = Math.Clamp(mm, MinWheelCircMm, MaxWheelCircMm);
        var data = new byte[8];
        data[0] = OpSetWheelCirc;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(1), mm);
        return new CanFrame(CmdId, data);
    }

    /// <summary>Decoded 0x101 status frame.</summary>
    public readonly record struct Status(short EncoderRpm, ushort WheelRpm, short MotorRpm, byte State, byte Flags)
    {
        public bool Running => (Flags & 0x01) != 0;
        public bool FaultActive => (Flags & 0x02) != 0;
        public bool FaultNotAck => (Flags & 0x04) != 0;
    }

    /// <summary>Decoded 0x102 fault frame.</summary>
    public readonly record struct Faults(ushort Current, ushort Occurred);

    /// <summary>Decoded 0x103 HALL / vehicle-speed frame.</summary>
    public readonly record struct HallStatus(short HallRpm, ushort SpeedKmhX10, byte Flags)
    {
        public bool HallReliable => (Flags & 0x01) != 0;
        public double SpeedKmh => SpeedKmhX10 / 10.0;
    }

    /// <summary>Decoded 0x104 wheel / odometer frame.</summary>
    public readonly record struct WheelStatus(uint DistanceM, ushort CircMm, byte Flags)
    {
        public bool PulsesActive => (Flags & 0x01) != 0;
    }

    public static bool TryParseStatus(CanFrame f, out Status s)
    {
        s = default;
        if (f.Id != StatusId || f.Dlc < 8) return false;
        s = new Status(
            BinaryPrimitives.ReadInt16LittleEndian(f.Data.AsSpan(0)),
            BinaryPrimitives.ReadUInt16LittleEndian(f.Data.AsSpan(2)),
            BinaryPrimitives.ReadInt16LittleEndian(f.Data.AsSpan(4)),
            f.Data[6], f.Data[7]);
        return true;
    }

    public static bool TryParseFaults(CanFrame f, out Faults v)
    {
        v = default;
        if (f.Id != StatusFaultId || f.Dlc < 4) return false;
        v = new Faults(
            BinaryPrimitives.ReadUInt16LittleEndian(f.Data.AsSpan(0)),
            BinaryPrimitives.ReadUInt16LittleEndian(f.Data.AsSpan(2)));
        return true;
    }

    public static bool TryParseHall(CanFrame f, out HallStatus v)
    {
        v = default;
        if (f.Id != HallStatusId || f.Dlc < 5) return false;
        v = new HallStatus(
            BinaryPrimitives.ReadInt16LittleEndian(f.Data.AsSpan(0)),
            BinaryPrimitives.ReadUInt16LittleEndian(f.Data.AsSpan(2)),
            f.Data[4]);
        return true;
    }

    public static bool TryParseWheel(CanFrame f, out WheelStatus v)
    {
        v = default;
        if (f.Id != WheelStatusId || f.Dlc < 7) return false;
        v = new WheelStatus(
            BinaryPrimitives.ReadUInt32LittleEndian(f.Data.AsSpan(0)),
            BinaryPrimitives.ReadUInt16LittleEndian(f.Data.AsSpan(4)),
            f.Data[6]);
        return true;
    }
}

/// <summary>Helpers for presenting MCI state-machine states and MC fault bits.</summary>
public static class McStates
{
    public static string StateName(byte state) => state switch
    {
        0 => "IDLE",
        2 => "ALIGNMENT",
        4 => "START",
        6 => "RUN",
        8 => "STOP",
        10 => "FAULT_NOW",
        11 => "FAULT_OVER",
        16 => "CHARGE_BOOT_CAP",
        17 => "OFFSET_CALIB",
        19 => "SWITCH_OVER",
        _ => $"STATE({state})",
    };

    private static readonly (uint Bit, string Name)[] FaultBits =
    {
        (0x0002, "過電壓"),
        (0x0004, "欠電壓"),
        (0x0008, "過溫度"),
        (0x0010, "啟動失敗"),
        (0x0020, "速度回授"),
        (0x0040, "過電流"),
        (0x0080, "軟體錯誤"),
        (0x0400, "驅動保護"),
    };

    /// <summary>Lists active fault names; falls back to a hex mask for unknown bits.</summary>
    public static string FaultText(uint faults)
    {
        if (faults == 0) return "無故障";
        var names = new List<string>();
        uint known = 0;
        foreach (var (bit, name) in FaultBits)
        {
            if ((faults & bit) != 0) { names.Add(name); known |= bit; }
        }
        uint unknown = faults & ~known;
        if (unknown != 0) names.Add($"0x{unknown:X4}");
        return string.Join(", ", names);
    }
}