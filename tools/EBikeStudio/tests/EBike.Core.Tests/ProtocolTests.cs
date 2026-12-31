using System.Buffers.Binary;
using EBike.Core;
using EBike.Core.Protocol;
using Xunit;

namespace EBike.Core.Tests;

public class AspepTests
{
    // Independent nibble-granularity CRC-4 reference (matches the firmware's
    // CRC4_PER_NIBBLE branch), used to cross-check the table-based implementation.
    private static uint ReferenceCrc(uint header)
    {
        byte[] t4 = { 0x00, 0x07, 0x0e, 0x09, 0x0b, 0x0c, 0x05, 0x02, 0x01, 0x06, 0x0f, 0x08, 0x0a, 0x0d, 0x04, 0x03 };
        header &= 0x0fffffffU;
        byte crc = 0;
        for (int shift = 0; shift < 28; shift += 4)
            crc = t4[crc ^ ((header >> shift) & 0xfU)];
        return header | ((uint)crc << 28);
    }

    [Theory]
    [InlineData(0x00000000U)]
    [InlineData(0x00000001U)]
    [InlineData(0x0000C305U)]
    [InlineData(0x01234567U)]
    [InlineData(0x0FFFFFFFU)]
    [InlineData(0x0A5A5A5AU)]
    public void Crc4_MatchesNibbleReference_AndVerifies(uint header)
    {
        uint withCrc = Aspep.AddHeaderCrc(header);
        Assert.Equal(ReferenceCrc(header), withCrc);
        Assert.True(Aspep.CheckHeaderCrc(withCrc));
    }

    [Fact]
    public void Crc4_DetectsSingleBitErrors()
    {
        uint valid = Aspep.AddHeaderCrc(0x0000C305U);
        for (int bit = 0; bit < 32; bit++)
            Assert.False(Aspep.CheckHeaderCrc(valid ^ (1U << bit)), $"bit {bit} not detected");
    }

    [Fact]
    public void Beacon_AdvertisesFirmwareCapabilities()
    {
        byte[] beacon = Aspep.BuildBeacon();
        Assert.Equal(4, beacon.Length);
        uint header = BinaryPrimitives.ReadUInt32LittleEndian(beacon);
        Assert.True(Aspep.CheckHeaderCrc(header));
        Assert.Equal(Aspep.TypeBeacon, Aspep.PacketType(header));
        Assert.Equal(0x0000C305U, header & 0x0FFFFFFFU);
    }

    [Fact]
    public void Ping_CarriesPacketNumber()
    {
        byte[] ping = Aspep.BuildPing(0x123);
        uint header = BinaryPrimitives.ReadUInt32LittleEndian(ping);
        Assert.True(Aspep.CheckHeaderCrc(header));
        Assert.Equal(Aspep.TypePing, Aspep.PacketType(header));
        Assert.Equal(0x123, Aspep.PingPacketNumber(header));
    }

    [Fact]
    public void DataPacket_RoundTripsThroughParser()
    {
        byte[] payload = { 0x11, 0x00, 0x49, 0x00, 0x59, 0x00 };
        byte[] frame = Aspep.BuildData(payload);

        var parser = new AspepFrameParser();
        parser.Push(frame);
        Assert.True(parser.TryRead(out var decoded));
        Assert.Equal(Aspep.TypeData, decoded.Type);
        Assert.Equal(payload, decoded.Payload);
        Assert.False(parser.TryRead(out _));
    }

    [Fact]
    public void Parser_HandlesFragmentedMixedFrames()
    {
        byte[] beacon = Aspep.BuildBeacon();
        byte[] ping = Aspep.BuildPing(7);
        byte[] data = Aspep.BuildData(new byte[] { 0xAA, 0xBB, 0xCC });

        var stream = beacon.Concat(ping).Concat(data).ToArray();
        var parser = new AspepFrameParser();
        var frames = new List<AspepFrame>();

        // Feed one byte at a time to exercise incremental buffering.
        foreach (byte b in stream)
        {
            parser.Push(new[] { b });
            while (parser.TryRead(out var f)) frames.Add(f);
        }

        Assert.Equal(3, frames.Count);
        Assert.Equal(Aspep.TypeBeacon, frames[0].Type);
        Assert.Equal(Aspep.TypePing, frames[1].Type);
        Assert.Equal(Aspep.TypeData, frames[2].Type);
        Assert.Equal(new byte[] { 0xAA, 0xBB, 0xCC }, frames[2].Payload);
    }

