# Perfect Pod

Perfect Pod creates a personalized podcast feed that you can add to your usual podcast app. You can filter episodes by title or duration, choose show artwork, and optionally remove parts of audio identified by embedded chapter titles. It replaces the older PodCleaner application in this repository.

Perfect Pod runs on your own computer, Raspberry Pi, or NAS. Basic feed filtering keeps the original audio URLs. Optionally, it can publish feeds and edited audio to Fastmail.

## Get started with Docker

You will need a computer with [Docker and Docker Compose](https://docs.docker.com/get-docker/) installed and running, plus a terminal. For Raspberry Pi and Synology instructions, see the [step-by-step guide](PI-SYNOLOGY-GUIDE.md).

1. Download this repository and enter its folder. If you have Git installed, run:

   ```sh
   git clone https://github.com/wickens/PodCleaner.git
   cd PodCleaner
   ```

   Alternatively, use **Code → Download ZIP** on GitHub, extract it, and open a terminal in the extracted folder.

2. Create your local settings file:

   ```sh
   cp .env.example .env
   ```

   Open `.env` in a text editor and replace `change-this-to-a-strong-password` with a strong, unique password. You will use it to sign in to the dashboard. The default refresh interval is 60 minutes; you can change it in the same file. Keep `.env` private.

3. Build and start the app:

   ```sh
   docker compose up -d --build
   ```

   The first build can take a few minutes. Visit <http://localhost:3000> on the computer running Docker and sign in with the password you chose. To connect from another device, see the [deployment guide](DEPLOYMENT.md).

4. Under **Add a show**, paste an RSS feed URL or an Apple Podcasts show link. For an Apple link, select **Find RSS**. Choose any filters you want, then select **Add show**. Processing starts in the background.

5. Once processing finishes, use **Copy feed URL** on the dashboard and add that URL to your podcast app. Your podcast app must be able to reach the address in the copied URL. If it runs on a different device, `localhost` will refer to that device, not the computer running Perfect Pod.

To stop the app, run `docker compose down` in the project folder. To start it again, run `docker compose up -d`. Your settings and feeds remain in the `data` folder. Keep this folder private and back it up: it contains feed access tokens and the keys used to protect saved publishing credentials.

## Optional: Fastmail and chapter removal

Basic feed filtering works without Fastmail. To publish a feed or remove audio using chapter titles, open **Publishing settings** in the dashboard and follow the [Fastmail and chapter-cleaning guide](CHAPTER-CLEANING.md). Chapter removal requires matching embedded chapters and can take time to process audio.

## Troubleshooting

- If the page does not open, check that Docker is running and run `docker compose logs --tail=100` in the project folder. Port 3000 must be available.
- If sign-in fails, check the password in `.env`. After changing it, run `docker compose up -d` to recreate the app with the new setting.
- If a show fails to process, check the dashboard's activity page and the container logs. Keep private feed URLs, passwords, and tokens out of anything you share.

## Develop locally

Install the .NET 10 SDK. Install `ffmpeg` and `ffprobe` if you want to test chapter removal. Set `PODCAST_ADMIN_PASSWORD` in your shell, then run:

```sh
dotnet build
dotnet run --no-launch-profile --urls http://localhost:3000
```

Set `PODCAST_DATA` to choose a separate data directory for development. See the [deployment guide](DEPLOYMENT.md) for configuration and scheduling details.

To remove a podcast, open **Edit show → Delete show** and confirm. The app removes the local feed and stops refreshing the show. Files already published to Fastmail can be removed through Fastmail.

The audio cleaner is adapted from PodCleaner. Third-party frontend libraries retain their license notices in `wwwroot/lib`.
