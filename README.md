# DeveMediaManager

See what is in your Plex library, how much space it takes, who asked for it and who actually watched it.

![Movies with filters](docs/movies.png)

## What it does

- **Movies and series in one table**: size, last watched, watched by, requested by, and more columns if you want them.
- **Instant filters**: drag a slider and the list and the total size follow right away.
- **The last year at a glance**: who watched what, and when.
- **A clear log**: everything the app does, with the reason and the result.

It works with Plex, Radarr, Sonarr, Tautulli, Seerr (or Overseerr/Jellyseerr), qBittorrent and NZBGet. You choose which ones you connect.

![Who watched what in the last year](docs/last-year.png)

Still to come: removing titles by hand or by rule, cleaning up torrents per tracker, and finding duplicate files. The app does not delete anything yet.

## Set it up

1. Make a folder with an empty `config` folder in it, and save this next to it as `docker-compose.yml`:

   ```yaml
   services:
     devemediamanager:
       image: ghcr.io/devedse/devemediamanager:latest
       container_name: devemediamanager
       user: "1000:1000" # The user and group that own the config folder.
       environment:
         TZ: Etc/UTC
       volumes:
         - ./config:/config
       ports:
         - "8080:8080"
       restart: unless-stopped
   ```

2. Run `docker compose up -d`.
3. Open `http://<your server>:8080` and create your account. Do this right away: the first visitor gets to choose the password.
4. Go to **Services** and connect your apps. The library appears as soon as Radarr or Sonarr is connected.

Everything is stored in the `config` folder. To update, run `docker compose pull` and then `docker compose up -d`.

## Development

You need the .NET 11 SDK and Node.js 26.

```
cd DeveMediaManager.Web && npm install && cd ..
dotnet run --project DeveMediaManager.AppHost
```

This starts the app together with fake services full of made-up titles, so you don't need a real library. Their addresses are `http://localhost:5220/plex`, `/radarr`, `/sonarr` and so on. The key, username and password are all `demo`.
