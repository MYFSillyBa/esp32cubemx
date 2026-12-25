using ESP32CubeMX.Core;

internal static class Stm32IocParserTests
{
    internal static void Run(Action<bool,string> check)
    {
        static string? Value(string text,string key) => Stm32IocDocument.Parse(text).GetValueOrDefault(key);
        check(Stm32IocDocument.Parse("  !note\r\n#comment\r\n\r\n =value").Count==0,
            "IOC comments, blank lines and empty keys are ignored");
        check(Stm32IocDocument.Parse("first:1\rdup=old\r\nsecond = 2\ndup=new")
                .SequenceEqual(new Dictionary<string,string>{{"first","1"},{"dup","new"},{"second","2"}}),
            "IOC mixed newlines and duplicate keys preserve first position and last value");
        check(Value("a=b\\\r\n  中\\\n文","a")=="b  中文",
            "IOC continued physical lines preserve their leading spaces");
        check(Value("a=b\\\\\rnext=z","a")==@"b\" && Value("a=b\\\\\rnext=z","next")=="z",
            "IOC even trailing backslashes do not join the next line");
        check(Value("label=尾\\","label")=="尾" && Stm32IocDocument.Parse("\\").Count==0,
            "IOC dangling final continuation retains any accumulated content");
        check(Value(@"key\:\=\ space=v\t\u4E2D\n\uQ123","key:= space")=="v\t中\nuQ123",
            "IOC escaped key separators, whitespace, valid and malformed Unicode escapes retain their meaning");
        check(Value("标记\u00A0:\t α 🚲","标记")=="α 🚲",
            "IOC Unicode whitespace and supplementary characters are preserved");
        check(Stm32IocDocument.ActivePins("Mcu.PinsNb=1\rMcu.Pin0=PA9\nMcu.Pin0.Signal=OLD\r\nPA9.Signal=GPIO_\\\r\nOutput\nMcu.Pin1=PB0\nPB0.Signal=unused")
                .SequenceEqual(new Dictionary<string,string>{{"PA9","GPIO_Output"}}),
            "IOC pin readback prefers the named signal and excludes stale indexed pins");
    }
}
