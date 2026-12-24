using System.Globalization;

namespace ESP32CubeMX.Core;

/// <summary>Convert displayed MHz/kHz to integral RCC units without an intermediate binary floating point multiply.</summary>
public static class Stm32RccIntegerInput
{
    public static bool TryIntegerRaw(string text,string? display,CultureInfo culture,out decimal raw)
    {
        raw=0;
        if(!decimal.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out var entered) &&
           !decimal.TryParse(text,NumberStyles.Float,culture,out entered))return false;
        var expression=(display??"").Replace(" ","",StringComparison.Ordinal);
        decimal scale=1;
        if(expression.StartsWith("value/",StringComparison.OrdinalIgnoreCase) &&
           decimal.TryParse(expression.AsSpan(6),NumberStyles.Float,CultureInfo.InvariantCulture,out var divisor) && divisor>0)
            scale=divisor;
        try { raw=entered*scale; }
        catch(OverflowException){ return false; }
        return raw==decimal.Truncate(raw);
    }
}
