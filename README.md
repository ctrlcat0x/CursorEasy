# CursorEasy

A portable WinUI 3 cursor gallery for Windows. Preview, favourite, and apply 32 cursor packs with 528 static and animated cursors built in.

![CursorEasy showing the gallery, a selected favourite, and the cursor actions](docs/screenshot.jpg)

## Get started

Download `CursorEasy.exe` from the v1.0.0 release and open it on Windows 10 (version 2004 or later) or Windows 11, x64. The executable includes the Windows App SDK, .NET, and every cursor pack. First launch may take a moment while the runtime extracts.

- **Search** by pack name. Press **Ctrl+F** to jump to search.
- **Hover** over a card to preview the cursors in that pack.
- **Select** a card to favourite it or apply it to your Windows account.
- **Restore previous** brings back your earlier Windows cursor scheme.

## Build from source

On Windows with the .NET 8 SDK, run this from the repository root.

```powershell
dotnet publish src/CursorEasy.csproj -c Release -p:PublishProfile=Portable -o dist/win-x64
```

The output is `dist/win-x64/CursorEasy.exe`. See the [architecture guide](docs/architecture.md) for the catalog, renderer, and Windows integration.

## Credits

Cursor artwork belongs to its respective creators. Original pack metadata is kept in [`cursors/`](cursors/). Redistribution terms for the supplied artwork have yet to be verified.
