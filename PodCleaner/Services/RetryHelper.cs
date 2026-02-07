namespace PodCleaner.Services;

public sealed class RetryOptions
{
    public int MaxAttempts { get; init; } = 3;
    public int BaseDelaySeconds { get; init; } = 2;
}

public static class RetryHelper
{
    public static async Task RunAsync(Func<Task> operation, RetryOptions options, string operationName)
    {
        await ExecuteAsync(async () =>
        {
            await operation();
            return true;
        }, options, operationName);
    }

    public static async Task<T> ExecuteAsync<T>(Func<Task<T>> operation, RetryOptions options, string operationName)
    {
        Exception? lastException = null;
        var attempts = Math.Max(1, options.MaxAttempts);

        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            try
            {
                return await operation();
            }
            catch (Exception ex) when (IsRetryable(ex) && attempt < attempts)
            {
                lastException = ex;
                var delay = TimeSpan.FromSeconds(Math.Max(1, options.BaseDelaySeconds) * attempt);
                Console.WriteLine($"Retrying {operationName} in {delay.TotalSeconds:F0}s ({attempt}/{attempts - 1})...");
                await Task.Delay(delay);
            }
        }

        throw new InvalidOperationException(
            $"Operation '{operationName}' failed after {attempts} attempts.",
            lastException);
    }

    private static bool IsRetryable(Exception ex) =>
        ex is RetryableException ||
        ex is HttpRequestException ||
        ex is TaskCanceledException ||
        ex is IOException;
}

public sealed class RetryableException : Exception
{
    public RetryableException(string message)
        : base(message)
    {
    }
}
