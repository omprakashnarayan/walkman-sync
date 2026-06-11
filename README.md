# Walkman Sync

Walkman Sync is a Windows 10/11 application for recreating Spotify Liked Songs and selected
playlists on a Sony NW-A45 using audio files already managed by Lidarr.

Spotify is used only for metadata and playlist order. The application does not download Spotify
audio, bypass DRM, or modify Walkman firmware. File synchronization to the NW-A45 is USB-only.

## Components

- `WalkmanSync.App`: WPF desktop application.
- `WalkmanSync.Cli`: diagnostics, matching, planning, backup, and sync commands.
- `WalkmanSync.Bridge`: read-only ASP.NET Core service for streaming Lidarr-managed files from Unraid.
- `WalkmanSync.Core`: shared contracts and models.
- `WalkmanSync.Infrastructure`: Spotify, Lidarr, matching, USB sync, backup, device, and firmware services.

## Windows setup

1. Build or publish with the .NET 10 SDK:

   ```powershell
   dotnet build WalkmanSync.slnx
   .\scripts\publish.ps1
   ```

2. Create a Spotify developer application. Register this loopback redirect:

   ```text
   http://127.0.0.1/callback/
   ```

   Spotify permits a dynamically allocated port for an explicit loopback IP. Enter the client ID
   in the desktop application.

3. Enter the HTTPS Lidarr URL, Lidarr API key, HTTPS bridge URL, and bridge token.

Secrets and Spotify tokens are stored in Windows Credential Manager. Non-secret settings, SQLite
history, manual matches, and the firmware checksum allowlist are stored under:

```text
%LOCALAPPDATA%\WalkmanSync
```

## Unraid bridge

The bridge does not accept filesystem paths from Windows. It accepts a Lidarr track-file ID,
resolves the path through Lidarr, maps it to a configured read-only mount, verifies that the
resolved path remains under that mount, and then enables HTTP range streaming.

1. Copy `deploy/unraid/.env.example` to `.env` and set a long random bridge token and Lidarr API key.
2. Adjust the music volume and Docker network in `deploy/unraid/docker-compose.yml`.
3. Start the service:

   ```bash
   docker compose -f deploy/unraid/docker-compose.yml up -d --build
   ```

4. Publish the service through an HTTPS reverse proxy. The sample compose file binds only to
   `127.0.0.1:5080` so it is not directly exposed to the LAN.

The `/music` mount must remain read-only.

## Sync behavior

- Exact ISRC matches are preferred.
- Otherwise normalized title, artist, album, and duration are scored.
- Ambiguous matches require manual approval.
- Missing tracks can be reviewed and queued as albums in Lidarr.
- Files are copied unchanged to `MUSIC\Spotify Sync`.
- Playlists are UTF-8 M3U files and are split at 999 entries.
- Interrupted downloads remain as `.partial` files and resume through bridge range requests.
- Optional pruning deletes only paths recorded in `.walkman-sync\manifest.json`.

## Device and firmware safety

Normal sync uses ordinary removable-drive access. Device inspection may attempt Sony's read-only
DNK SCSI queries for serial, product, model ID, destination, and update filename. Failure falls back
to Windows volume information and never blocks file sync.

The firmware page only launches an external `.exe`. It never sends firmware-write or NVP-write
commands. A package must have its exact SHA-256 checksum explicitly trusted, a backup must be
confirmed, and the matching MrWalkman A50-port StockRevert requirement must be acknowledged.

## CLI

```text
walkmansync devices
walkmansync inspect [storage-root]
walkmansync connections
walkmansync match
walkmansync plan <storage-root>
walkmansync sync <storage-root> [--prune]
walkmansync backup <storage-root> <destination>
walkmansync logs
```

The CLI shares settings and Windows Credential Manager entries with the desktop application.
For portable diagnostics, `WALKMANSYNC_DATA_DIR` can override the non-secret data directory.
