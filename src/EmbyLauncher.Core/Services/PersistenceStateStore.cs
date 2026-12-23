using System.Text.Json;

namespace EmbyLauncher.Core.Services;

/// <summary>Small, atomic, non-secret persistence of recovery/diagnostic timestamps.</summary>
public sealed class PersistenceStateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };
    private readonly string _path;

    public PersistenceStateStore(string path) => _path = path;

    public PersistenceState Load()
    {
        try
        {
            if (!File.Exists(_path)) return new PersistenceState();
            var state = JsonSerializer.Deserialize<PersistenceState>(File.ReadAllText(_path), JsonOptions);
            return state ?? new PersistenceState();
        }
        catch
        {
            return new PersistenceState();
        }
    }

    public PersistenceResult Save(PersistenceState state)
    {
        try
        {
            AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(state, JsonOptions));
            return PersistenceResult.Ok(_path);
        }
        catch (Exception ex)
        {
            return PersistenceResult.Fail("Could not write persistence recovery state: " + ex.Message, _path);
        }
    }
}
