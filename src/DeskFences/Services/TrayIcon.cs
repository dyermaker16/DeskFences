using System.Diagnostics;
using System.IO;
using DeskFences.Glass;
using DeskFences.Models;
using WinForms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace DeskFences.Services;

// The notification-area icon and its menu. Actions are raised as events; App does the work.
public sealed class TrayIcon : IDisposable
{
    private readonly WinForms.NotifyIcon _icon;
    private readonly WinForms.ToolStripMenuItem _toggleItem;
    private readonly WinForms.ToolStripMenuItem _autoGridItem;
    private readonly WinForms.ToolStripMenuItem _startupItem;

    public event Action? NewFenceClicked;
    public event Action<string>? NewWidgetClicked;   // a FenceKinds value
    public event Action? ToggleFencesClicked;
    public event Action? QuitClicked;
    public event Action<bool>? StartWithWindowsChanged;
    public event Action<bool>? DoubleClickDesktopChanged;
    public event Action<string>? ThemeChanged;
    public event Action<string>? GlassLevelChanged;  // a LiquidGlass.Levels name
    public event Action<bool>? OneFenceOpenChanged;
    public event Action<bool>? AddNewIconsChanged;
    public event Action<bool>? ShowGridChanged;
    public event Action<bool>? AutoGridChanged;
    public event Action? BringBackRemovedClicked;
    public event Action<LayoutBackup>? RestoreClicked;

