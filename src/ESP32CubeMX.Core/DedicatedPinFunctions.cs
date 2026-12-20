namespace ESP32CubeMX.Core;

/// <summary>Fixed peripheral pads that must remain reserved for the physical circuit.</summary>
public static class DedicatedPinFunctions
{
    public const string UsbMinus="USB_DM", UsbPlus="USB_DP", CrystalPlus="RTC_XTAL32K_P", CrystalMinus="RTC_XTAL32K_N";

    public static bool IsUsb(string function)=>function is UsbMinus or UsbPlus;
    public static bool IsCrystal(string function)=>function is CrystalPlus or CrystalMinus;
    public static bool IsDedicated(string function)=>IsUsb(function)||IsCrystal(function);

    // ESP-IDF SoC IOMUX and the corresponding Espressif series pin tables.
    public static (int Positive,int Negative)? CrystalPair(string target)=>target switch
    {
        "esp32"=>(32,33),
        "esp32s2" or "esp32s3"=>(15,16),
        "esp32c3" or "esp32c5" or "esp32c6" or "esp32c61"=>(0,1),
        "esp32h2"=>(13,14),
        "esp32s31"=>(1,0),
        _=>null
    };

    public static (int Positive,int Negative)? UsbPair(string target)=>target switch
    {
        "esp32s2" or "esp32s3"=>(20,19),
        "esp32c3"=>(19,18),
        "esp32c5"=>(14,13),
        "esp32c6" or "esp32c61"=>(13,12),
        "esp32h2"=>(27,26),
        _=>null
    };

    public static IEnumerable<string> ForPin(string target,int gpio)
    {
        if(CrystalPair(target) is { } crystal)
        {
            if(gpio==crystal.Positive)yield return CrystalPlus;
            if(gpio==crystal.Negative)yield return CrystalMinus;
        }
        if(UsbPair(target) is { } usb&&(HardwareDatabase.Get(target).Supports("USB_SERIAL_JTAG")||HardwareDatabase.Get(target).Supports("USB_OTG")))
        {
            if(gpio==usb.Positive)yield return UsbPlus;
            if(gpio==usb.Negative)yield return UsbMinus;
        }
    }
}
