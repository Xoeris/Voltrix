using System.Globalization;
using Xoeris.Raven.Pkg.Binary;

namespace Xoeris.Raven.Pkg.Resources;

public enum ResValueType : byte
{
    Null = 0x00,
    Reference = 0x01,
    Attribute = 0x02,
    String = 0x03,
    Float = 0x04,
    Dimension = 0x05,
    Fraction = 0x06,
    DynamicReference = 0x07,
    DynamicAttribute = 0x08,
    IntDec = 0x10,
    IntHex = 0x11,
    IntBoolean = 0x12,
    IntColorArgb8 = 0x1C,
    IntColorRgb8 = 0x1D,
    IntColorArgb4 = 0x1E,
    IntColorRgb4 = 0x1F,
}

/// <summary>
/// AOSP 8-byte Res_value structure.
/// </summary>
public readonly record struct ResValue(ResValueType DataType, uint Data)
{
    private static readonly float[] RadixMultipliers =
    [
        1.0f / (1 << 0),   // 23p0
        1.0f / (1 << 7),   // 16p7
        1.0f / (1 << 15),  // 8p15
        1.0f / (1 << 23),  // 0p23
    ];

    private static readonly string[] DimensionUnits = ["px", "dp", "sp", "pt", "in", "mm"];
    private static readonly string[] FractionUnits = ["%", "%p"];

    public static ResValue Read(ref BinaryCursor cursor)
    {
        ushort size = cursor.ReadUInt16();
        _ = cursor.ReadByte(); // res0
        byte dataType = cursor.ReadByte();
        uint data = cursor.ReadUInt32();
        if (size > 8)
            cursor.Skip(size - 8);
        return new ResValue((ResValueType)dataType, data);
    }

    public bool IsReference => DataType is ResValueType.Reference or ResValueType.DynamicReference;
    public bool IsAttribute => DataType is ResValueType.Attribute or ResValueType.DynamicAttribute;
    public int AsInt32 => unchecked((int)Data);
    public bool AsBool => Data != 0;
    public float AsFloat => BitConverter.UInt32BitsToSingle(Data);

    public float DecodeComplex()
    {
        int mantissa = unchecked((int)(Data & 0xFFFFFF00u)) >> 8;
        int radix = (int)((Data >> 4) & 0x03u);
        return mantissa * RadixMultipliers[radix];
    }

    public string Format(StringPool? stringPool = null, ArscTable? arsc = null)
    {
        return DataType switch
        {
            ResValueType.Null => Data == 1 ? "@empty" : "@null",
            ResValueType.Reference or ResValueType.DynamicReference =>
                FormatReference(Data, arsc),
            ResValueType.Attribute or ResValueType.DynamicAttribute =>
                FormatAttribute(Data, arsc),
            ResValueType.String =>
                stringPool?.GetOrNull(Data) ?? $"<string#{Data}>",
            ResValueType.Float =>
                AsFloat.ToString("G", CultureInfo.InvariantCulture),
            ResValueType.Dimension =>
                FormatDimension(Data),
            ResValueType.Fraction =>
                FormatFraction(Data),
            ResValueType.IntDec =>
                AsInt32.ToString(CultureInfo.InvariantCulture),
            ResValueType.IntHex =>
                $"0x{Data:X}",
            ResValueType.IntBoolean =>
                Data != 0 ? "true" : "false",
            ResValueType.IntColorArgb8 =>
                $"#{Data:X8}",
            ResValueType.IntColorRgb8 =>
                $"#{(Data & 0x00FFFFFFu):X6}",
            ResValueType.IntColorArgb4 =>
                $"#{Data:X8}",
            ResValueType.IntColorRgb4 =>
                $"#{(Data & 0x00FFFFFFu):X6}",
            _ => $"type=0x{(byte)DataType:X2} data=0x{Data:X8}",
        };
    }

    private static string FormatReference(uint resId, ArscTable? arsc)
    {
        if (resId == 0)
            return "@null";
        if (arsc != null && arsc.TryGetResourceName(resId, out var name))
            return $"@{name}";
        return $"@0x{resId:X8}";
    }

    private static string FormatAttribute(uint resId, ArscTable? arsc)
    {
        if (arsc != null && arsc.TryGetResourceName(resId, out var name))
            return $"?{name}";
        return $"?0x{resId:X8}";
    }

    private string FormatDimension(uint data)
    {
        int unitIdx = (int)(data & 0x0Fu);
        string unit = (uint)unitIdx < (uint)DimensionUnits.Length ? DimensionUnits[unitIdx] : $"?{unitIdx}";
        return $"{DecodeComplex().ToString("0.##", CultureInfo.InvariantCulture)}{unit}";
    }

    private string FormatFraction(uint data)
    {
        int unitIdx = (int)(data & 0x0Fu);
        string unit = (uint)unitIdx < (uint)FractionUnits.Length ? FractionUnits[unitIdx] : $"?{unitIdx}";
        return $"{(DecodeComplex() * 100f).ToString("0.##", CultureInfo.InvariantCulture)}{unit}";
    }
}
