<p align="center"><img src="DeveMediaManager.Web/public/logo.svg" alt="" width="220"></p>

# DeveMediaManager

See what is in your Plex library and who actually watched it, and get your disk space back: by hand, or by rules that you make yourself.

![Movies that take a lot of space and were not watched for a year](docs/movies.png)

## What it does

- **Movies and series in one table**: size, last watched, watched by, requested by, and 20 more columns if you want them.
- **Instant filters**: drag a slider or type an exact value, and the list and the total size follow right away.
- **Rules**: save your filters as a rule. Every rule is a tab that shows what it finds right now.
- **Removing**: movies, whole series or single seasons. They also go from Radarr or Sonarr, import lists don't add them again, and people can request them again in Seerr.
- **Excluding**: keep a title out of one rule, or out of everything. A Plex library with recordings or home videos can be left out completely.
- **Last year**: who watched what, week by week.
- **Torrents**: what your library still uses and what it doesn't. Give a tracker a rule, such as "after 14 days or a ratio of 1", and what is no longer needed can go after that.
- **Leftovers**: what stays behind after Usenet downloads, failed downloads, files that no torrent has, and "movies" with a program in them.
- **Duplicates**: videos, music and archives that are on your disk twice become one file that is in both places.
- **A clear log**: everything the app does, with the reason, the files and how much space came back.

It works with Plex, Radarr, Sonarr, Tautulli, Seerr (or Overseerr/Jellyseerr), qBittorrent and NZBGet. You choose which ones you connect, and you can connect more than one of each.

![Torrents, with what your library still uses](docs/torrents.png)

![Who watched what in the last year](docs/last-year.png)

## Nothing goes without you

- **Everything starts on Manual.** Then the app only shows what can go, and removes something when you say so.
- **Auto is a choice per rule, per tracker and per page.** Before you turn it on, you see the list of what would go right now and how big it is.
- **It stops by itself** when a service can't be reached, when the watch history is missing, when your media folder is suddenly gone, or when a rule finds far more than before. Then it tells you why.
- **It waits for you** when you connect or disconnect a service, or change what counts as watched. The list can be different after that, so you look at it first.
- **By itself it never touches** torrents of a tracker without a rule, downloads of which something was never imported, what someone is watching right now, what may have been watched without the app knowing it, or what you excluded.
- Pages that you don't need can be turned off.

![A rule that removes by itself](docs/rule.png)

## Set it up

1. Save this as `docker-compose.yml`:

   ```yaml
   services:
     devemediamanager:
       image: ghcr.io/devedse/devemediamanager:latest
       container_name: devemediamanager
       environment:
         PUID: 1000 # The user and group that own the config folder and your media. The app runs as them.
         PGID: 1000
         TZ: Etc/UTC
       volumes:
         - ./config:/config
         # Optional, see "Your media folder" below:
         # - /path/to/your/data:/media
       ports:
         - "8080:8080"
       restart: unless-stopped
   ```

2. Run `docker compose up -d`.
3. Open `http://<your server>:8080` and create your account. Do this right away: the first visitor gets to choose the password.
4. Go to **Services** and connect your apps. Do you use Maintainerr? Then choose **Import from Maintainerr** and most of it is filled in for you.

![The Services page](docs/services.png)

## Your media folder

Movies and series can be removed without it, because Radarr, Sonarr or Plex does that. For **torrents**, **leftovers** and **duplicates** the app has to see the files. Mount **one** folder that has both your media and your downloads in it:

```yaml
    volumes:
      - ./config:/config
      - /path/to/your/data:/media
```

- Don't mount your media and your downloads separately. A file can't be linked from one mount to another, and then the app can't see what belongs together either.
- It doesn't matter what your other containers call that folder. The app finds out by itself what is where. See **Settings → Folders** if something isn't found.
- Do you want the same path here as in your other containers? Then mount it there, and tell the app with `MediaDirectory`:

  ```yaml
      environment:
        MediaDirectory: /data
      volumes:
        - ./config:/config
        - /path/to/your/data:/data
  ```

  It isn't needed, but then a path in the log is the same everywhere, and links in your library that have a full path in them always work here too.
- The user that the container runs as has to be able to read all of it. When it can't look in a folder of your library, no torrent or leftover is called unneeded, and **Settings → Folders** says which folder that is and what to do. Is it a Plex library that this app doesn't have to look at? Then leave it out under **Services → Plex**.
- Don't make it read-only (`:ro`), or the app can only look and not clean up. Everything stays on Manual until you say otherwise.
- `PUID` and `PGID` have to be a user that may change those files, usually the same as for Radarr and Sonarr.
- Does Radarr, Sonarr or qBittorrent use a recycle bin? Then the space comes back when that is emptied.

![Where the disk space goes](docs/overview.png)

## Good to know

- **Coming from an older version?** Your settings stay. Everything new starts on Manual, so nothing is removed until you choose to.
- **Connect Plex, and Tautulli if you have it.** Without Plex, rules about who watched what do nothing. Plex by itself only remembers what someone watched to the end. Tautulli also knows what was half watched.
- **What can't be found in Plex only goes by hand** when a rule is about watching, because nobody knows whether someone watched it. The rule says which titles these are.
- **Rules look at whole series.** Single seasons can only be removed by hand. A series with a new season counts as new: the filter looks at its newest episode.
- **Give every movie and series a folder of its own.** Radarr and Sonarr remove the whole folder, with everything in it. With the media folder connected, the app checks that first, and a rule leaves the folder alone when there is another video in it.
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

`lab/lab.mjs` starts the real Radarr, Sonarr, Plex, Tautulli, Seerr, qBittorrent and NZBGet with a tiny library, and `lab/test.mjs` lets the app loose on it. You need Docker for that, and no accounts:

```
dotnet build
node lab/lab.mjs up
node --test lab/test.mjs
node lab/lab.mjs down
```