    public TrayIcon(AppSettings settings)
    {
        // One checked item at a time, like radio buttons.
        var themeMenu = new WinForms.ToolStripMenuItem("Theme");
        foreach (var name in App.ThemeNames)
        {
            var item = new WinForms.ToolStripMenuItem(name) { Checked = name == settings.Theme };
            item.Click += (_, _) =>
            {
                foreach (WinForms.ToolStripMenuItem other in themeMenu.DropDownItems)
                    other.Checked = other == item;
                ThemeChanged?.Invoke(name);
            };
            themeMenu.DropDownItems.Add(item);
        }

        // Only means something in the Liquid theme.
        var glassMenu = new WinForms.ToolStripMenuItem("Liquid glass");
        foreach (var (name, _, _) in LiquidGlass.Levels)
        {
            var item = new WinForms.ToolStripMenuItem(name) { Checked = name == settings.GlassLevel };
            item.Click += (_, _) =>
            {
                foreach (WinForms.ToolStripMenuItem other in glassMenu.DropDownItems)
                    other.Checked = other == item;
                GlassLevelChanged?.Invoke(name);
            };
            glassMenu.DropDownItems.Add(item);
        }

        _toggleItem = new WinForms.ToolStripMenuItem("Hide all fences");
        _toggleItem.Click += (_, _) => ToggleFencesClicked?.Invoke();

        var doubleClickItem = new WinForms.ToolStripMenuItem("Double-click desktop hides fences")
        {
            CheckOnClick = true,
            Checked = settings.DoubleClickDesktopToggles
        };
        doubleClickItem.CheckedChanged += (_, _) => DoubleClickDesktopChanged?.Invoke(doubleClickItem.Checked);

        var oneOpenItem = new WinForms.ToolStripMenuItem("One fence open at a time")
        {
            CheckOnClick = true,
            Checked = settings.OneFenceOpen
        };
        oneOpenItem.CheckedChanged += (_, _) => OneFenceOpenChanged?.Invoke(oneOpenItem.Checked);

        var gridItem = new WinForms.ToolStripMenuItem("Grid lines when moving fences")
        {
            CheckOnClick = true,
            Checked = settings.ShowGrid
        };
        gridItem.CheckedChanged += (_, _) => ShowGridChanged?.Invoke(gridItem.Checked);

        _autoGridItem = new WinForms.ToolStripMenuItem("Auto grid (keep fences lined up)")
        {
            CheckOnClick = true,
            Checked = settings.AutoGrid
        };
        _autoGridItem.CheckedChanged += (_, _) => AutoGridChanged?.Invoke(_autoGridItem.Checked);

        _startupItem = new WinForms.ToolStripMenuItem("Start with Windows")
        {
            CheckOnClick = true,
            Checked = settings.StartWithWindows
        };
        _startupItem.CheckedChanged += (_, _) => StartWithWindowsChanged?.Invoke(_startupItem.Checked);

        var addNewItem = new WinForms.ToolStripMenuItem("Add new desktop icons to fences")
        {
            CheckOnClick = true,
            Checked = settings.AddNewIcons
        };
        addNewItem.CheckedChanged += (_, _) => AddNewIconsChanged?.Invoke(addNewItem.Checked);

        var bringBackItem = new WinForms.ToolStripMenuItem("Bring back removed icons");
        bringBackItem.Click += (_, _) => BringBackRemovedClicked?.Invoke();

        // Filled each time it opens. The placeholder makes WinForms draw the submenu arrow.
        var restoreMenu = new WinForms.ToolStripMenuItem("Restore layout");
        restoreMenu.DropDownItems.Add("-");
        restoreMenu.DropDownOpening += (_, _) => FillRestoreMenu(restoreMenu);

        var widgetMenu = new WinForms.ToolStripMenuItem("New widget");
        foreach (var (kind, title, _, _) in FenceKinds.Widgets)
            widgetMenu.DropDownItems.Add(title, null, (_, _) => NewWidgetClicked?.Invoke(kind));

        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("New fence", null, (_, _) => NewFenceClicked?.Invoke());
        menu.Items.Add(widgetMenu);
        menu.Items.Add(_toggleItem);
        menu.Items.Add(doubleClickItem);
        menu.Items.Add(oneOpenItem);
        menu.Items.Add(gridItem);
        menu.Items.Add(_autoGridItem);
        menu.Items.Add(addNewItem);
        menu.Items.Add(bringBackItem);
        menu.Items.Add(themeMenu);
        menu.Items.Add(glassMenu);
        menu.Items.Add(_startupItem);
        menu.Items.Add(restoreMenu);
        menu.Items.Add("Open settings folder", null, (_, _) =>
        {
            Directory.CreateDirectory(SettingsStore.Folder);
            Process.Start(new ProcessStartInfo(SettingsStore.Folder) { UseShellExecute = true });
        });
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Quit", null, (_, _) => QuitClicked?.Invoke());

        menu.Opening += (_, _) =>
        {
            bringBackItem.Enabled = settings.AddNewIcons && settings.IgnoredPaths.Count > 0;
            glassMenu.Enabled = settings.Theme == "Liquid";
        };

        _icon = new WinForms.NotifyIcon
        {
            Icon = LoadTrayIcon(),
            Text = $"Desk Fences {typeof(TrayIcon).Assembly.GetName().Version?.ToString(3)}",
            ContextMenuStrip = menu,
            Visible = true
        };
        _icon.DoubleClick += (_, _) => ToggleFencesClicked?.Invoke();
    }

    private void FillRestoreMenu(WinForms.ToolStripMenuItem menu)
    {
        menu.DropDownItems.Clear();
        foreach (var backup in LayoutBackups.List())
            menu.DropDownItems.Add(backup.Describe(), null, (_, _) => RestoreClicked?.Invoke(backup));
        if (menu.DropDownItems.Count == 0)
            menu.DropDownItems.Add(new WinForms.ToolStripMenuItem("No backups yet") { Enabled = false });
    }

    // The small-size frame of the app icon (the .ico has a simpler drawing for 16-24 px),
    // instead of the exe's 32 px icon scaled down.
    private static Drawing.Icon LoadTrayIcon()
    {
        var uri = new Uri("pack://application:,,,/Assets/DeskFences.ico");
        using var stream = System.Windows.Application.GetResourceStream(uri).Stream;
        return new Drawing.Icon(stream, WinForms.SystemInformation.SmallIconSize);
    }

    // The menu item tells App about it.
    public void TurnOffAutoGrid() => _autoGridItem.Checked = false;

    public void SetFencesVisible(bool visible)
    {
        _toggleItem.Text = visible ? "Hide all fences" : "Show all fences";
    }

    public void Dispose()
    {
        _icon.Visible = false;   // otherwise a ghost icon stays until the mouse passes over it
        _icon.Dispose();
    }
}
