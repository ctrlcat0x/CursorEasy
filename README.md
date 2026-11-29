# CursorEasy

CursorEasy is a portable Windows app for finding and applying cursor packs. Browse **55 packs with 951 built-in cursor files**, preview each pack in the gallery, and save the ones you like to Favourites.

![CursorEasy showing the 55-pack Browse gallery with search and Filter](docs/screenshot.png)

## Download

[**Download CursorEasy.exe for Windows x64**](https://github.com/ctrlcat0x/CursorEasy/releases/latest/download/CursorEasy.exe)

Open the EXE on Windows 11 or Windows 10 version 2004 or later. The Windows App SDK, .NET runtime, and cursor packs are bundled in the executable. First launch may take a moment while the runtime extracts.

The smaller framework-dependent ZIP includes all cursor packs. Install the x64 .NET 8 Runtime and Windows App Runtime 1.8.12, then extract the entire ZIP and run `CursorEasy.exe` from the extracted folder. [Download the ZIP](https://github.com/ctrlcat0x/CursorEasy/releases/latest/download/CursorEasy-framework-dependent-win-x64.zip) · [Get .NET 8](https://dotnet.microsoft.com/en-us/download/dotnet/8.0) · [Get Windows App Runtime 1.8.12](https://learn.microsoft.com/windows/apps/windows-app-sdk/downloads-archive#windows-app-sdk-18)

## Use CursorEasy

- **Find a pack.** Type its name in the search bar, or press **Ctrl+F** to jump there.
- **Filter by category.** Open **Filter** beside search and uncheck a category to hide its packs.
- **Preview the cursors.** Hover over a card to cycle through the pack and see its animated cursors in motion.
- **Save or apply.** Select a card to add it to **Favourites** or choose **Apply cursors** to switch your Windows cursor scheme.
- **Go back.** Use **Restore previous** to return to the cursor scheme you had before applying a pack.

### Category filters

![Filter dropdown with all six categories checked](docs/category-filter.png)

### Pack actions

![Floating action bar with Favourite and Apply cursors buttons](docs/pack-actions.png)

## Build from source

Run this from the repository root on Windows with the .NET 8 SDK.

```powershell
dotnet publish src/CursorEasy.csproj -c Release -p:PublishProfile=Portable -o dist/win-x64
```

The portable build is written to `dist/win-x64/CursorEasy.exe`. The [architecture guide](docs/architecture.md) describes the WinUI 3 interface, embedded catalog, preview renderer, and Windows cursor integration.

To build the framework-dependent ZIP, publish to an empty folder and archive its contents.

```powershell
dotnet publish src/CursorEasy.csproj -c Release -p:PublishProfile=FrameworkDependent -o dist/framework-win-x64
Compress-Archive -Path dist/framework-win-x64/* -DestinationPath dist/CursorEasy-framework-dependent-win-x64.zip -Force
```

## Credits

Cursor artwork belongs to its respective creators. Original pack metadata is preserved in [`cursors/`](cursors/). Redistribution terms for the supplied artwork are unverified.
