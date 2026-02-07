using PodCleaner.Models;
using PodCleaner.Services;

try
{
    var cleanRequested = args.Any(a => string.Equals(a, "--clean", StringComparison.OrdinalIgnoreCase));
    var positionalArgs = args.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToArray();
    var configPath = positionalArgs.Length > 0
        ? positionalArgs[0]
        : Path.Combine(AppContext.BaseDirectory, "appsettings.json");

    if (cleanRequested)
    {
        var config = await AppConfig.LoadAsync(configPath);
        var store = new StateStore(config.StateFilePath);
        await store.ResetAsync();
        Console.WriteLine($"State reset complete: {config.StateFilePath}");
        return;
    }

    var app = await PodCleanerApp.CreateAsync(configPath);
    await app.RunAsync();
    return;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Fatal error: {ex.Message}");
    Console.Error.WriteLine(ex);
    Environment.ExitCode = 1;
}
