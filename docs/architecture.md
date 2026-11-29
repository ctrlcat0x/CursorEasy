# CursorEasy architecture

| Component | Responsibility |
| --- | --- |
| `src/App.xaml` and `src/App.xaml.cs` | Define Fluent theme resources for text, cards and acrylic surfaces, then open the desktop window. |
| `src/MainWindow.cs` | Host the native WinUI TitleBar, Mica backdrop, AutoSuggestBox, adaptive scrolling gallery, hover previews and floating selection actions. One timer drives the active preview. |
| `src/Catalog.cs` | Index embedded resources by category and pack folder. Read scheme names and role mappings from the supplied INF files or per-pack roles.json files. Keep every cursor available for previews, including the alternate text cursors in Ellen Joe and Nezuko. |
| `src/NativePreview.cs` | Read ANI frame timings and use Windows' cursor renderer for both CUR images and ANI frames. Render thumbnails once and draw live frames only for the active tile. |
| `src/WindowsScheme.cs` | Save favourites, back up the previous scheme, write only cursor scheme values for the current user and ask Windows to reload them. Restore the previous settings on request and roll back registry writes if a reload fails. |
| `src/CursorEasy.csproj` | Embed the catalog and compile the unpackaged, self-contained WinUI 3 app. |

Cursor data flows from the embedded files into the catalog, then into the gallery renderer or Windows scheme service. The supplied INF files are read as metadata. CursorEasy never invokes their installers. Favourites, the previous scheme snapshot, and materialized cursor files are stored under `%LOCALAPPDATA%\CursorEasy`. Windows references the materialized files after the app exits, so keep that directory while a CursorEasy scheme is in use.

The app icon source is in src/Assets/CursorEasy.svg. The multi-resolution ICO supplies the executable and taskbar icon, and the matching PNG supplies the WinUI title bar icon.
