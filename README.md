<p align="center"><img src="src/Roomier/Assets/roomier.png" width="96" alt="Roomier logo"></p>
<h1 align="center">Roomier</h1>
<p align="center"><b>See what fills your Windows PC, and free up space safely.</b><br>English · <a href="README.ru.md">Русский</a></p>

> [!NOTE]
> Roomier is an **unofficial fork of [Roomy](https://github.com/krezio/roomy) by krezio**, with more tools for looking around your drives. It is not affiliated with or endorsed by the original author. If you want the original app, get it from its own page.

<p align="center"><img src="docs/overview.png" alt="Overview" width="860"></p>

## What it does

| Tab | |
|---|---|
| **Overview** | your drive by type of file, and cards for caches, big files, Downloads, programs, the Recycle Bin and extra copies |
| **Cleanup** | the original Roomy: caches, temp files, Windows Update leftovers, old installers, unplayed games |
| **Space map** | folder tree and treemap of a whole drive; open, recycle or zoom into anything |
| **Deep Clean** | 22 more places, one checkbox each, with a plain explanation |
| **Fast Search** | finds any file as you type and lists the newest files live. Needs the free [Everything](https://www.voidtools.com/) running |
| **Tools** | big files, duplicates, Downloads, Recycle Bin, developer caches, programs, what grew, what's writing to disk, startup, who's using a file |

<p align="center"><img src="docs/space-map.png" alt="Space map" width="49%"> <img src="docs/tools.png" alt="Duplicate files" width="49%"></p>

## Safety

- **Looking never deletes.** Scans only read. Deleting your files, Deep Clean and developer caches always ask first; *Cleanup* asks for everything except caches and temp files.
- **Your folders and Windows are blocked.** Windows, and Documents, Pictures, Downloads or Program Files as a whole, can't be removed.
- **Recycle Bin or for good?** Files from the map, search, big files, duplicates and Downloads go to the Recycle Bin. Caches and logs are deleted permanently.
- **Links are never followed,** and files in use are skipped.
- **No telemetry.** The only request goes to GitHub when Roomier opens, to ask for the latest version. Updates are downloaded only when you click *Update*, and checked against GitHub's checksum. Turn the check off in Settings.
- **Admin rights only where needed,** and Windows asks each time.

## Install

Download it from [Releases](https://github.com/GrazySmash/Roomier/releases), or build it yourself. Windows 10 version 2004 or later, or Windows 11, 64-bit. The files aren't signed, so SmartScreen may warn about an unknown publisher.

```powershell
dotnet run --project src/Roomier                 # needs the .NET 10 SDK
dotnet run --project src/Roomier -- --demo       # made-up data, nothing on your PC is touched
dotnet test tests/Roomier.Tests -c Release
```

One self-contained file:

```powershell
dotnet publish src/Roomier -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o dist
```

Coming from Roomy? Your settings and history are copied on the first start, and Roomy keeps working next to it.

## License

[MIT](LICENSE) © 2026 krezio (Roomy) and GrazySmash (Roomier). Thanks to krezio and everyone who [contributed to Roomy](https://github.com/krezio/roomy/graphs/contributors). Libraries: [third-party notices](THIRD-PARTY-NOTICES.md).
