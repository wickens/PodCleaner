using System.Text.Json;
using PodCleaner.Models;

namespace PodCleaner.Services;

public sealed class StateStore
{
    private readonly string _stateFilePath;

    public StateStore(string stateFilePath)
    {
        _stateFilePath = stateFilePath;
    }

    public async Task<ProcessedState> LoadAsync()
    {
        if (!File.Exists(_stateFilePath))
        {
            return new ProcessedState();
        }

        await using var stream = File.OpenRead(_stateFilePath);
        var state = await JsonSerializer.DeserializeAsync<ProcessedState>(stream, SerializerOptions.Json);
        return state ?? new ProcessedState();
    }

    public async Task SaveAsync(ProcessedState state)
    {
        var parentDirectory = Path.GetDirectoryName(_stateFilePath);
        if (!string.IsNullOrWhiteSpace(parentDirectory))
        {
            Directory.CreateDirectory(parentDirectory);
        }

        await using var stream = File.Create(_stateFilePath);
        await JsonSerializer.SerializeAsync(stream, state, SerializerOptions.Json);
    }

    public Task ResetAsync()
    {
        if (File.Exists(_stateFilePath))
        {
            File.Delete(_stateFilePath);
        }

        return Task.CompletedTask;
    }
}
