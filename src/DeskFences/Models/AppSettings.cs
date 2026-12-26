namespace DeskFences.Models;

public class AppSettings
{
    public int Version { get; set; } = 1;
    public string Theme { get; set; } = "Clean";
    public string GlassLevel { get; set; } = "Balanced";   // Liquid theme, see LiquidGlass.Levels
    public bool StartWithWindows { get; set; }
    public bool DoubleClickDesktopToggles { get; set; } = true;
    public bool OneFenceOpen { get; set; } = true;   // opening a fence rolls up the other fences
    public bool AddNewIcons { get; set; } = true;    // new desktop icons go into fences by themselves

    public bool ShowGrid { get; set; } = true;       // blue lines and live snapping while moving a fence
    public bool AutoGrid { get; set; }               // fences line themselves up

    // Desktop items the user took out of a fence: AddNewIcons must not bring them back.
    public List<string> IgnoredPaths { get; set; } = new();
    public List<FenceModel> Fences { get; set; } = new();
}
