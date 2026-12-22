# Window Snapshot

Saves every open window on every Windows 11 virtual desktop, and puts them back after a shutdown: same apps, same desktops, same positions.

## Install

Double-click `build.cmd`. It compiles `WindowSnapshot.cs` with the C# compiler that is already part of Windows, puts the result in `%LOCALAPPDATA%\WindowSnapshot`, and starts it. Nothing is downloaded and no admin rights are needed.

The icon appears near the clock. Windows hides new icons at first, so drag it out of the `^` menu to keep it visible.

## Use

Click the icon:

- Save snapshot: remembers everything that is open now.
- Restore last save: brings back your last manual save.
- Restore last session: brings back what was open before the last shutdown. This is saved every 3 minutes and again at shutdown, so it also works after the battery dies.

### Browser tabs

After a restart, Chrome brings its own windows back. To also reopen a single closed browser window with its tabs, click "Set up browser tabs..." in the menu and load the small extension it points to. It passes the tab list to the app on your PC and nowhere else.

Set Chrome to "Continue where you left off" (Settings > On startup) so its tabs come back too.

## How it works

1. `WindowReader` lists the open windows and records each one's program, position, state and desktop.
2. `Apps.Plan` decides what to start. Chrome is started once and reopens its own windows. If Chrome is already open, only the missing windows are opened, using their saved tabs. VS Code works the same way, using each window's folder.
3. `Restorer` waits for windows to appear, pairs each with a saved one by app and title (`Matcher`), then moves it into place.
4. `Desktops` moves windows between desktops. Windows has no public call for this, so it uses the internal interfaces that Task View uses.

## Limits

- Unsaved work is not saved. Only hibernate can do that.
- Moving windows between desktops needs Windows 11 24H2 or later. A future update could break it, and then windows would reopen on the current desktop.
- Tiled windows return to the same position, but Windows no longer treats them as a snap group.
- Terminals reopen empty, scripts are never run again, and only one tab per File Explorer window comes back.
- Browser pages such as chrome://extensions can't be reopened from outside the browser. A window with nothing else in it comes back blank.
- VS Code windows reopen in their folder. A window showing only a file, with no folder, reopens empty unless VS Code restores it itself.
- Windows running as administrator can't be moved.
- Snapshots are plain text files on your PC. They contain window titles, the command lines of open apps and the addresses of open browser tabs (never private windows).

## Tests

Run `test.cmd`. `Tests.cs` covers the parts that don't need a desktop: parsing, what gets started, and pairing windows.
test result on running it locally
run `.\test.cmd`
ok args after a quoted path
ok args after an unquoted path with spaces
ok no args
ok two chrome windows start chrome once
ok each chrome profile is started
ok web app gets its own delayed start
ok vs code restores itself first, then fills gaps
ok start-hidden flags are dropped
ok scripts are not run again
ok an open app is not started twice
ok a closed chrome window reopens while another is open
ok a window with only browser pages reopens blank
ok a fresh chrome start restores first, then fills gaps
ok tabs go to the right window
ok editor folder found from the title
ok editor folder with a space, unsaved file
ok editor workspace
ok editor window with no folder
ok a closed editor window reopens in its folder
ok each folder reopens
ok changed titles still pair up
ok only exact titles before things settle
All passed

## Remove

Remove the browser extension if you added it, turn off "Start with Windows" in the menu, quit, and delete `%LOCALAPPDATA%\WindowSnapshot`.

## Credits

The virtual desktop interface definitions come from [MScholtes/VirtualDesktop](https://github.com/MScholtes/VirtualDesktop) (MIT).

## License

MIT
