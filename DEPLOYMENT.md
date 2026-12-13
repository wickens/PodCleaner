# Install Perfect Pod on Synology or Raspberry Pi

Perfect Pod runs as a container: a packaged copy of the app with its own .NET runtime, FFmpeg, and ffprobe. The app's dashboard runs on your home network. Once Fastmail publishing is set up, the app sends feeds and edited audio to Fastmail over an outgoing connection, so your Synology does not need to be exposed to the Internet.

This guide covers the **Synology DS124 on DSM 7.4.1** first, followed by the Raspberry Pi 4. Chapter processing and Fastmail publication succeeded on the DS124 with the Bookworm FFmpeg image and a 512 MB container limit.

For a Pi setup with temporary audio on a Synology share, see [PI-SYNOLOGY-GUIDE.md](PI-SYNOLOGY-GUIDE.md).

## Synology DS124: what you need

- A DS124 with **Container Manager** installed from DSM's Package Center.
- A Mac with Docker Desktop running, the Perfect Pod source folder, and a network connection to the NAS.
- Enough free storage for the image and for downloaded and edited audio. The DS124 has 1 GB of RAM, so building the image on the Mac is a practical choice. Audio processing on the NAS may take time.
- Fastmail WebDAV credentials and existing folders for feeds and media. Use a test folder and new subscription first; keep the existing PodCleaner job and feed until the replacement has been checked.

### 1. Build the image on your Mac

Download and extract the Perfect Pod source archive. Open Terminal and change to the extracted folder. For example, if the folder is `PodcastStudio` in Downloads:

```sh
cd ~/Downloads/PodcastStudio
```

Docker Desktop must be open and finished starting. If you don't have it, install and start it:

```sh
brew install --cask docker-desktop
open -a Docker
```

Build an ARM64 image for the DS124. This can take several minutes:

```sh
docker buildx build --platform linux/arm64 --load -t podcast-studio:local .
```

Check the image architecture:

```sh
docker image inspect podcast-studio:local --format '{{.Os}}/{{.Architecture}}'
```

It should say `linux/arm64`. Save it to a file:

```sh
docker save -o podcast-studio-arm64.tar podcast-studio:local
```

The tar file is created in the folder shown by `pwd`. Upload `podcast-studio-arm64.tar` to a folder on your Synology using DSM File Station. It is an image package, not your saved show settings.

### 2. Import the image

1. In DSM, open **Container Manager**, then **Image**.
2. Choose **Add → Add from File** and select the uploaded `podcast-studio-arm64.tar`.
3. After import, select the `podcast-studio:local` image and choose **Run** or **Create container**. Labels can vary slightly between DSM versions. If the imported item has a name ending in `.tar` and no exposed port or entrypoint, load the saved image via SSH with `sudo docker load -i /path/to/podcast-studio-arm64.tar`. The loaded image should show `8080/tcp` in the wizard.

### 3. General Settings

In the Create Container wizard:

- **Image:** `podcast-studio:local`.
- **Container Name:** choose `perfect-pod`, or keep the suggested name.
- **Enable resource limitation:** on the DS124, start with **Low** CPU priority and **512 MB** of memory. Process one episode while monitoring the NAS before relying on scheduled processing.
- **Enable auto-restart:** check this. It lets the container start again when the container service starts after a NAS reboot.
- **Set up web portal via Web Station:** leave unchecked for this setup.

Click **Next**.

### 4. Advanced Settings

**Port Settings:** Enter `3000` in **Local Port**, leave the container port as `8080`, and use `TCP`. If DSM says port `3000` is already in use, choose another available local port and use that port in the browser address later.

**Volume Settings:** Click **Add Folder**. Select or create a NAS folder, for example `docker/perfect-pod/data`. In the middle box—the path inside the container—enter:

```text
/data
```

Keep **Read/Write** selected. This folder holds your shows, feeds, processing history, encrypted Fastmail settings, and encryption keys. Without a persistent folder mounted at `/data`, that information can be lost when the container is replaced.

**Environment:** Leave the existing variables in place. Click **Add** and enter:

| Name | Value |
| --- | --- |
| `PODCAST_ADMIN_PASSWORD` | A dashboard password you choose |

Type the full name exactly as shown. This is the password for signing in to Perfect Pod; the Fastmail app password is entered later in Perfect Pod's Publishing settings. Docker container settings can reveal environment variables to a NAS administrator, so restrict access to DSM and choose a suitable password.

Optionally add `PODCAST_REFRESH_INTERVAL_MINUTES` with a whole-number value from `5` to `10080`. If omitted, the app uses `60` minutes. Leave the existing capabilities settings as they are; high privilege is not needed.

Click **Next**, review the settings, and choose to **run the container after the wizard**. Confirm that it shows **Running** in Container Manager.

### 5. Open the dashboard and set up Fastmail

On a device on your home network, open:

```text
http://YOUR-SYNOLOGY-ADDRESS:3000
```

Use the same NAS address you use for DSM, with the local port you chose in the wizard. Sign in using the `PODCAST_ADMIN_PASSWORD` you set. The dashboard is HTTP in this setup; use a trusted local network, or use HTTPS through a trusted reverse proxy or a VPN when connecting remotely or entering credentials.

Open **Publishing settings** and enter your Fastmail username, app password, WebDAV folder paths, and the matching public folder URLs. Replace the example paths and URLs below with your own:

