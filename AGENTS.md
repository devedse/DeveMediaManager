# Working on DeveMediaManager

- `DeveMediaManager`: the API, the sync and the services. `DeveMediaManager.Data`: the database. `DeveMediaManager.Web`: the Vue frontend. `DeveMediaManager.FakeServices`: stand-ins for Plex, Sonarr and the others.
- Everything the app does goes through `IActivityRunner`, with a reason the user understands. Anything that removes or changes files must run inside it. The build refuses direct calls to `File.Delete` and the like.
- A new service is one class that implements `IServiceIntegration` and what it provides (`ILibrarySource`, `IWatchHistorySource`, …), plus one line in `ServiceRegistration`. The Services page follows by itself.
- When a service can't be reached, keep what is stored. Missing data must never look like "nobody watched this". When it isn't certain, say so with `Doubt`, and no rule removes it by itself.
- Everything that removes starts on Manual. Auto is a choice per rule, per tracker or per page, and first shows what it would remove. Before removing, check again: what was found may have changed. When someone changes something that decides what is found, such as a service or a setting, `AutoPauser` makes Auto wait until they looked at the list.
- Torrents of a tracker without a rule, and torrents of which something was never imported, only go when someone chooses them by hand.
- Look at what else goes with it: Radarr and Sonarr remove the whole folder, two torrents can have the same files, and the library can point to a download with a symbolic link.
- Only say that space came back when it did: not for a file that something else still uses, or that went to a recycle bin.
- Settings of a feature are on its own page, not on the Settings page.
- API keys and passwords are encrypted in the database and never sent to the browser or written to a log.
- Examples, tests and screenshots only use made-up names and titles. Only `lab` has a few real titles in the public domain, because the real services look them up.
- After changing the model: `dotnet ef migrations add <Name> --project DeveMediaManager.Data`. A migration can have lines that were added by hand, so don't make an existing one again.
- A service that answers with an error, half a list or something odd must never look like an empty library. Check the answer, keep what is stored and say so in the activity.
- Nothing on a page may move after it is drawn. While something loads, `PlaceHolder` takes the same space as what comes in its place. The browser tests measure this on every page.
- Colors come from the variables in `styles.css`, so every page works in the light and the dark theme.
- Tests: `dotnet test --project DeveMediaManager.Tests/DeveMediaManager.Tests.csproj`, and in `DeveMediaManager.Web`: `npm test`, and after a build of both sides `npm run test:e2e` (the first time also `npx playwright install chromium`). `docker/test.sh <image>` tries out an image.
- A test fails on everything it doesn't expect: an error on the screen, a request that fails, or a warning in the log of the app. Say so with `expecting` (browser) or empty `TestApp.Problems` (backend) when it has to go wrong.
- `lab/lab.mjs` starts the real services and `lab/test.mjs` tries the app on them. Run it after changing what is sent to a service. When a real service does something the fakes don't, teach it to the fakes too.
