# Perfect Pod on a Raspberry Pi, with temporary files on Synology

This guide runs Perfect Pod and FFmpeg on a Raspberry Pi 4 and keeps temporary audio on a Synology shared folder. Completed audio and feeds are uploaded to Fastmail. The Pi dashboard is available on your local network; the NAS does not need to be exposed to the internet.

This setup has been tested on a Pi 4 with a Synology share. If you are migrating from another app, verify a separate test feed before switching your subscriptions. The NAS must stay on and reachable while a job runs. Network and NAS disk activity can still affect its responsiveness.

If the Pi also runs a DNS service, protect its resources during testing. A heavily loaded Pi could affect name lookups for your network, so the example below starts with limits and asks you to check DNS during the first run. These limits reduce competition for resources; they cannot guarantee DNS availability.

## 1. Prepare the Synology

This example uses `smb://nas.example.local/data`. Replace `nas.example.local` with your NAS hostname or reserved IP address. Create a `perfect-pod-temp` folder inside the `data` share. Allow several GB of free space: processing may temporarily keep the source, intermediate and final audio files, and output sizes vary. The app currently has no 400 MB download limit.

SMB must be enabled under **File Services**. Create a dedicated DSM user with permission to access the `data` share and read/write the `perfect-pod-temp` folder. Check its DSM permissions to ensure it cannot access other folders unnecessarily. Do not make the share public on the internet.

## 2. Prepare the Pi

Connect to the Pi over SSH. Check the operating system architecture and Docker:

```sh
uname -m
docker --version
docker compose version
```

The architecture should be `aarch64` for the ARM64 image. Docker Engine and the Compose plugin must be installed; if either command is missing, install them first. Commands below use `sudo docker`, so adding your user to the Docker group is not necessary.

Check that Docker supports memory limits with `sudo docker info`. Investigate any warning saying `No memory limit support` before continuing: the container limit below will not protect the Pi if it cannot be enforced.

Install the SMB mount tools:

```sh
sudo apt update
sudo apt install cifs-utils
sudo mkdir -p /mnt/perfect-pod-temp
```

Create a credentials file. In the editor enter the dedicated DSM account, not your dashboard or Fastmail credentials:

```sh
sudo nano /etc/perfect-pod-smb-credentials
```

```text
username=YOUR_NAS_USER
password=YOUR_NAS_PASSWORD
```

Save with **Ctrl+O**, Enter, then **Ctrl+X**. Restrict access:

```sh
sudo chmod 600 /etc/perfect-pod-smb-credentials
```

Edit the Pi's mount configuration:

```sh
sudo nano /etc/fstab
```

Add this line, replacing the example hostname and share name with yours:

```text
//nas.example.local/data /mnt/perfect-pod-temp cifs credentials=/etc/perfect-pod-smb-credentials,vers=3.0,_netdev,nofail,x-systemd.requires=network-online.target,uid=0,gid=0,file_mode=0600,dir_mode=0700 0 0
```

Save, then mount and verify the share. Run these first:

```sh
sudo systemctl daemon-reload
sudo mount /mnt/perfect-pod-temp
findmnt /mnt/perfect-pod-temp
```

Check that `findmnt` shows your configured NAS share as the source. **Stop here if mounting fails or it shows a different source.** Check the NAS name, SMB service and account permissions. If the `.local` name doesn't resolve reliably, replace `nas.example.local` in the fstab entry with the NAS's reserved local IP address.

Once the share is confirmed mounted, check the folder and test writing inside it:

```sh
sudo ls -ld /mnt/perfect-pod-temp/perfect-pod-temp
sudo sh -c 'echo test > /mnt/perfect-pod-temp/perfect-pod-temp/write-test && cat /mnt/perfect-pod-temp/perfect-pod-temp/write-test && rm /mnt/perfect-pod-temp/perfect-pod-temp/write-test'
```

The write test should print `test`. **Stop here if either command fails.** Check that the folder exists and the NAS account has permission. The Pi mounts the share at `/mnt/perfect-pod-temp` and the additional `/perfect-pod-temp` is the folder inside it. `nofail` allows the Pi itself to boot when the NAS is unavailable; the startup service below separately checks the mount before it starts the app.

