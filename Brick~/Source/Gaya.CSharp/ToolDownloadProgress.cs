using System.Globalization;
using Guinevere;

namespace Gaya.CSharp;

/// <summary>Shows active C# tool downloads in the workbench status bar.</summary>
sealed class ToolDownloadProgress : IChromeItem
{
    readonly Lock gate = new();
    readonly Dictionary<string, string> active = new(StringComparer.Ordinal);

    internal void Report(string name, long bytes, long? total)
    {
        lock (gate)
        {
            active[name] = total is > 0
                ? string.Create(CultureInfo.CurrentCulture, $"{name}: {Math.Min(100, bytes * 100 / total.Value)}%")
                : string.Create(CultureInfo.CurrentCulture, $"{name}: {bytes / 1048576d:F1} MB");
        }
    }

    internal void Complete(string name)
    {
        lock (gate)
        {
            active.Remove(name);
        }
    }

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        string text;
        lock (gate)
        {
            text = string.Join(" · ", active.Values);
        }
        if (text.Length > 0)
        {
            gui.DrawText(text, ThemeTokens.Current.Text(12f), ThemeTokens.Current.InkDim, centerInRect: false);
        }
    }
}
