using System.Text.RegularExpressions;

namespace ESP32CubeMX.Core;

/// <summary>Projects the installed official mode groups onto the selected device.
/// Unknown model/context conditions remain subject to actual CubeMX validation, never guessed.</summary>
public static class Stm32OfficialSystemModes
{
    private static readonly Regex Identifier = new(@"^[A-Za-z0-9_]+$",RegexOptions.CultureInvariant);
    private static readonly Regex DevicePeripheral = new(@"^(?:TIM|LPTIM|HRTIM|USART|UART|LPUART|SPI|I2C|I3C|ADC|DAC|CAN|FDCAN|USB_OTG_FS|USB_OTG_HS|USB|CRS)[0-9]*$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    public static IReadOnlyList<Stm32OfficialModeGroup> Groups(Stm32OfficialDevice device, Stm32OfficialIpProfile profile) =>
        (profile.ModeGroups??[]).Select(group=>group with { Options=group.Options.Where(option=>
            Stm32CubeMxEngine.CanAddressModeName(option.Name)&&
            !(option.RemoveConditions.Count>0&&option.RemoveConditions.All(condition=>Removed(device,condition)==true))&&
            !(group.Name.Equals("TimeBase",StringComparison.OrdinalIgnoreCase)&&
              Regex.IsMatch(option.Name,@"^TIM\d+$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)&&
              !device.Peripherals.Any(p=>p.Instance.Equals(option.Name,StringComparison.OrdinalIgnoreCase)))
        ).ToArray() }).Where(group=>group.Options.Count>0).ToArray();

    private static bool? Removed(Stm32OfficialDevice device,string condition)
    {
        if(string.IsNullOrWhiteSpace(condition))return false;
        bool? ReadVariable(string name)
        {
            if(device.Properties.TryGetValue(name,out var property))
            {
                if(bool.TryParse(property,out var b))return b;
                if(property=="1")return true;if(property=="0")return false;
            }
            if(name.EndsWith("_Exist",StringComparison.OrdinalIgnoreCase))
            {
                string instance=name[..^6];
                if(device.Peripherals.Any(p=>p.Instance.Equals(instance,StringComparison.OrdinalIgnoreCase)||
                    p.Name.Equals(instance,StringComparison.OrdinalIgnoreCase)))return true;
                if(DevicePeripheral.IsMatch(instance))return false;
            }
            return null;
        }
        var tokens=Regex.Matches(condition,@"[A-Za-z0-9_]+|[!&|()]").Select(m=>m.Value).ToArray();
        if(string.Concat(tokens)!=Regex.Replace(condition,@"\s+",""))return null;
        int i=0;
        static bool? Or(bool? a,bool? b)=>a==true||b==true?true:a==false&&b==false?false:null;
        static bool? And(bool? a,bool? b)=>a==false||b==false?false:a==true&&b==true?true:null;
        bool? Unary()
        {
            if(i>=tokens.Length)throw new FormatException();
            var token=tokens[i++];
            if(token=="!")return Unary() is bool b?!b:null;
            if(token=="("){var v=Expression();if(i>=tokens.Length||tokens[i++]!=")")throw new FormatException();return v;}
            if(!Identifier.IsMatch(token))throw new FormatException();
            return ReadVariable(token);
        }
        bool? Term(){var result=Unary();while(i<tokens.Length&&tokens[i]=="&"){i++;result=And(result,Unary());}return result;}
        bool? Expression(){var result=Term();while(i<tokens.Length&&tokens[i]=="|"){i++;result=Or(result,Term());}return result;}
        try{var result=Expression();return i==tokens.Length?result:null;}
        catch(FormatException){return null;}
    }

    public static string Caption(Stm32OfficialModeOption option) =>
        string.IsNullOrWhiteSpace(option.Label)?option.Name:option.Label;
}