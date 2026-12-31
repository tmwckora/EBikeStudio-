namespace EBike.Core.Protocol;

/// <summary>
/// Host-side (controller) implementation of the ST ASPEP transport used by the
/// MCSDK Motor Control Protocol over UART. Frames are a 4-byte little-endian
/// header whose low nibble is the packet type and whose top nibble is a CRC-4
/// (polynomial x^4+x+1) computed over the low 28 bits. Data packets optionally
/// carry a payload; BEACON / PING / NACK are header-only control packets.
/// </summary>
public static class Aspep
{
    // Packet types (aspep.h).
    public const byte TypeBeacon = 0x5;
    public const byte TypePing = 0x6;
    public const byte TypeData = 0x9;   // controller -> performer data packet
    public const byte TypeSync = 0xA;   // performer -> controller synchronous reply (MCTL_SYNC / ACK)
    public const byte TypeNack = 0xF;

    public const int HeaderSize = 4;

    // Performer capabilities published by the firmware (mcp_config.c):
    // DATA_CRC=0, RX_maxSize=3, TXS_maxSize=3, TXA_maxSize=0, version=0.
    // The controller must advertise matching values for the beacon to be accepted.
    public const byte CapVersion = 0;
    public const byte CapDataCrc = 0;
    public const byte CapRxMaxSize = 3;   // (128 >> 5) - 1
    public const byte CapTxsMaxSize = 3;  // (128 >> 5) - 1
    public const byte CapTxaMaxSize = 0;

    /// <summary>Maximum synchronous payload the performer can receive / transmit (bytes).</summary>
    public const int MaxSyncPayload = (CapRxMaxSize + 1) * 32; // 128

    // CRC-4 lookup table, byte granularity (256 entries), ported from aspep.c.
    private static readonly byte[] Crc4Lookup8 =
    {
        0x00,0x02,0x04,0x06,0x08,0x0a,0x0c,0x0e,0x07,0x05,0x03,0x01,0x0f,0x0d,0x0b,0x09,
        0x07,0x05,0x03,0x01,0x0f,0x0d,0x0b,0x09,0x00,0x02,0x04,0x06,0x08,0x0a,0x0c,0x0e,
        0x0e,0x0c,0x0a,0x08,0x06,0x04,0x02,0x00,0x09,0x0b,0x0d,0x0f,0x01,0x03,0x05,0x07,
        0x09,0x0b,0x0d,0x0f,0x01,0x03,0x05,0x07,0x0e,0x0c,0x0a,0x08,0x06,0x04,0x02,0x00,
        0x0b,0x09,0x0f,0x0d,0x03,0x01,0x07,0x05,0x0c,0x0e,0x08,0x0a,0x04,0x06,0x00,0x02,
        0x0c,0x0e,0x08,0x0a,0x04,0x06,0x00,0x02,0x0b,0x09,0x0f,0x0d,0x03,0x01,0x07,0x05,
        0x05,0x07,0x01,0x03,0x0d,0x0f,0x09,0x0b,0x02,0x00,0x06,0x04,0x0a,0x08,0x0e,0x0c,
        0x02,0x00,0x06,0x04,0x0a,0x08,0x0e,0x0c,0x05,0x07,0x01,0x03,0x0d,0x0f,0x09,0x0b,
        0x01,0x03,0x05,0x07,0x09,0x0b,0x0d,0x0f,0x06,0x04,0x02,0x00,0x0e,0x0c,0x0a,0x08,
        0x06,0x04,0x02,0x00,0x0e,0x0c,0x0a,0x08,0x01,0x03,0x05,0x07,0x09,0x0b,0x0d,0x0f,
        0x0f,0x0d,0x0b,0x09,0x07,0x05,0x03,0x01,0x08,0x0a,0x0c,0x0e,0x00,0x02,0x04,0x06,
        0x08,0x0a,0x0c,0x0e,0x00,0x02,0x04,0x06,0x0f,0x0d,0x0b,0x09,0x07,0x05,0x03,0x01,
        0x0a,0x08,0x0e,0x0c,0x02,0x00,0x06,0x04,0x0d,0x0f,0x09,0x0b,0x05,0x07,0x01,0x03,
        0x0d,0x0f,0x09,0x0b,0x05,0x07,0x01,0x03,0x0a,0x08,0x0e,0x0c,0x02,0x00,0x06,0x04,
        0x04,0x06,0x00,0x02,0x0c,0x0e,0x08,0x0a,0x03,0x01,0x07,0x05,0x0b,0x09,0x0f,0x0d,
        0x03,0x01,0x07,0x05,0x0b,0x09,0x0f,0x0d,0x04,0x06,0x00,0x02,0x0c,0x0e,0x08,0x0a,
    };

    // CRC-4 lookup table, nibble granularity (16 entries), ported from aspep.c.
    private static readonly byte[] Crc4Lookup4 =
    {
        0x00,0x07,0x0e,0x09,0x0b,0x0c,0x05,0x02,0x01,0x06,0x0f,0x08,0x0a,0x0d,0x04,0x03,
    };

    /// <summary>Computes the CRC-4 over the low 28 bits and returns it shifted into bits 28..31.</summary>
    public static uint AddHeaderCrc(uint header)
    {
        header &= 0x0fffffffU;
        byte crc = 0;
        crc = Crc4Lookup8[crc ^ (header & 0xffU)];
        crc = Crc4Lookup8[crc ^ ((header >> 8) & 0xffU)];
        crc = Crc4Lookup8[crc ^ ((header >> 16) & 0xffU)];
        crc = Crc4Lookup4[crc ^ ((header >> 24) & 0x0fU)];
        return header | ((uint)crc << 28);
    }

