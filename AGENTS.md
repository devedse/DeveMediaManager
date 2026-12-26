# Working on DeveMediaManager

- `DeveMediaManager`: the API, the sync and the services. `DeveMediaManager.Data`: the database. `DeveMediaManager.Web`: the Vue frontend. `DeveMediaManager.FakeServices`: stand-ins for Plex, Sonarr and the others.
- Everything the app does goes through `IActivityRunner`, with a reason the user understands. Anything that removes or changes files must run inside it. The build refuses direct calls to `File.Delete` and the like.
- A new service is one class that implements `IServiceIntegration` and what it provides (`ILibrarySource`, `IWatchHistorySource`, …), plus one line in `ServiceRegistration`. The Services page follows by itself.
- When a service can't be reached, keep what is stored. Missing data must never look like "nobody watched this".
- Settings of a feature are on its own page, not on the Settings page.
- API keys and passwords are encrypted in the database and never sent to the browser or written to a log.
- Examples, tests and screenshots only use made-up names and titles.
- After changing the model: `dotnet ef migrations add <Name> --project DeveMediaManager.Data`.
- Tests: `dotnet test --project DeveMediaManager.Tests/DeveMediaManager.Tests.csproj`, and `npm test` in `DeveMediaManager.Web`.
