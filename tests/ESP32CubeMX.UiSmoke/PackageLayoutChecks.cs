using Avalonia.Controls;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.UiSmoke;

internal static partial class Program
{
    // The pad ordinals, corners and view directions are from ST DS12992 (Rev 4),
    // p. 32, figures 3 and 5. These synthetic devices exercise the real renderer
    // without requiring an installed CubeMX database or invoking the vendor engine.
    private static void CheckTwoEdgeLayouts()
    {
        foreach (var (package, count) in new[] { ("TSSOP20", 20), ("SO8N", 8) })
        {
            var entry = new Stm32DeviceEntry(package, package, "", "", "", "", package);
            var pins = Enumerable.Range(1, count)
                .Select(n => new Stm32OfficialPin($"P{n}", n.ToString(System.Globalization.CultureInfo.InvariantCulture), "I/O", []))
                .ToArray();
            var device = new Stm32OfficialDevice(entry, "", pins, [], new Dictionary<string, string>());
            var type = typeof(ESP32CubeMX.Desktop.App).Assembly.GetType("ESP32CubeMX.Desktop.Stm32OfficialPackageView", true)!;
            var select = new Action<Stm32OfficialPin>(_ => { });
            var view = (Control)Activator.CreateInstance(type, device, new Dictionary<string, string>(), null, select, null, null, null)!;
            var w = new Window { Width = 900, Height = 650, Content = view };
            w.Show();
            try
            {
                Pump();
                var points = Enumerable.Range(1, count).ToDictionary(n => n, n =>
                    Project(w, Find(w, $"stm32-pin-P{n}") ?? throw new InvalidOperationException($"{package}: missing pad {n}")));
                var top = points[1];
                var bottom = points[count / 2];
                Check(bottom.Y > top.Y, $"{package}: numbering starts on the left edge and increases downwards");
                for (int row = 0; row < count / 2; row++)
                {
                    var left = points[1 + row];
                    var right = points[count - row];
                    Check(left.X < right.X && Math.Abs(left.Y - right.Y) < 0.01 &&
                          Math.Abs(left.X - top.X) < 0.01 && Math.Abs(right.X - points[count].X) < 0.01 &&
                          (row == 0 || left.Y > points[row].Y),
                          $"{package}: top-view row {row + 1} has left pad {1 + row} opposite right pad {count - row}");
                }
            }
            finally { w.Close(); Pump(); }
        }
    }
}
