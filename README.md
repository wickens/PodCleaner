# PodCleaner

PodCleaner gives you a private, cleaned copy of your favorite podcast feed.

It pulls episodes from the source RSS, removes segments by chapter-prefix rules or transcript keyword rules, rebuilds the audio with updated chapter timings, and publishes a new RSS feed that points to your cleaned files.

## Why Use It

- Keep listening in your normal podcast app, but on your own cleaned feed.
- Remove sponsor sections automatically using chapter markers.
- Remove ad reads using transcript start/end phrases + OpenAI detection.
- Host media/feed wherever you want (local only or WebDAV).
- Process multiple podcasts with one scheduled job.
- Avoid duplicate work with built-in episode state tracking.

## What It Does

- Downloads and parses podcast RSS feeds.
- Cleans the newest `N` episodes per podcast (`episodesToProcess`).
- Rebuilds chapters so timestamps still line up after removals.
- Supports transcript-based ad removal via `whisper-cpp` + OpenAI (`adKeywordRules`).
- Preserves artwork and core metadata in output.
- Publishes cleaned RSS where titles are prefixed with `🧹`.
- Keeps only cleaned episodes in the cleaned feed.
- Applies retention to local and WebDAV media.
- Uses lock files + retries for safer cron operation.

## Requirements

- .NET 7 runtime/SDK (or self-contained publish)
- `ffmpeg` and `ffprobe` on `PATH`
- `whisper-cpp` CLI + local model file on `PATH` when using `adKeywordRules`

Install `ffmpeg` on Debian/Raspberry Pi:

```bash
sudo apt update
sudo apt install -y ffmpeg
```

## Quick Start

1. Copy `PodCleaner/appsettings.example.json` to `PodCleaner/appsettings.json`.
2. Update feed URLs, directories, and WebDAV/public URL values.
3. Run:

```bash
cd PodCleaner
dotnet run -- appsettings.json
```

Reset state for debugging:

```bash
dotnet run -- appsettings.json --clean
```

## Config Highlights

- `outputBaseDirectory`: global output root; each podcast gets `/<podcast-name-slug>/`.
- `publicMediaBaseUrl`: global URL root used in RSS enclosure URLs.
- `mediaRetentionDays`: removes old local/remote media and drops those episodes from cleaned state/feed.
- `sponsorChapterPrefixes`: list of case-insensitive chapter title prefixes to remove.
- Empty `sponsorChapterPrefixes` (`[]`) means no chapter-based removal.
- `adKeywordRules`: optional start/end phrase rules for transcript-based ad detection.
- If `adKeywordRules` is set for a podcast, it takes precedence over `sponsorChapterPrefixes`.
- `webDav` is optional. If present, feed/media are uploaded.

WebDAV mapping uses podcast name slug:

- Feed: `<remoteFeedDirectory>/<slug>.rss`
- Media: `<remoteMediaDirectory>/<slug>/<file>`
- Public URL in RSS: `<publicMediaBaseUrl>/<slug>/<file>`

## Config Reference

- `tempDirectory`: scratch working folder for downloads/intermediate processing.
- `outputBaseDirectory`: root folder for cleaned outputs; each podcast writes to `<slug>/`.
- `stateFilePath`: processed-episode state file used to avoid duplicate cleaning.
- `lockFilePath`: single-instance lock file for cron safety.
- `mediaRetentionDays`: remove local/remote media older than this window.
- `networkRetryCount`: retry attempts for transient network/WebDAV failures.
- `networkRetryDelaySeconds`: base delay used for retry backoff.
- `publicMediaBaseUrl`: public URL base used in enclosure links in cleaned RSS.
- `whisperCpp`: required when any podcast uses `adKeywordRules`.
- `whisperCpp.command`: whisper-cpp executable, for example `whisper-cli`.
- `whisperCpp.modelPath`: local whisper model file.
- `whisperCpp.language`: language code (for example `en`).
- `whisperCpp.threads`: whisper thread count.
- `whisperCpp.extraArgs`: optional extra args passed to whisper-cpp.
- `openAi`: required when any podcast uses `adKeywordRules`.
- `openAi.apiKey`: OpenAI API key (or set `OPENAI_API_KEY` environment variable).
- `openAi.model`: model name used for ad range detection.
- `openAi.baseUrl`: OpenAI API base URL (default `https://api.openai.com/v1`).
- `openAi.timeoutSeconds`: request timeout for OpenAI calls.
- `webDav`: optional upload target. Remove this block for local-only mode.
- `webDav.baseUrl`: WebDAV endpoint.
- `webDav.username`: WebDAV username.
- `webDav.password`: WebDAV password/app password.
- `webDav.remoteFeedDirectory`: remote root directory for generated feed files.
- `webDav.remoteMediaDirectory`: remote root directory for generated media files.
- `podcasts[].name`: display name used for naming and slug generation.
- `podcasts[].feedUrl`: source RSS feed URL.
- `podcasts[].outputFeedFileName`: local cleaned RSS filename (for example `feed.xml`).
- `podcasts[].episodesToProcess`: how many newest source episodes to consider each run.
- `podcasts[].sponsorChapterPrefixes`: chapter-title prefixes to remove (case-insensitive); use `[]` to disable chapter-based removal.
- `podcasts[].adKeywordRules`: optional list of transcript ad rules with:
- `name`: label for logs.
- `startPhrase`: phrase expected near ad start.
- `endPhrase`: phrase expected near ad end.
- `notes`: optional extra matching context for the LLM.

## Raspberry Pi Publish

From Mac:

```bash
cd PodCleaner
dotnet publish -c Release -r linux-arm64 --self-contained false -o ./publish/linux-arm64
```

If you do not want to install .NET runtime on Pi, publish self-contained:

```bash
dotnet publish -c Release -r linux-arm64 --self-contained true -o ./publish/linux-arm64-sc
```

## Cron

Example (daily at 5:00 AM and 5:00 PM):

```cron
0 5,17 * * * cd /home/<user>/podcleaner && /home/<user>/podcleaner/PodCleaner /home/<user>/podcleaner/appsettings.pi.json >> /home/<user>/podcleaner/podcleaner.log 2>&1
```
