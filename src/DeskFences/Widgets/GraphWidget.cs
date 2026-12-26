using System.Windows;
using System.Windows.Controls;
using DeskFences.Models;
using DeskFences.Services;

namespace DeskFences.Widgets;

// CPU, Memory and Network: a big number, a detail line, and a one-minute graph (a bar for Memory,
// which hardly changes within a minute).
public sealed class GraphWidget : Grid, IDisposable
{
    private const double CpuFloor = 30;              // the CPU graph never zooms in past 30 %
    private const double NetworkFloor = 64 * 1024;   // the network graph never zooms in past 64 KB/s

    private readonly string _kind;
    private readonly SystemMonitor _monitor;
    private readonly TextBlock _value = ThemedText(34, 1.0);
    private readonly TextBlock _detail = ThemedText(12, 0.75);
    private readonly LineGraph _graph = new() { Margin = new Thickness(0, 6, 0, 0) };
    private readonly Bar _bar = new() { Margin = new Thickness(0, 8, 0, 0), VerticalAlignment = VerticalAlignment.Top };

    public GraphWidget(string kind, SystemMonitor monitor)
    {
        _kind = kind;
        _monitor = monitor;

        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _detail.VerticalAlignment = VerticalAlignment.Bottom;
        _detail.Margin = new Thickness(10, 0, 0, 7);
        _value.FontWeight = FontWeights.Light;
        _value.LineHeight = 40;
        _value.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        var header = new StackPanel { Orientation = Orientation.Horizontal };
        header.Children.Add(_value);
        header.Children.Add(_detail);
        Children.Add(header);

        FrameworkElement chart = kind == FenceKinds.Memory ? _bar : _graph;
        SetRow(chart, 1);
        _graph.SetResourceReference(LineGraph.StrokeProperty,
            kind == FenceKinds.Network ? "FenceForeground" : "FenceAccent");
        _graph.SetResourceReference(LineGraph.SecondStrokeProperty, "FenceAccent");
        Children.Add(chart);

        _monitor.Updated += Refresh;
        _monitor.AddUser();
        Refresh();
    }

    public void Dispose()
    {
        _monitor.Updated -= Refresh;
        _monitor.RemoveUser();
    }

    internal static TextBlock ThemedText(double size, double opacity)
    {
        var text = new TextBlock { FontSize = size, Opacity = opacity };
        text.SetResourceReference(TextBlock.ForegroundProperty, "FenceForeground");
        return text;
    }

    private void Refresh()
    {
        switch (_kind)
        {
            case FenceKinds.Cpu:
                _value.Text = $"{_monitor.Cpu.Latest:0}%";
                _detail.Text = "right now";
                _graph.Show(_monitor.Cpu, null, Math.Clamp(_monitor.Cpu.Max() * 1.15, CpuFloor, 100));
                break;

            case FenceKinds.Memory:
                _value.Text = $"{_monitor.Memory.Latest:0}%";
                _detail.Text = $"{Units.Size(_monitor.MemoryUsed)} of {Units.Size(_monitor.MemoryTotal)} in use";
                _bar.Show(_monitor.Memory.Latest / 100);
                break;

            case FenceKinds.Network:
                _value.Text = $"↓ {Units.Rate(_monitor.NetIn.Latest)}";
                _detail.Text = $"↑ {Units.Rate(_monitor.NetOut.Latest)}";
                var max = Math.Max(NetworkFloor, Math.Max(_monitor.NetIn.Max(), _monitor.NetOut.Max()));
                _graph.Show(_monitor.NetIn, _monitor.NetOut, max);
                break;
        }
    }
}
