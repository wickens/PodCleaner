using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace PodcastStudio.Services;

public sealed class WebDavSettings
{
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    public string FeedWebDavUrl { get; set; } = "";
    public string PublicFeedUrl { get; set; } = "";
    public string MediaWebDavUrl { get; set; } = "";
    public string PublicMediaUrl { get; set; } = "";
}

public sealed class WebDavSettingsStore
{
    private readonly IConfiguration _configuration;
    private readonly IDataProtector _protector;
    private readonly string _path;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public WebDavSettingsStore(IConfiguration configuration, IDataProtectionProvider protection)
    {
        _configuration = configuration;
        _protector = protection.CreateProtector("PodcastStudio.WebDavSettings.v1");
        var data = configuration["PODCAST_DATA"] ?? Path.Combine(AppContext.BaseDirectory, "data");
        Directory.CreateDirectory(data);
        _path = Path.Combine(data, "publishing.protected");
    }

    public async Task<WebDavSettings> LoadAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (File.Exists(_path))
                return JsonSerializer.Deserialize<WebDavSettings>(_protector.Unprotect(await File.ReadAllTextAsync(_path)))
                    ?? throw new InvalidDataException("Publishing settings are invalid.");
            return new WebDavSettings
            {
                Username = _configuration["WEBDAV_USERNAME"] ?? "",
                Password = _configuration["WEBDAV_PASSWORD"] ?? "",
                FeedWebDavUrl = _configuration["WEBDAV_FEED_BASE_URL"] ?? "",
                PublicFeedUrl = _configuration["PUBLIC_FEED_BASE_URL"] ?? "",
                MediaWebDavUrl = _configuration["WEBDAV_BASE_URL"] ?? "",
                PublicMediaUrl = _configuration["PUBLIC_MEDIA_BASE_URL"] ?? ""
            };
        }
        finally { _gate.Release(); }
    }

    public async Task SaveAsync(WebDavSettings settings)
    {
        await _gate.WaitAsync();
        try
        {
            var encrypted = _protector.Protect(JsonSerializer.Serialize(settings));
            var temp = _path + ".tmp";
            await File.WriteAllTextAsync(temp, encrypted);
            File.Move(temp, _path, true);
        }
        finally { _gate.Release(); }
    }
}
