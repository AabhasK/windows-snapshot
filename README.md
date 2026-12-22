# Window Snapshot

save every open window on every Windows 11 virtual desktop. After a restart, one click brings back the same apps, on the same desktops, in the same positions.

![Animation: saving a snapshot, restarting, and restoring windows on three desktops](assets/demo.gif)

## Install

1. Download this repo (Code > Download ZIP) and extract it.
2. Double-click `build.cmd`.
3. Look for the blue icon near the clock. Windows hides new icons at first, so drag it out of the `^` menu to keep it visible.

`build.cmd` compiles the app with the C# compiler that is already part of Windows and puts it in `%LOCALAPPDATA%\WindowSnapshot`. The build downloads nothing and needs no admin rights.

You need Windows 11 24H2 or later.

## Use

Click the icon to open the menu.

| Menu item              | What it does                                       |
| ---------------------- | -------------------------------------------------- |
| Save snapshot          | Remembers everything that is open now              |
| Restore last save      | Brings back your last manual save                  |
| Restore last session   | Brings back what was open before the last shutdown |
| Other snapshots        | Lists the older ones                               |
| Set up browser tabs... | Adds the browser extension described below         |

The last session is saved every 3 minutes and again at shutdown, so it also works after the battery dies.

### Browser tabs

In Chrome, go to Settings > On startup and pick "Continue where you left off". Your tabs will then come back after a restart.

To also reopen a single closed browser window with its tabs, click "Set up browser tabs..." in the menu and load the small extension it points to. It works in Chrome, Edge, Brave and Vivaldi. It passes your tab list to the app on your PC and nowhere else.

## How it works

1. `WindowReader` lists the open windows and records each one's program, position, state and desktop.
2. `Apps.Plan` decides what to start. Chrome is started once and reopens its own windows. If it is already open, only the missing windows are opened, using their saved tabs. VS Code works the same way, using each window's folder.
3. `Restorer` waits for windows to appear, pairs each with a saved one by app and title (`Matcher`), then moves it into place.
4. `Desktops` moves windows between desktops. Windows has no public call for this, so it uses the internal interfaces that Task View uses.

## Limits

- Unsaved work is lost. Only hibernate can keep it.
- Windows updates could break moving windows between desktops. Windows would then reopen on the current desktop.
- Tiled windows return to the same position, but Windows no longer treats them as a snap group.
- Terminals reopen empty, and scripts are never run again.
- File Explorer brings back one tab per window.
- Browser pages such as `chrome://extensions` can't be reopened from outside the browser. A window with nothing else in it comes back blank.
- VS Code windows reopen in their folder. A window with only a file open may come back empty.
- Apps running as administrator can't be moved.

## Privacy

Snapshots are plain text files on your PC. They contain window titles, the command lines of open apps and the addresses of open browser tabs. Tabs in private windows are not saved.

## Tests

```powershell
.\test.cmd
```

The tests cover the parts that don't need a desktop: parsing, what gets started, and pairing windows. They also run on every push.

<details>
<summary>Test output</summary>

```text
ok    args after a quoted path
ok    args after an unquoted path with spaces
ok    no args
ok    two chrome windows start chrome once
ok    each chrome profile is started
ok    web app gets its own delayed start
ok    vs code restores itself first, then fills gaps
ok    start-hidden flags are dropped
ok    scripts are not run again
ok    an open app is not started twice
ok    a closed chrome window reopens while another is open
ok    a window with only browser pages reopens blank
ok    a fresh chrome start restores first, then fills gaps
ok    tabs go to the right window
ok    editor folder found from the title
ok    editor folder with a space, unsaved file
ok    editor workspace
ok    editor window with no folder
ok    a closed editor window reopens in its folder
ok    each folder reopens
ok    changed titles still pair up
ok    only exact titles before things settle
All passed
```

</details>

## Remove

1. Remove the browser extension if you added it.
2. Turn off "Start with Windows" in the menu and quit.
3. Delete `%LOCALAPPDATA%\WindowSnapshot`.

## Credits

The virtual desktop interface definitions come from [MScholtes/VirtualDesktop](https://github.com/MScholtes/VirtualDesktop) (MIT).

## License

[MIT](LICENSE)
