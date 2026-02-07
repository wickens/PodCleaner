namespace PodCleaner.Services;

public sealed class SingleInstanceLock : IDisposable
{
    private readonly FileStream _stream;

    private SingleInstanceLock(FileStream stream)
    {
        _stream = stream;
    }

    public static SingleInstanceLock Acquire(string lockFilePath)
    {
        var directory = Path.GetDirectoryName(lockFilePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        try
        {
            var stream = new FileStream(
                lockFilePath,
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None);
            return new SingleInstanceLock(stream);
        }
        catch (IOException ex)
        {
            throw new InvalidOperationException(
                $"Another PodCleaner instance appears to be running (lock file: {lockFilePath}).",
                ex);
        }
    }

    public void Dispose()
    {
        _stream.Dispose();
    }
}
