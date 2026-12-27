<p align="center"><img src="DeveMediaManager.Web/public/logo.svg" alt="" width="220"></p>

# DeveMediaManager

See what is in your Plex library and who actually watched it, and free up disk space, manually or with your own rules.

![Movies that take a lot of space and were not watched for a year](docs/movies.png)

## What it does

- **Movies and series in one table**: size, last watched, watched by, requested by, and 20 more columns if you want them.
- **Instant filters**: drag a slider or enter an exact value, and the list and its total size update right away.
- **Rules**: save your filters as a rule. Every rule is a tab that shows which titles match right now.
- **Removing**: movies, whole series or single seasons. They are also removed from Radarr or Sonarr, added to the import list exclusions, and can be requested again in Seerr.
- **Excluding**: exclude a title from one rule or from all rules, and hide excluded titles from the list. You can also exclude a whole Plex library, such as recordings or home videos.
- **Last year**: who watched what, week by week.
- **Torrents**: see which torrents your library still uses. Add a rule for a tracker, such as "after 14 days of seeding or a ratio of 1", to remove the ones that are no longer needed. qBittorrent removes the torrent and deletes its files, and DeveMediaManager waits until that is done before it starts with the next one.
- **Leftovers**: files that Usenet downloads left behind, failed downloads, files that are not part of any torrent, and fake "movies" that contain an executable.
- **Duplicates**: replaces videos, music and archives that are stored more than once with hardlinks.
- **Activity**: everything DeveMediaManager did, with the reason, the files and how much space it freed up.

It works with Plex, Radarr, Sonarr, Tautulli, Seerr (or Overseerr/Jellyseerr), qBittorrent and NZBGet. Connect only the ones you use, and as many servers of each as you like.

![Torrents, with what your library still uses](docs/torrents.png)

![Who watched what in the last year](docs/last-year.png)

## Nothing is removed without your approval

- **Everything starts on Manual.** DeveMediaManager only shows what can be removed until you remove it or turn on Auto.
- **Auto is a choice per rule, per tracker and per page.** Before you turn it on, you see exactly what it would remove right now and how much space that frees up.
- **Auto pauses** when a service is unavailable, when the watch history is missing, when your media folder is suddenly missing, or when a rule matches far more titles than before. The page tells you why.
- **Auto also pauses** when you connect or disconnect a service, or change what counts as watched. That can change the list, so you review it first.
- **Auto never removes** torrents from a tracker without a rule, downloads that were never fully imported, titles that someone is watching right now, titles with an incomplete watch history, or anything you excluded.
- You can turn off the pages you don't need.

![A rule that removes titles automatically](docs/rule.png)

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

Movies and series can be removed without it, because Radarr, Sonarr or Plex does that. For **torrents**, **leftovers** and **duplicates**, DeveMediaManager needs access to the files. Mount **one** folder that contains both your media and your downloads:

```yaml
    volumes:
      - ./config:/config
      - /path/to/your/data:/media
```

- Don't mount your media and your downloads separately. Hardlinks don't work between two mounts, and DeveMediaManager can't tell which files belong together then.
- The folder can have a different path in your other containers. DeveMediaManager detects this automatically. Check **Settings → Folders** if a folder isn't found.
- To use the same path as in your other containers, mount it there and set `MediaDirectory`:

  ```yaml
      environment:
        MediaDirectory: /data
      volumes:
        - ./config:/config
        - /path/to/your/data:/data
  ```

  This is optional. It makes paths in the activity the same everywhere, and symbolic links with a full path always work.
- The user that runs the container needs permission to read all of it. If a library folder can't be read, no torrents or leftovers are marked as unused, and **Settings → Folders** shows which folder it is and how to fix it. If it belongs to a Plex library that DeveMediaManager doesn't need, exclude that library under **Services → Plex**.
- Don't mount it read-only (`:ro`), or DeveMediaManager can't clean up anything. Everything stays on Manual until you turn on Auto.
- `PUID` and `PGID` need permission to change those files. Usually they are the same as for Radarr and Sonarr.
- If Radarr, Sonarr or qBittorrent uses a recycling bin, the space is freed when that is emptied.

![Where the disk space goes](docs/overview.png)

## Good to know

- **Updating from an older version?** Your settings are kept. New features start on Manual, so nothing is removed until you choose to.
- **Connect Plex, and Tautulli if you have it.** Without Plex, rules that use watch history don't remove anything. Plex only remembers what was watched to the end. Tautulli also knows what was partly watched.
- **Titles that aren't found in Plex can only be removed manually** when a rule uses watch history, because it is unknown whether they were watched. The rule tells you how many there are.
- **Rules look at whole series.** Single seasons can only be removed manually. A series with a new season counts as new: the filter uses the date of its newest episode.
- **Give every movie and series its own folder.** Radarr and Sonarr delete the whole folder with everything in it. With the media folder mounted, DeveMediaManager checks that first, and a rule skips the title if its folder contains another video.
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