    /// <summary>True when the CRC-4 over all 32 header bits evaluates to zero.</summary>
    public static bool CheckHeaderCrc(uint header)
    {
        byte crc = 0;
        crc = Crc4Lookup8[crc ^ (header & 0xffU)];
        crc = Crc4Lookup8[crc ^ ((header >> 8) & 0xffU)];
        crc = Crc4Lookup8[crc ^ ((header >> 16) & 0xffU)];
        crc = Crc4Lookup8[crc ^ ((header >> 24) & 0xffU)];
        return crc == 0;
    }

    /// <summary>Builds the 4-byte controller BEACON advertising firmware-matching capabilities.</summary>
    public static byte[] BuildBeacon()
    {
        uint header = TypeBeacon
                      | ((uint)CapVersion << 4)
                      | ((uint)CapDataCrc << 7)
                      | ((uint)CapRxMaxSize << 8)
                      | ((uint)CapTxsMaxSize << 14)
                      | ((uint)CapTxaMaxSize << 21);
        return WriteHeader(AddHeaderCrc(header));
    }

    /// <summary>Builds a 4-byte PING carrying the given packet number.</summary>
    public static byte[] BuildPing(ushort packetNumber, byte cBit = 1, byte nBit = 0, byte ipId = 0)
    {
        uint header = TypePing
                      | ((uint)cBit << 4)
                      | ((uint)cBit << 5)
                      | ((uint)nBit << 6)
                      | ((uint)nBit << 7)
                      | ((uint)(ipId & 0xF) << 8)
                      | ((uint)packetNumber << 12);
        return WriteHeader(AddHeaderCrc(header));
    }

    /// <summary>Builds a DATA packet (header + payload). Default type is controller-&gt;performer (0x9).</summary>
    public static byte[] BuildData(ReadOnlySpan<byte> payload, byte type = TypeData)
    {
        if (payload.Length > MaxSyncPayload)
            throw new ArgumentException($"Payload too large: {payload.Length} > {MaxSyncPayload}", nameof(payload));

        uint header = ((uint)payload.Length << 4) | type;
        var frame = new byte[HeaderSize + payload.Length];
        WriteHeader(AddHeaderCrc(header)).CopyTo(frame, 0);
        payload.CopyTo(frame.AsSpan(HeaderSize));
        return frame;
    }

    /// <summary>Extracts the packet type from a header (low nibble).</summary>
    public static byte PacketType(uint header) => (byte)(header & 0xF);

    /// <summary>Extracts the data payload length from a header (bits 4..16).</summary>
    public static int DataLength(uint header) => (int)((header & 0x1FFF0U) >> 4);

    /// <summary>Extracts the packet number echoed in a PING header.</summary>
    public static ushort PingPacketNumber(uint header) => (ushort)((header & 0x0FFFF000U) >> 12);

    private static byte[] WriteHeader(uint header)
    {
        return new[]
        {
            (byte)(header & 0xff),
            (byte)((header >> 8) & 0xff),
            (byte)((header >> 16) & 0xff),
            (byte)((header >> 24) & 0xff),
        };
    }
}

/// <summary>A decoded ASPEP frame: packet type plus payload (empty for control packets).</summary>
public readonly record struct AspepFrame(byte Type, byte[] Payload)
{
    public bool IsControl => Type is Aspep.TypeBeacon or Aspep.TypePing or Aspep.TypeNack;
}

/// <summary>
/// Incremental ASPEP frame parser. Bytes are pushed in as they arrive; complete
/// frames are pulled out with <see cref="TryRead"/>. A header that fails its CRC
/// is discarded one byte at a time so the stream can resynchronise.
/// </summary>
public sealed class AspepFrameParser
{
    private readonly List<byte> _buffer = new();

    public void Push(ReadOnlySpan<byte> data)
    {
        foreach (byte b in data) _buffer.Add(b);
    }

    /// <summary>Attempts to extract one complete frame from the buffered bytes.</summary>
    public bool TryRead(out AspepFrame frame)
    {
        frame = default;
        while (true)
        {
            if (_buffer.Count < Aspep.HeaderSize) return false;

            uint header = (uint)(_buffer[0] | (_buffer[1] << 8) | (_buffer[2] << 16) | (_buffer[3] << 24));
            if (!Aspep.CheckHeaderCrc(header))
            {
                // Bad header: drop a single byte and try to resynchronise.
                _buffer.RemoveAt(0);
                continue;
            }

            byte type = Aspep.PacketType(header);
            if (type is Aspep.TypeBeacon or Aspep.TypePing or Aspep.TypeNack)
            {
                _buffer.RemoveRange(0, Aspep.HeaderSize);
                frame = new AspepFrame(type, Array.Empty<byte>());
                return true;
            }

            int len = Aspep.DataLength(header);
            if (len > Aspep.MaxSyncPayload)
            {
                // Implausible length: treat as corruption and resynchronise.
                _buffer.RemoveAt(0);
                continue;
            }

            if (_buffer.Count < Aspep.HeaderSize + len) return false; // wait for payload

            var payload = new byte[len];
            _buffer.CopyTo(Aspep.HeaderSize, payload, 0, len);
            _buffer.RemoveRange(0, Aspep.HeaderSize + len);
            frame = new AspepFrame(type, payload);
            return true;
        }
    }
}