| Field | Example |
| --- | --- |
| WebDAV feed folder | `user.example.com/files/podcasts` |
| Public feed folder URL | `https://feeds.example.com/private/cleaned/` |
| WebDAV media folder | `user.example.com/files/podcasts/media` |
| Public media folder URL | `https://feeds.example.com/private/cleaned/media/` |

WebDAV fields also accept full HTTPS WebDAV URLs. The public URLs must serve the same Fastmail folders as the WebDAV paths. Save the settings. The app encrypts the saved Fastmail password, but its encryption keys are stored in the same `/data` folder. Anyone who can read both can recover the password, so restrict access to the NAS folder and its backups.

For example, add `https://atp.fm/rss`, enable chapter removal, choose **Starts with**, enter `Sponsor` and `Store` on separate lines, and set the recent-episode count to `2`. The filters and title can be edited later.

Select **Process now** and watch the stage and progress on the show card. After a successful publish, the card says **Published to Fastmail** and **Copy feed URL** copies the public feed URL. Check that URL and a cleaned episode outside your home network, then follow the new feed in Apple Podcasts and test syncing and playback on the Watch. The app creates a new tokenized feed URL; it does not replace an existing subscription automatically. Apple Watch-specific feed rewriting is not yet implemented.

The word `private` and a random token in generated URLs do not require a password: anyone with a URL can access that file. Keep feed and media URLs private.

### 6. Scheduling and everyday use

The schedule is **built into the running container**. It checks for work every five minutes and, by default, refreshes each show about 60 minutes after its last successful run. If the NAS was off, due work is picked up after the app starts. A separate DSM Task Scheduler entry is not needed. Fixed times of day are not currently supported.

**Process now** queues a manual run. Saving show settings also queues one. Existing cleaned media is reused when the source and chapter rules are unchanged. **Activity** shows schedule checks and run outcomes for 30 days.

The interval can be changed by adding `PODCAST_REFRESH_INTERVAL_MINUTES` in the container's Environment settings and applying the change by recreating the container. Valid values are `5` to `10080`; `720` is approximately 12 hours. Keep the same `/data` mount when recreating a container.

### 7. Back up, update, and troubleshoot

- **Back up:** Stop the container, then copy the **whole** NAS data folder, including `keys`, `publishing.protected`, `shows.json`, `activity.json`, feed snapshots, and `processed`. Keep the backup private. Keep your dashboard password separately. Start the container again after the copy.
- **Move existing Mac data:** If you used the **Docker version** on your Mac, its mounted `data` folder contains its settings and keys. Stop that container and copy the entire folder securely into the NAS folder you will mount at `/data`, before starting the new container. Do not overwrite an existing NAS data folder without first backing it up. Data from the earlier `dotnet run` preview may be in a different folder and isn't automatically included in the Docker image.
- **Update the image:** Back up data first. Build and save the new ARM64 image on the Mac, load it on the NAS, and recreate the container using the new image and the same `/data` mount, password, port, resource limits and restart setting. With a Compose project, load the image using the same tag as the project and run `sudo docker compose up -d --no-build --force-recreate` from the project folder. Importing an image alone does not replace a container.
- **Dashboard doesn't open:** Check that the container is Running, the local port maps to container port `8080`, and your Mac can reach the NAS. Open the container's **Log** in Container Manager for errors.
- **Can't sign in:** Check the complete environment variable name `PODCAST_ADMIN_PASSWORD` and the value configured for this container. It is separate from your Fastmail password.
- **Feed isn't on Fastmail:** Check the status on the show card and the **Activity** page. If it says **Local feed only**, configure Publishing settings. If publication fails, check the WebDAV paths, public URL mapping, and Fastmail credentials. A failed verification may occur after a remote file has changed.
- **Audio doesn't clean:** Chapter removal requires embedded chapter markers, matching rules, FFmpeg, and working media upload/public URLs. Check the processing stage and error in the dashboard. See `CHAPTER-CLEANING.md` for the padding setting and limitations.

## Raspberry Pi 4: Docker Compose

Use a **64-bit** Raspberry Pi OS, Docker Engine and the Docker Compose plugin. Extract the source to a restricted project folder, for example `~/podcast-studio`, and open a terminal in the folder containing `compose.yaml` and `Dockerfile`.

For a **new installation**, create the data folder and an environment file with a random dashboard password:

```sh
cd ~/podcast-studio
mkdir -p data
chmod 700 data
umask 077
printf 'PODCAST_ADMIN_PASSWORD=%s\nPODCAST_REFRESH_INTERVAL_MINUTES=60\n' "$(openssl rand -hex 24)" > .env
chmod 600 .env
```

This command replaces an existing `.env`; do not run it over an existing installation. Read `cat .env` privately to see the generated dashboard password. Keep `.env`, the data directory, and backups private.

Build and start the container, then check its logs:

```sh
docker compose up -d --build
docker compose logs --tail=100
```

Open `http://YOUR-PI-ADDRESS:3000` on the trusted LAN, sign in, and configure Fastmail as described above. Use HTTPS or a VPN for remote dashboard access. The same built-in schedule and **Process now** button apply; no Pi cron entry is needed. To change the interval, update `PODCAST_REFRESH_INTERVAL_MINUTES` in `.env` and run `docker compose up -d` to apply the new environment.

For updates, stop the app with `docker compose stop`, back up the complete `data` folder and preserve `.env`, update the source, then run `docker compose up -d --build`. Restart with `docker compose start` after a backup. This Pi installation path has not yet been verified on an actual Pi 4.
