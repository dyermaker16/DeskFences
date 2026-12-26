using System.Windows;
using System.Windows.Controls;
using DeskFences.Services;

namespace DeskFences.Widgets;

// One bar per fixed drive (used space), with the free space written out.
public sealed class DrivesWidget : StackPanel, IDisposable
{
    private readonly SystemMonitor _monitor;
    private IReadOnlyList<DriveSample>? _shown;

    public DrivesWidget(SystemMonitor monitor)
    {
        _monitor = monitor;
        _monitor.Updated += Refresh;
        _monitor.AddUser();
        Refresh();
    }

    public void Dispose()
    {
        _monitor.Updated -= Refresh;
        _monitor.RemoveUser();
    }

    // Drives are only re-read every 30 s, so rebuild only when there is a new list.
    private void Refresh()
    {
        var drives = _monitor.Drives;
        if (ReferenceEquals(drives, _shown))
            return;
        _shown = drives;

        Children.Clear();
        foreach (var drive in drives)
            Children.Add(Row(drive));
    }

    private static StackPanel Row(DriveSample drive)
    {
        var name = GraphWidget.ThemedText(13, 1.0);
        name.Text = drive.Name.TrimEnd(':', '\\');
        var free = GraphWidget.ThemedText(13, 0.75);
        free.Text = $"{Units.Round(drive.Total - drive.Used)} free";
        free.HorizontalAlignment = HorizontalAlignment.Right;
        var text = new Grid { Margin = new Thickness(0, 0, 0, 5) };
        text.Children.Add(name);
        text.Children.Add(free);

        var bar = new Bar();
        bar.Show((double)drive.Used / drive.Total);

        var row = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        row.Children.Add(text);
        row.Children.Add(bar);
        return row;
    }
}
