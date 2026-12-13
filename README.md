# Perfect Pod

Perfect Pod is a self-hosted ASP.NET Core app that takes podcast RSS feeds, applies your episode filters and artwork settings, and gives you a feed to subscribe to. It can also remove audio from matching embedded chapters with FFmpeg and publish the edited feed and audio to Fastmail over WebDAV.

## Run with Docker Compose

Install Docker and its Compose plugin. In this directory, copy `.env.example` to `.env` and set `PODCAST_ADMIN_PASSWORD` to a strong password. Then run:

```sh
docker compose up -d --build
```

Open <http://localhost:3000> and sign in. Compose stores your settings under `./data`. Keep this directory and `.env` private. See [deployment](DEPLOYMENT.md) for Synology and Raspberry Pi setup, and [chapter cleaning](CHAPTER-CLEANING.md) for Fastmail setup.

## Develop locally

Install the .NET 10 SDK. Install `ffmpeg` and `ffprobe` if you want to test chapter removal. Set `PODCAST_ADMIN_PASSWORD` in your shell, then run:

```sh
dotnet build
dotnet run --no-launch-profile --urls http://localhost:3000
```

Set `PODCAST_DATA` to choose a separate data directory for development.

To remove a podcast, open **Edit show → Delete show** and confirm. The app removes the local feed and stops refreshing the show. Files already published to Fastmail can be removed through Fastmail.

The audio cleaner is adapted from PodCleaner. Third-party frontend libraries retain their license notices in `wwwroot/lib`.
