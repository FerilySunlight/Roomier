# Contributing to Roomier

Roomier deletes files on people's PCs, so every change has to be one a person has read, run and understood.

- **Bug fixes and translations:** open a pull request. All text lives in `src/Roomier/Localization/strings.json`; see [the localization guide](src/Roomier/Localization/README.md). Chinese, Vietnamese and Portuguese still miss the texts added in Roomier 1.0.
- **New features:** open an [issue](https://github.com/FerilySunlight/Roomier/issues) first.
- **What gets deleted** (cleanup targets, `FileOps.Guard`, `FileOps.CanRecycle`, the junction checks) only changes after it was discussed in an issue.
- **Before you send it:** run the app and use the part you changed, and make sure `dotnet test tests/Roomier.Tests -c Release` passes.

If Roomier crashed, attach `%LOCALAPPDATA%\Roomier\crash.log` to your issue.

Bugs that are also in the original app are best reported to [Roomy](https://github.com/krezio/roomy) as well.
