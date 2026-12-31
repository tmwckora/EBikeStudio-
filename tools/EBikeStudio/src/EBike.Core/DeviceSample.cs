namespace EBike.Core;

/// <summary>
/// A normalised monitoring sample produced by a hardware link. Fields are nullable
/// because each port exposes a different subset: UART/ASPEP reports motor speed,
/// bus voltage and temperature; CAN reports encoder/wheel/motor speed, vehicle
/// speed, faults and odometer. The UI plots whichever fields are present.
/// </summary>
public sealed record DeviceSample
{
    public required long TickMs { get; init; }

    public double? MotorRpm { get; init; }
    public double? EncoderRpm { get; init; }
    public double? WheelRpm { get; init; }
    public double? SpeedKmh { get; init; }
    public double? BusVoltageV { get; init; }
    public double? TempC { get; init; }

    public uint Faults { get; init; }
    public uint FaultsOccurred { get; init; }
    public byte State { get; init; }
    public byte Flags { get; init; }

    public uint? DistanceM { get; init; }
    public ushort? WheelCircMm { get; init; }

    public bool Running => (Flags & 0x01) != 0;
    public bool FaultActive => (Flags & 0x02) != 0;
}

/// <summary>Which physical port (or simulation) the application should use.</summary>
public enum LinkMode
{
    Simulation,
    Uart,
    Can,
}

/// <summary>The user's choice from the start-up port-selection dialog.</summary>
public sealed record LinkSelection
{
    public required LinkMode Mode { get; init; }

    /// <summary>Serial port name (e.g. "COM3") when <see cref="Mode"/> is Uart.</summary>
    public string? PortName { get; init; }

    /// <summary>PCAN channel (e.g. PCAN_USBBUS1 = 0x51) when <see cref="Mode"/> is Can.</summary>
    public ushort PcanChannel { get; init; } = 0x51;

    public static LinkSelection Simulation { get; } = new() { Mode = LinkMode.Simulation };
}