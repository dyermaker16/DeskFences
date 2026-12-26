# Desk Fences

<img src="docs/icon.png" width="96" alt="Desk Fences icon: two glass fences, the front one holding app tiles">

See-through "fences" for the Windows 11 desktop: labeled boxes that group your shortcuts
(Games, Dev, Create...) without hiding them in folders. They sit on the desktop layer, behind every
window, and blur the wallpaper behind them.

![The Liquid theme on a sample desktop: two open fences, two rolled-up ones and three widgets, with the wallpaper bending at the glass edges](docs/screenshot.png)

## Features

- **Drag shortcuts onto a fence.** The original file stays where it is; a fence only stores the path.
  Real Windows icons, double-click to open, right-click for *Open file location*, *Move to* or *Remove from fence*.
- **New desktop icons add themselves.** An icon goes to the fence it clearly belongs to (Steam links,
  emulators, programs in the same folder as others there); the rest wait in a small *New* fence that
  only shows when it has something. Right-click > *Move to* sends one to another fence. Icons you
  remove stay removed (the tray can bring them back). Can be switched off in the tray.
- **Layout backups:** one per day, plus one before new icons, deleting a fence, auto grid or a restore. Tray >
  *Restore layout*.
- **Stays on the desktop.** Behind all windows, never in Alt+Tab or the taskbar, survives Win+D and
  an Explorer restart.
- **Double-click the empty desktop** to hide or show all fences. Double-clicking an icon still opens it.
- **Roll up** a fence to just its title with the chevron button.
- **Per-fence menu** (right-click the title): rename, colour, new fence, delete. Double-click the title
  to rename.
- **Themes:** *Liquid* (thick dark glass in the style of recent iOS), *Glass* (glassmorphism: frosted
  sheen and a bright top-left edge), *Clean* (Windows 11) and *Terminal* (green monospace),
  switchable live from the tray.
- **Liquid glass that really bends light:** the edge of each fence refracts your wallpaper and splits
  it into colours, icons share one rounded shape, and bars and graphs take their colour from the
  wallpaper. Choose *Clearer*, *Balanced* or *Darker* in the tray; the glass always stays dark enough
  to read. It uses the wallpaper file, never a screen capture. With an animated, tiled or spanned
  wallpaper it falls back to Windows' own blur.
- **Fits its icons:** icons sit in an even grid and an open fence is as tall as its rows, up to the
  height you give it.
- **Always blurred**, not only while you click a fence.
- **System widgets** in the same glass style, so you don't need Rainmeter for the basics: *CPU*,
  *Memory*, *Network* (in and out), *Drives* (a bar per drive) and *Notes*. Each one is
  a small fence: drag, snap, roll up, rename, colour. One-minute graphs, about 0.1% CPU.
- **Grid lines:** blue lines show while you move or resize a fence, and it snaps to them and to the
  other fences as you go. A bright line means it lines up with another fence. Hold *Shift* to place it freely.
- **Auto grid** (off by default, in the tray): keeps the fences in tidy columns with equal widths and even
  gaps. Drag a fence up or down to change the order. The layout is backed up before it's switched on.
- **Tray icon:** new fence, new widget, hide/show all, theme, glass level, start with Windows, open the settings folder, quit.
- Everything is saved to `%AppData%\DeskFences\fences.json` (written atomically, so a crash can't
  corrupt it). Sharp on every monitor (per-monitor DPI aware).

Tip: to see only the fences, hide the normal desktop icons (right-click the desktop > View > untick
*Show desktop icons*). Nothing is deleted; untick it again to bring them back.

## Requirements

- Windows 11 (built and tested there; Windows 10 is untested)
- [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)

## Build and run

```bash
dotnet build src/DeskFences
dotnet run --project src/DeskFences
```

Debug builds can run on a made-up desktop next to your real one: set `DESKFENCES_TEST_DATA` (settings
folder) and `DESKFENCES_TEST_DESKTOP` (desktop folder) first.

Release build (one `DeskFences.exe` in `publish/`):

```bash
dotnet publish src/DeskFences -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
```

## How it works

Each fence is a borderless WPF window ([WPF UI](https://github.com/lepoco/wpfui) for the acrylic
backdrop). It stays a top-level window **owned** by the desktop (`Progman`) and is kept at the bottom
of the z-order, instead of being re-parented into the desktop, so it keeps its blur and works with
animated wallpapers. Windows only draws the acrylic blur on the active window, so each fence
answers `WM_NCACTIVATE` as "active" to keep it on. The desktop double-click uses a low-level mouse hook on its own thread and asks
the desktop's icon list (MSAA hit test) whether the click was on an icon.

## Credits

Inspired by [NoFences](https://github.com/Twometer/NoFences) by Twometer and by Stardock Fences.
Built with [WPF UI](https://github.com/lepoco/wpfui).

## License

[MIT](LICENSE)
