using System.Globalization;
using ESP32CubeMX.Core;

internal static class Stm32ClockNumberTests
{
    public static int Run()
    {
        int n=0;
        void Check(string text,string display,bool expected,decimal value,CultureInfo? culture=null)
        {
            bool ok=Stm32RccIntegerInput.TryIntegerRaw(text,display,culture??CultureInfo.InvariantCulture,out var actual);
            if(ok!=expected || (ok && actual!=value))throw new InvalidOperationException($"FAIL: {text} / {display} => {ok}/{actual}");
            Console.WriteLine($"PASS: {text} / {display} => "+(ok?actual.ToString("0",CultureInfo.InvariantCulture):"not an integer"));n++;
        }
        Check("8.001","value/1000000",true,8001000);Check("8.000001","value/1000000",true,8000001);
        Check("8.0010001","value/1000000",false,0);Check("8.001e0","value/1000000",true,8001000);
        Check("8,001","value/1000000",true,8001000,CultureInfo.GetCultureInfo("de-DE"));
        Check("32.768","value/1000",true,32768);Check("32.7681","value/1000",false,0);
        Check("4","",true,4);Check("4.125","",false,0);Check("not a number","value/1000",false,0);
        Check("7e28","value/1000000",false,0);
        return n;
    }
}
