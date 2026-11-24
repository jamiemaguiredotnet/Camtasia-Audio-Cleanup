using System.Text.Json;
using CamtasiaCleanup.Engine.Planning;

namespace CamtasiaCleanup.Engine.Session;

/// <summary>What the app remembers between runs: the last folder, the detection settings and the export options.</summary>
public sealed class UserSettings
{
    public string? LastFolder { get; set; }
    public PlanSettings Plan { get; set; } = PlanSettings.Default;
    public bool ExportCutList { get; set; } = true;
    public bool ExportPreview { get; set; } = true;

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CamtasiaCleanup", "settings.json");

    public static UserSettings Load(string? path = null)
    {
        try
        {
            path ??= DefaultPath;
            return File.Exists(path) ? JsonSerializer.Deserialize<UserSettings>(File.ReadAllText(path)) ?? new() : new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new();                   // unreadable settings just mean defaults
        }
    }

    public void Save(string? path = null)
    {
        try
        {
            path ??= DefaultPath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // not worth failing the app over
        }
    }
}
