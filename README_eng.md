[한국어](README.md) · **English**

<p align="center">
  <img src="docs/icon.png" width="88" height="88" alt="FolioEdit icon">
</p>

# FolioEdit

FolioEdit is a Windows editor for plain text, Markdown, and HTML. Edit the source alongside a live preview, then reopen the app to restore your tabs and unsaved drafts.

![Markdown source alongside a preview of the list, table, and link](docs/markdown.png)

## Getting started

1. Install the [.NET 11 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/11.0) on Windows 11 x64. Previews also require the Microsoft Edge WebView2 Runtime.
2. Download the ZIP file from [Releases](https://github.com/jacking75/FolioEdit/releases), extract it, and run `FolioEdit.exe`.
3. Press `Ctrl+O` to open a Markdown file and click **Preview (미리보기)** on the toolbar. The preview on the right updates as you edit the source on the left. Press `Ctrl+S` to save.

To try the example above, keep all three files from the [examples folder](docs/examples) together and open [업데이트 노트.md](docs/examples/업데이트%20노트.md). In the preview, click **겨울 축제 안내** (Winter Festival Guide) to open the HTML document shown below.

## Viewing and editing HTML

FolioEdit opens `.html` and `.htm` files in the viewer. Click **Edit source (원문 편집)** below the tabs to edit the code. To get the layout shown below, open the **Preview (미리보기) ▾** menu and select **Source and preview side by side (원문과 미리보기 나란히)**.

![Source of 축제.html alongside the HTML viewer with a local stylesheet applied](docs/html.png)

The viewer loads CSS and images from the document folder. It blocks scripts and remote resources.

## Links and multiple windows

- **Web links** open in your default browser. FolioEdit asks for confirmation in the source editor and HTML viewer. Links in Markdown previews open immediately.
- **New windows** open when you press `Ctrl+Shift+N` or run the executable again. If another window changes the same file, FolioEdit warns you before saving. Choose **Save As (다른 이름으로 저장)** to keep both versions.
- **Session recovery** works by window number. To restore drafts from the second window after closing all windows, start FolioEdit and open one more window.
- **Google Drive** lets you sign in, open documents, and save copies. Each window number has its own sign-in state.

<details>
<summary>Keyboard shortcuts</summary>

| Action | Shortcut |
|---|---|
| New document / Open / Save | `Ctrl+N` / `Ctrl+O` / `Ctrl+S` |
| Save As / Save All | `Ctrl+Shift+S` / `Ctrl+Alt+S` |
| Close tab / Switch tabs / Switch panes | `Ctrl+W` / `Ctrl+Tab` / `F6` |
| Find / Replace / Go to line | `Ctrl+F` / `Ctrl+H` / `Ctrl+G` |
| Find next / previous | `F3` / `Shift+F3` |
| Duplicate line / Delete line / Move line up or down | `Ctrl+D` / `Ctrl+Shift+K` / `Alt+↑↓` |
| Markdown bold / italic / link / code | `Ctrl+B` / `Ctrl+I` / `Ctrl+K` / `Ctrl+E` |
| Zoom in / Zoom out / Reset zoom | `Ctrl+=` / `Ctrl+-` / `Ctrl+0` |

</details>

## Building and locating your data

With the .NET 11 SDK installed, run these commands from the repository root.

```powershell
dotnet build FolioEdit.slnx -c Release
dotnet test tests/FolioEdit.Core.Tests -c Release --no-build
```

The build produces a single executable, `bin\Release\FolioEdit.exe`. It uses the .NET runtime installed on the target PC.

FolioEdit stores settings and drafts in `%LOCALAPPDATA%\FolioEdit`. Additional windows use subfolders such as `Instances\2` and `Instances\3`. Set the `FOLIOEDIT_DATA` environment variable to change the base folder.

Google Drive requires a Google OAuth desktop client. For local use, put `drive-client.json` in the base data folder. Git ignores `src/FolioEdit/drive-client.json`, but the build embeds it in the app if it exists. Anyone with the distributed app can read the embedded settings.

[MIT License](LICENSE) · [Privacy Policy](PRIVACY.md)
