# Publishing and chapter cleaning

Open **Publishing settings** in the signed-in dashboard to configure Fastmail. WebDAV folder fields accept either a Fastmail folder path from your old configuration or the complete HTTPS WebDAV URL. A folder path is automatically prefixed with `https://webdav.fastmail.com/`. Public folder fields require full HTTPS URLs. The app password is encrypted using ASP.NET Core Data Protection. The keys live in the application data folder alongside the encrypted settings. Protect that folder and its backups, and back up the keys and settings together. Use the dashboard over HTTPS or a VPN when connecting remotely. A person who can read both the encrypted settings and the keys can recover the password.

Replace the example paths and URLs below with your own:

- **Fastmail username:** the existing WebDAV username.
- **Fastmail app password:** the existing Fastmail app password. Leave this field empty when editing other settings to keep the saved password.
- **WebDAV feed folder URL:** `https://webdav.fastmail.com/user.example.com/files/podcasts/`.
- **WebDAV media folder URL:** `https://webdav.fastmail.com/user.example.com/files/podcasts/media/`.
- **Public media folder URL:** `https://feeds.example.com/private/cleaned/media/`.
- **Public feed folder URL:** `https://feeds.example.com/private/cleaned/`. Verify that newly uploaded files to the WebDAV folder appear there before switching subscriptions.

The WebDAV folders must already exist. After saving, use **Process now** on a show. A successful refresh publishes a feed named `private-<random-token>.xml`, verifies the public URL returns the uploaded RSS, and makes the dashboard's Copy feed URL button copy the public URL. An updated feed is staged and then moved into place using WebDAV `MOVE`. Verify Fastmail supports replacement and public access with a test folder before changing existing subscriptions. If staging or moving fails, the last published feed remains in place. If the final public verification fails, the remote file may already have changed, and the dashboard reports an error.

Files with `private` in the name and their random URLs are publicly accessible to anyone with those URLs. The word `private` is not access control. This app adds `itunes:block` to feeds to discourage public indexing by Apple. Original audio links in feed-only mode continue pointing to the podcast publisher and are not renamed.

Optional environment variables remain supported when no settings have been saved in the dashboard: `WEBDAV_USERNAME`, `WEBDAV_PASSWORD`, `WEBDAV_FEED_BASE_URL`, `PUBLIC_FEED_BASE_URL`, `WEBDAV_BASE_URL` (the media WebDAV folder), and `PUBLIC_MEDIA_BASE_URL`. Saving in the UI takes precedence. Do not commit credentials or share them in chat.

Chapter removal is optional per show. It inspects embedded chapters in the configured number of newest episodes that pass the episode filters. Titles are matched case-insensitively, with a choice of contains or starts-with, against the phrases in the form, one per line. For an ATP feed, choose two episodes, starts-with, and enter `Sponsor` and `Store` on separate lines. Previously processed episodes remain in the feed even when they fall outside the current processing window. With no match, the original enclosure remains in the feed. Edited media is uploaded and its public URL checked before the feed points to it. Confirm independently that your Fastmail public media URLs support HTTP byte ranges. Media files are currently retained until manually removed. Removing a referenced file breaks playback.

The extra time setting extends the end of every removed range. For example, 0.5 seconds cuts an extra half-second after the matching chapter. It can help with imprecise source markers, and it also removes that audio from the next chapter. Start at zero and adjust after listening. Changing a rule or the margin causes the selected episodes to be reprocessed. This version reads embedded chapter markers and does not read external Podcasting 2.0 chapter documents.

The app holds a lock in its data folder while it refreshes. It also prevents overlapping refreshes within one process. Use one app instance with one persistent data volume. For a local Mac run, install `ffmpeg` and `ffprobe` on your PATH as well as the .NET runtime. On a compatible Synology, the Dockerfile installs both inside the image. The service stores its feed snapshots, settings, keys, and processing cache in `PODCAST_DATA`, or in the app's default data folder if unset.