## 3. Copy the image to the Pi

Use the `podcast-studio-arm64.tar` image you built on your Mac, provided it contains the version you want to test. On the Mac, in the folder containing the tar file, run (replace the username and host):

```sh
scp podcast-studio-arm64.tar YOUR_PI_USER@YOUR_PI_ADDRESS:~/
```

Back on the Pi, import and inspect it:

```sh
sudo docker load -i ~/podcast-studio-arm64.tar
sudo docker image inspect podcast-studio:local --format '{{.Os}}/{{.Architecture}}'
```

It should print `linux/arm64`. The image contains FFmpeg and .NET. The tar does not include your settings. After verifying the import, you can remove your copied tar from the Pi to recover SD-card space.

## 4. Configure the app

Create a new private working directory and dashboard password. Run these commands only for a **new installation**; they replace an existing `.env`:

```sh
mkdir -p ~/perfect-pod/data
cd ~/perfect-pod
chmod 700 . data
umask 077
printf 'PODCAST_ADMIN_PASSWORD=%s\nPODCAST_REFRESH_INTERVAL_MINUTES=60\n' "$(openssl rand -hex 24)" > .env
chmod 600 .env
```

Use `cat ~/perfect-pod/.env` privately to read the dashboard password. Keep it and the data folder private. For this first test, use fresh settings instead of copying the Synology installation, so it cannot inadvertently publish to the same feed.

Create `~/perfect-pod/compose.yaml` with `nano ~/perfect-pod/compose.yaml` and paste:

```yaml
services:
  perfect-pod:
    image: podcast-studio:local
    container_name: perfect-pod
    mem_limit: 1g
    cpus: 1.0
    restart: "no"
    ports:
      - "3000:8080"
    environment:
      PODCAST_ADMIN_PASSWORD: ${PODCAST_ADMIN_PASSWORD:?Set a dashboard password in .env}
      PODCAST_REFRESH_INTERVAL_MINUTES: ${PODCAST_REFRESH_INTERVAL_MINUTES:-60}
    volumes:
      - ./data:/data
      - type: bind
        source: /mnt/perfect-pod-temp/perfect-pod-temp
        target: /tmp
        bind:
          create_host_path: false
```

The image already sets `PODCAST_DATA=/data`. Both the chapter processor and FFmpeg's working files use `/tmp`, mapped to the `perfect-pod-temp` folder inside the NAS `data` share. The app's configuration, keys and activity log remain on the Pi's SD card, as do Docker's image and normal logs; this setup avoids the **large temporary audio** writes to the SD card, not every write.

The 1 GB memory limit applies to the whole container, including Perfect Pod and FFmpeg. The CPU limit allows up to the equivalent of one CPU core across the container. These are initial test settings, not guarantees: a memory-heavy episode can still fail, and disk, network, swap and other workloads can affect DNS. Docker's swap settings are separate from the memory limit, so this setting alone does not guarantee zero swap use.

## 5. Start and test manually

Before every manual start, confirm the NAS share is mounted and check its source matches your configured NAS share. **Do not continue if the command fails or shows a different source**:

```sh
findmnt --mountpoint /mnt/perfect-pod-temp
```

```sh
cd ~/perfect-pod
sudo docker compose up -d --no-build
sudo docker compose logs --tail=100
```

Open `http://YOUR-PI-ADDRESS:3000` on your trusted home network and sign in with the password in `.env`. HTTP does not encrypt credentials; use a trusted LAN, or HTTPS/VPN for remote access.

Configure Fastmail publishing using **separate existing test folders** for both feed and media and their corresponding public URLs. Ensure these do not overlap with the original PodCleaner's production files. Saving show settings can start a run automatically. Add a test show with chapter removal and one recent episode, then use **Process now** if needed. Check Activity and container logs, listen around edited boundaries, and test the resulting feed in Apple Podcasts before changing anything in production. Activity shows scheduler checks and run outcomes; detailed processing stages are in container logs. Older images will not contain these logging improvements.

On the Pi, monitor while it runs:

```sh
sudo docker stats perfect-pod
```

Press **Ctrl+C** to leave the display; it does not stop the container. Check whether the NAS and SMB shares remain responsive. The numbers are observations, not a guaranteed maximum for a larger episode. To stop the app, run `cd ~/perfect-pod && sudo docker compose stop`.

Before starting the episode and again while it processes, check that a device using the Pi for DNS can open a few websites it does not have cached. You can also check Pi memory and swap with `free -h`. If DNS or the Pi becomes sluggish, stop Perfect Pod with the command above and investigate before enabling unattended runs. `sudo docker inspect perfect-pod --format 'Memory={{.HostConfig.Memory}} NanoCPUs={{.HostConfig.NanoCpus}}'` should show `1073741824` bytes and `1000000000` nano-CPUs for these limits; `sudo docker info` should not report that memory limits are unsupported.

## 6. Start automatically after reboot

Do this only after the manual test works. This service attempts to mount the NAS share before starting Perfect Pod and checks that it is a mount point. Docker's own restart policy is intentionally disabled, so it cannot bypass this check at boot.

Find your absolute project path with `realpath ~/perfect-pod`. Create the service file:

```sh
sudo nano /etc/systemd/system/perfect-pod.service
```

Paste the following, replacing `/home/YOUR_PI_USER/perfect-pod` with the path printed above:

```ini
[Unit]
Description=Perfect Pod
Wants=network-online.target
After=network-online.target docker.service
Requires=docker.service
RequiresMountsFor=/mnt/perfect-pod-temp

[Service]
Type=oneshot
RemainAfterExit=yes
WorkingDirectory=/home/YOUR_PI_USER/perfect-pod
ExecStartPre=/usr/bin/mountpoint -q /mnt/perfect-pod-temp
ExecStartPre=/usr/bin/test -d /mnt/perfect-pod-temp/perfect-pod-temp
ExecStart=/usr/bin/docker compose up -d --no-build
ExecStop=/usr/bin/docker compose stop
TimeoutStartSec=180

[Install]
WantedBy=multi-user.target
```

Save it, then enable and start the service:

```sh
sudo systemctl daemon-reload
sudo systemctl enable --now perfect-pod.service
sudo systemctl status perfect-pod.service
```

Check that the service is active and the container is running with `sudo docker ps`. Reboot the Pi when convenient and check both again. If the NAS is offline during startup, the service can fail rather than starting the container; after the NAS is back, mount the share and run `sudo systemctl start perfect-pod.service`. The mount check does not protect against a share dropping during a running job. Stop processing if the NAS becomes unavailable.

While the container runs, Perfect Pod handles its own schedule: it checks every five minutes and defaults to an approximately hourly refresh. A separate cron job is not required. The `oneshot` service starts the container but does not monitor its health or automatically restart it if the app crashes; inspect `sudo docker ps -a` and logs when troubleshooting.

## 7. Move to production and maintain it

After successful manual and reboot tests, stop the old PodCleaner schedule before pointing Perfect Pod at production destinations. Generated feed URLs differ from the old feed; verify the new URL and subscription before retiring the old one. Never let both jobs write the same remote files simultaneously.

Back up the complete `~/perfect-pod/data` folder and `.env` securely after stopping the service; the data includes both protected publishing credentials and the keys needed to decrypt them. Save the NAS credentials separately. Keep backups private.

To update, stop the service, back up the data, import a newly built ARM64 image, then recreate the existing container with `sudo docker compose up -d --no-build --force-recreate` from the project directory **only after confirming the NAS share is mounted**. Check logs. Restart the service afterwards. Do not delete the persistent data folder.

Useful checks:

```sh
findmnt /mnt/perfect-pod-temp
sudo systemctl status perfect-pod.service
sudo journalctl -u perfect-pod.service -n 100 --no-pager
cd ~/perfect-pod && sudo docker compose logs --tail=100
```

Logs and feed URLs can contain private information; redact secrets and tokens before sharing them. Temporary files are normally cleaned up, but an abrupt shutdown can leave files in the share. Inspect them before removing anything, and clean up only when no job is running.