    [Fact]
    public void Parser_ResynchronisesAfterGarbage()
    {
        byte[] data = Aspep.BuildData(new byte[] { 0x01, 0x02 });
        var stream = new byte[] { 0xDE, 0xAD, 0xBE }.Concat(data).ToArray();

        var parser = new AspepFrameParser();
        parser.Push(stream);
        Assert.True(parser.TryRead(out var f));
        Assert.Equal(Aspep.TypeData, f.Type);
        Assert.Equal(new byte[] { 0x01, 0x02 }, f.Payload);
    }

    [Fact]
    public void BuildData_RejectsOversizedPayload()
    {
        Assert.Throws<ArgumentException>(() => Aspep.BuildData(new byte[Aspep.MaxSyncPayload + 1]));
    }
}

public class McpTests
{
    [Fact]
    public void Header_EncodesCommandAndMotor()
    {
        Assert.Equal(0x19, Mcp.Header(Mcp.StartMotor));
        Assert.Equal(0x21, Mcp.Header(Mcp.StopMotor));
        Assert.Equal(0x11, Mcp.Header(Mcp.GetDataElement));
        Assert.Equal(0x39, Mcp.Header(Mcp.FaultAck));
    }

    [Fact]
    public void BuildGet_ListsDataIdsLittleEndian()
    {
        byte[] frame = Mcp.BuildGet(Mcp.RegStatus, Mcp.RegSpeedMeas);
        Assert.Equal(new byte[] { 0x11, 0x00, 0x49, 0x00, 0x59, 0x00 }, frame);
    }

    [Fact]
    public void BuildSetSpeedRamp_MatchesFirmwareRawLayout()
    {
        byte[] frame = Mcp.BuildSetSpeedRamp(1440, 1000);
        // header SET_DATA_ELEMENT|motor1 = 0x0009
        Assert.Equal(0x09, frame[0]);
        Assert.Equal(0x00, frame[1]);
        // DataID MC_REG_SPEED_RAMP|motor1 = 0x01A9
        Assert.Equal(0xA9, frame[2]);
        Assert.Equal(0x01, frame[3]);
        // raw size = 6
        Assert.Equal(6, BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(4)));
        // rpm i32 LE
        Assert.Equal(1440, BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(6)));
        // duration u16 LE
        Assert.Equal(1000, BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(10)));
        Assert.Equal(12, frame.Length);
    }

    [Fact]
    public void ParseGetReply_StripsStatusAndValidates()
    {
        // sizes {1,4}: state=6, speed=1440, then status 0
        var reply = new byte[6];
        reply[0] = 6;
        BinaryPrimitives.WriteInt32LittleEndian(reply.AsSpan(1), 1440);
        reply[5] = 0;

        var data = Mcp.ParseGetReply(reply, new[] { 1, 4 });
        Assert.NotNull(data);
        Assert.Equal(5, data!.Length);
        Assert.Equal(6, data[0]);
        Assert.Equal(1440, BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(1)));

        // bad status -> null
        reply[5] = 1;
        Assert.Null(Mcp.ParseGetReply(reply, new[] { 1, 4 }));
        // wrong length -> null
        Assert.Null(Mcp.ParseGetReply(new byte[3], new[] { 1, 4 }));
    }

    [Fact]
    public void PollSet_SizesMatchRegisterTypes()
    {
        Assert.Equal(UartPollSet.Ids.Length, UartPollSet.Sizes.Length);
        Assert.Equal(15, UartPollSet.Sizes.Sum());
    }
}

public class CanProtocolTests
{
    [Fact]
    public void SetSpeed_EncodesRpmAndRamp()
    {
        var f = CanProtocol.BuildSetSpeed(1440, 1000);
        Assert.Equal(CanProtocol.CmdId, f.Id);
        Assert.Equal(8, f.Dlc);
        Assert.Equal(CanProtocol.OpSetSpeed, f.Data[0]);
        Assert.Equal(1440, BinaryPrimitives.ReadInt16LittleEndian(f.Data.AsSpan(1)));
        Assert.Equal(1000, BinaryPrimitives.ReadUInt16LittleEndian(f.Data.AsSpan(3)));
    }

    [Fact]
    public void SetSpeed_ClampsToApplicationLimits()
    {
        var hi = CanProtocol.BuildSetSpeed(99999, 0);
        Assert.Equal(CanProtocol.MaxSpeedRpm, BinaryPrimitives.ReadInt16LittleEndian(hi.Data.AsSpan(1)));
        var lo = CanProtocol.BuildSetSpeed(-500, 0);
        Assert.Equal(0, BinaryPrimitives.ReadInt16LittleEndian(lo.Data.AsSpan(1)));
    }

