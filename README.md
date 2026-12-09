# White Tide

**A fast, light web browser for Windows.** White Tide runs on the Microsoft Edge engine that
already ships with Windows, so it starts quickly, stays small, and opens sites just like Edge.

## Download

**[Get the latest installer](https://github.com/gangnumstyle/White-Tide/releases/latest)**:
download `WhiteTide-Setup-x.y.z.exe` and run it. Requires Windows 10 or 11 (64-bit).

- Installs for your user account only, so it doesn't need an administrator.
- If your PC doesn't have the Microsoft Edge WebView2 Runtime yet, the installer adds it.
- The installer isn't code-signed yet, so Windows SmartScreen may say *"Windows protected your PC"*.
  Click **More info**, then **Run anyway**.
- White Tide updates itself. A dot on the cloud icon means a new version is out; click the icon to install it.

## Features

- **Light on memory.** Idle tabs go to sleep after a few minutes, and the moon button puts every
  background tab to sleep right away. Tabs that are playing audio stay awake.
- **Ad and tracker blocking**, on by default.
- **YouTube ad blocking built in.** No extension needed.
- **Password keychain.** White Tide offers to save passwords when you sign in and fills them in next time.
  Passwords are encrypted so that only your Windows account can open them. Saved logins are listed under
  **Settings → Passwords**, where **Copy password** copies one to the clipboard and clears it after 30 seconds.
- **Bring your stuff with you.** **Settings → Import** copies bookmarks, history, passwords and autofill entries from
  Chrome, Edge, Brave, Opera, Vivaldi and Firefox. You can also import a password export (CSV) from any
  browser or password manager.
- **Extensions.** Install unpacked Chromium extensions.
- Optional image and video blocking for ultra-light browsing.
- DuckDuckGo search by default (changeable in Settings).

### A note on importing passwords

Newer versions of Chrome and Edge lock some saved passwords so that only that browser can open them.
White Tide doesn't break that lock. It tells you how many passwords are locked. To bring those over,
export a password file from that browser:

- **Edge:** Settings → Passwords → ⋯ → Export passwords
- **Chrome:** Password Manager → Settings → Export passwords
- **Firefox:** Passwords → ⋯ → Export passwords

Then choose **Settings → Import → Import a password file**. Delete the exported file when you're done:
it holds your passwords as plain text.

## Keyboard shortcuts

| Keys | Action |
|---|---|
| Ctrl+T / Ctrl+W | New tab / close tab |
| Ctrl+Tab, Ctrl+Shift+Tab, Ctrl+1…9 | Switch tabs |
| Ctrl+L | Address bar |
| Ctrl+D | Bookmark this page |
| Ctrl+H / Ctrl+J | History / downloads |
| F5, Alt+← / Alt+→, Alt+Home | Reload, back / forward, home |
| F12 | Developer tools |

## Privacy

White Tide has no accounts, no ads of its own, and no analytics. On its own it only connects to
GitHub, to check for updates; you can turn that off in **Settings → Updates**. Your bookmarks,
history and settings are stored on your PC in `%LOCALAPPDATA%\White Tide`.

---

## Building from source

You'll need the [.NET 10 SDK](https://dotnet.microsoft.com/download) and Windows.

```powershell
dotnet run -c Release
```

| File | What it does |
|---|---|
| `MainForm.cs` | Window, custom title bar / tab strip, toolbar, shortcuts, start-page messaging, updates |
| `ChromeControls.cs` | Tab strip, toolbar buttons, rounded address bar |
| `Icons.cs` | Toolbar icons drawn in code (no icon fonts) |
| `Theme.cs` | Colours and menu styling |
| `BrowserTab.cs` | One tab (WebView2), sleep/wake, ad blocking |
| `AdBlockList.cs` | Built-in ad and tracker list |
| `DataStore.cs` | Settings, bookmarks, favorites, history, downloads |
| `Importer.cs` | Imports bookmarks and history from other browsers |
| `Keychain.cs` | Password and autofill import into the engine's password manager, and the saved-password list |
| `Updater.cs` | In-app updater |
| `web/start.html` | Start page and Bookmarks / History / Downloads / Extensions / Settings (served as `https://home.whitetide/`) |
| `web/inject/youtube-adblock.js` | YouTube ad blocking |
| `whitetide-installer.iss` | Installer ([Inno Setup 6](https://jrsoftware.org/isinfo.php)) |

### Releasing

```powershell
.\publish-update.ps1 -Notes "What changed" -Release
```

This command:

- bumps the version;
- builds a self-contained app;
- makes the update package and the installer;
- publishes them as a GitHub release.

Every installed copy of White Tide checks the newest release's `update.json` and offers the update.
Without `-Release`, the build only goes to the local `.\updates` folder. That's useful for testing:
point **Settings → Updates → Update source** at that folder.

## License

[Mozilla Public License 2.0](LICENSE).
