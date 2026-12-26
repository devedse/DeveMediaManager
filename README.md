<p align="center"><img src="DeveMediaManager.Web/public/logo.svg" alt="" width="220"></p>

# DeveMediaManager

See what is in your Plex library, how much space it takes, who asked for it and who actually watched it.

![Movies that take a lot of space and were not watched for a year](docs/movies.png)

## What it does

- **Movies and series in one table**: size, last watched, watched by, requested by, and 20 more columns if you want them.
- **Instant filters**: drag a slider or type an exact value, and the list and the total size follow right away.
- **The last year at a glance**: who watched what, and when.
- **Downloads**: what your torrent and Usenet clients have, how big it is and which tracker it came from.
- **A clear log**: everything the app does, with the reason and the result.

It works with Plex, Radarr, Sonarr, Tautulli, Seerr (or Overseerr/Jellyseerr), qBittorrent and NZBGet. You choose which ones you connect, and you can connect more than one of each.

![Who watched what in the last year](docs/last-year.png)

Still to come: removing titles by hand or by rule, cleaning up torrents per tracker, and finding duplicate files. **The app only reads. It does not delete or change anything in your library or your services yet.**

## Set it up

1. Save this as `docker-compose.yml`:

   ```yaml
   services:
     devemediamanager:
       image: ghcr.io/devedse/devemediamanager:latest
       container_name: devemediamanager
       environment:
         PUID: 1000 # The user and group that own the config folder. The app runs as them.
         PGID: 1000
         TZ: Etc/UTC
       volumes:
         - ./config:/config
       ports:
         - "8080:8080"
       restart: unless-stopped
   ```

2. Run `docker compose up -d`.
3. Open `http://<your server>:8080` and create your account. Do this right away: the first visitor gets to choose the password.
4. Go to **Services** and connect your apps. Do you use Maintainerr? Then choose **Import from Maintainerr** and most of it is filled in for you.

![The Services page](docs/services.png)

## Good to know

- **Update**: `docker compose pull`, and then `docker compose up -d`.
- **Backup**: everything is in the `config` folder. It also holds the key that your API keys and passwords are encrypted with, so keep it to yourself. To store that key somewhere else, mount a second folder and set `KeysDirectory` to its path in the container.
- **Forgot your password?** Run `docker exec devemediamanager reset-password`.
- **Behind a reverse proxy**: add `ASPNETCORE_FORWARDEDHEADERS_ENABLED: "true"`, so the log shows the address of the visitor and not of the proxy.

## Development

You need the .NET 11 SDK and Node.js 26.

```
cd DeveMediaManager.Web && npm install && cd ..
dotnet run --project DeveMediaManager.AppHost
```

This starts the app together with fake services full of made-up titles, so you don't need a real library. Their addresses are `http://localhost:5220/plex`, `/radarr`, `/sonarr` and so on. The key, username and password are all `demo`. `http://localhost:5220/maintainerr` has settings to import.