    [Fact]
    public void WheelSettings_UseBytes1And2()
    {
        var dia = CanProtocol.BuildSetWheelDia(660);
        Assert.Equal(CanProtocol.OpSetWheelDia, dia.Data[0]);
        Assert.Equal(660, BinaryPrimitives.ReadUInt16LittleEndian(dia.Data.AsSpan(1)));

        var circ = CanProtocol.BuildSetWheelCirc(2073);
        Assert.Equal(CanProtocol.OpSetWheelCirc, circ.Data[0]);
        Assert.Equal(2073, BinaryPrimitives.ReadUInt16LittleEndian(circ.Data.AsSpan(1)));
    }

    [Fact]
    public void StatusFrame_RoundTrips()
    {
        var data = new byte[8];
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(0), 1200);  // encoder
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2), 300);  // wheel
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(4), 1440);  // motor
        data[6] = 6;                                                    // RUN
        data[7] = 0x01;                                                 // running

        Assert.True(CanProtocol.TryParseStatus(new CanFrame(CanProtocol.StatusId, data), out var s));
        Assert.Equal(1200, s.EncoderRpm);
        Assert.Equal(300, s.WheelRpm);
        Assert.Equal(1440, s.MotorRpm);
        Assert.Equal(6, s.State);
        Assert.True(s.Running);
        Assert.False(s.FaultActive);
    }

    [Fact]
    public void FaultHallWheelFrames_Parse()
    {
        var fault = new byte[4];
        BinaryPrimitives.WriteUInt16LittleEndian(fault.AsSpan(0), 0x0002);
        BinaryPrimitives.WriteUInt16LittleEndian(fault.AsSpan(2), 0x0040);
        Assert.True(CanProtocol.TryParseFaults(new CanFrame(CanProtocol.StatusFaultId, fault), out var fv));
        Assert.Equal(0x0002, fv.Current);
        Assert.Equal(0x0040, fv.Occurred);

        var hall = new byte[8];
        BinaryPrimitives.WriteInt16LittleEndian(hall.AsSpan(0), 900);
        BinaryPrimitives.WriteUInt16LittleEndian(hall.AsSpan(2), 255); // 25.5 km/h
        hall[4] = 1;
        Assert.True(CanProtocol.TryParseHall(new CanFrame(CanProtocol.HallStatusId, hall), out var hv));
        Assert.Equal(900, hv.HallRpm);
        Assert.Equal(25.5, hv.SpeedKmh, 6);
        Assert.True(hv.HallReliable);

        var wheel = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(wheel.AsSpan(0), 12345);
        BinaryPrimitives.WriteUInt16LittleEndian(wheel.AsSpan(4), 2073);
        wheel[6] = 1;
        Assert.True(CanProtocol.TryParseWheel(new CanFrame(CanProtocol.WheelStatusId, wheel), out var wv));
        Assert.Equal(12345u, wv.DistanceM);
        Assert.Equal(2073, wv.CircMm);
        Assert.True(wv.PulsesActive);
    }

    [Fact]
    public void Parse_RejectsWrongIdOrShortFrame()
    {
        Assert.False(CanProtocol.TryParseStatus(new CanFrame(0x999, new byte[8]), out _));
        Assert.False(CanProtocol.TryParseStatus(new CanFrame(CanProtocol.StatusId, new byte[4]), out _));
    }
}

public class McStatesTests
{
    [Fact]
    public void StateName_MapsKnownStates()
    {
        Assert.Equal("IDLE", McStates.StateName(0));
        Assert.Equal("RUN", McStates.StateName(6));
        Assert.Equal("FAULT_NOW", McStates.StateName(10));
    }

    [Fact]
    public void FaultText_ListsBitsAndFallsBackToHex()
    {
        Assert.Equal("無故障", McStates.FaultText(0));
        Assert.Equal("過電壓", McStates.FaultText(0x0002));
        Assert.Contains("過電流", McStates.FaultText(0x0040));
        Assert.Contains("0x0100", McStates.FaultText(0x0100)); // unknown bit
    }
}

public class DeviceCsvTests
{
    [Fact]
    public void FormatRow_WritesPresentFieldsAndLeavesOthersEmpty()
    {
        var s = new DeviceSample
        {
            TickMs = 100,
            State = 6,
            MotorRpm = 1440,
            BusVoltageV = 48,
            TempC = 35,
            Faults = 0,
            Flags = 1,
        };
        string row = DeviceCsvRecorder.FormatRow(1.25, s);
        var f = row.Split(',');
        Assert.Equal("1.250", f[0]);
        Assert.Equal("100", f[1]);
        Assert.Equal("6", f[2]);
        Assert.Equal("1440", f[3]);
        Assert.Equal("", f[4]);   // encoder absent
        Assert.Equal("48", f[7]); // bus_v
        Assert.Equal("35", f[8]); // temp_c
    }
}