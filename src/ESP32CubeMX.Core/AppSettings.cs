using System.Text.Json;

namespace ESP32CubeMX.Core;

public static class AppSettings
{
    private sealed class Data
    {
        public List<string> InstalledIdfPaths { get; set; } = [];
    }

    private static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), ProductIdentity.DataDirectoryName, "settings.json");

    public static IReadOnlyList<string> InstalledIdfPaths
    {
        get
        {
            try
            {
                if (!File.Exists(FilePath)) return [];
                var data = JsonSerializer.Deserialize<Data>(File.ReadAllText(FilePath), ProjectStore.Json) ?? new Data();
                return data.InstalledIdfPaths.Where(path => !string.IsNullOrWhiteSpace(path)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            }
            catch (IOException) { return []; }
            catch (UnauthorizedAccessException) { return []; }
            catch (JsonException) { return []; }
        }
    }

    public static void RememberInstalledIdf(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        string fullPath = Path.GetFullPath(path);
        Data data;
        try
        {
            data = File.Exists(FilePath)
                ? JsonSerializer.Deserialize<Data>(File.ReadAllText(FilePath), ProjectStore.Json) ?? new Data()
                : new Data();
        }
        catch (IOException) { data = new Data(); }
        catch (JsonException) { data = new Data(); }
        if (data.InstalledIdfPaths.Contains(fullPath, StringComparer.OrdinalIgnoreCase)) return;
        data.InstalledIdfPaths.Add(fullPath);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            ProjectStore.WriteAtomically(FilePath, JsonSerializer.Serialize(data, ProjectStore.Json));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
