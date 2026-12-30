using System.Globalization;

namespace EBike.Core;

/// <summary>Parameter identifiers shared with the t8 firmware (see tools/docs/serial-protocol.md).</summary>
public enum ParamId : ushort
{
    WheelCircMm = 0x0001,
    EncoderDirSign = 0x0002,
    StreamPeriodMs = 0x0003,
    EncoderTimeoutMs = 0x0004,
    OvercurrentMa = 0x0005,
    TareOffset = 0x0006,
    LoadcellScaleX100 = 0x0007,
    LoadcellSign = 0x0008,
}

/// <summary>
/// Metadata for one tunable parameter. Values travel as raw integers; <see cref="Scale"/>
/// converts between the raw value and the engineering value shown in the UI.
/// </summary>
public sealed record ParamDefinition(
    ParamId Id,
    string Key,
    string DisplayName,
    string Unit,
    int Min,
    int Max,
    int Default,
    double Scale = 1.0,
    string? Description = null)
{
    public double ToEngineering(int raw) => raw / Scale;

    public int FromEngineering(double value) => (int)Math.Round(value * Scale, MidpointRounding.AwayFromZero);

    public bool InRange(int raw) => raw >= Min && raw <= Max;

    public string FormatRaw(int raw) => ToEngineering(raw).ToString("0.###", CultureInfo.InvariantCulture);

    public string RangeText => $"{ToEngineering(Min):0.###} .. {ToEngineering(Max):0.###}";
}

public static class ParamCatalog
{
    public static IReadOnlyList<ParamDefinition> All { get; } = new[]
    {
        new ParamDefinition(ParamId.WheelCircMm, "wheel_circ_mm", "輪周長", "mm", 500, 4000, 1900,
            Description: "車速換算用的輪周長"),
        new ParamDefinition(ParamId.EncoderDirSign, "encoder_dir_sign", "編碼器方向", "±1", -1, 1, 1,
            Description: "反了就設 -1（只允許 -1 / 1）"),
        new ParamDefinition(ParamId.StreamPeriodMs, "stream_period_ms", "遙測週期", "ms", 10, 2000, 50,
            Description: "量測封包送出間隔"),
        new ParamDefinition(ParamId.EncoderTimeoutMs, "encoder_timeout_ms", "靜止判定時間", "ms", 50, 2000, 200,
            Description: "超過此時間無編碼器邊緣視為靜止"),
        new ParamDefinition(ParamId.OvercurrentMa, "overcurrent_ma", "過流閾值", "mA", 1000, 33000, 20000,
            Description: "換算 DAC1 比較器門檻"),
        new ParamDefinition(ParamId.TareOffset, "tare_offset", "荷重元零點", "counts", -8388608, 8388607, 0,
            Description: "空載時的原始讀值，可用 TARE 自動填入"),
        new ParamDefinition(ParamId.LoadcellScaleX100, "loadcell_scale_x100", "荷重元比例", "counts/kg", 0, 100000000, 0,
            Scale: 100.0, Description: "0 = 未校正（只顯示原始值）"),
        new ParamDefinition(ParamId.LoadcellSign, "loadcell_sign", "荷重元方向", "±1", -1, 1, 1,
            Description: "拉力 / 壓力符號（只允許 -1 / 1）"),
    };

    public static ParamDefinition? Find(ParamId id) => All.FirstOrDefault(d => d.Id == id);

    public static ParamDefinition? FindByKey(string key) =>
        All.FirstOrDefault(d => string.Equals(d.Key, key, StringComparison.OrdinalIgnoreCase));
}
