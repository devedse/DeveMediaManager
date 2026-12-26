# Working on DeveMediaManager

- `DeveMediaManager`: the API, the sync and the services. `DeveMediaManager.Data`: the database. `DeveMediaManager.Web`: the Vue frontend. `DeveMediaManager.FakeServices`: stand-ins for Plex, Sonarr and the others.
- Everything the app does goes through `IActivityRunner`, with a reason the user understands. Anything that removes or changes files must run inside it. The build refuses direct calls to `File.Delete` and the like.
- A new service is one class that implements `IServiceIntegration` and what it provides (`ILibrarySource`, `IWatchHistorySource`, …), plus one line in `ServiceRegistration`. The Services page follows by itself.
- When a service can't be reached, keep what is stored. Missing data must never look like "nobody watched this".
- Settings of a feature are on its own page, not on the Settings page.
- API keys and passwords are encrypted in the database and never sent to the browser or written to a log.
- Examples, tests and screenshots only use made-up names and titles.
- After changing the model: `dotnet ef migrations add <Name> --project DeveMediaManager.Data`.
- A service that answers with an error, half a list or something odd must never look like an empty library. Check the answer, keep what is stored and say so in the activity.
- Nothing on a page may move after it is drawn. While something loads, `PlaceHolder` takes the same space as what comes in its place. The browser tests measure this on every page.
- Colors come from the variables in `styles.css`, so every page works in the light and the dark theme.
- Tests: `dotnet test --project DeveMediaManager.Tests/DeveMediaManager.Tests.csproj`, and in `DeveMediaManager.Web`: `npm test`, and after a build of both sides `npm run test:e2e` (the first time also `npx playwright install chromium`). `docker/test.sh <image>` tries out an image.
