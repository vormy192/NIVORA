using System.Windows;
using Forms = System.Windows.Forms;

namespace Nivora.App.Services;

/// <summary>Notification-area icon (tray mode) and local temperature notifications.</summary>
public sealed class TrayService : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly Dictionary<string, DateTime> _lastAlert = new();

    public TrayService(Action show, Action exit)
    {
        _icon = new Forms.NotifyIcon
        {
            Text = "NIVORA",
            Visible = false,
        };
        try
        {
            var stream = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/nivora.ico"))?.Stream;
            if (stream != null) _icon.Icon = new System.Drawing.Icon(stream);
        }
        catch { }
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Открыть NIVORA", null, (_, _) => show());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Выход", null, (_, _) => exit());
        _icon.ContextMenuStrip = menu;
        _icon.DoubleClick += (_, _) => show();
    }

    public bool Visible
    {
        get => _icon.Visible;
        set => _icon.Visible = value;
    }

    public void SetTooltip(string text) => _icon.Text = text.Length > 63 ? text[..63] : text;

    /// <summary>Shows a balloon at most once per cooldown per key (e.g. "cpu-temp").</summary>
    public void Notify(string key, string title, string message, TimeSpan cooldown)
    {
        if (_lastAlert.TryGetValue(key, out var last) && DateTime.Now - last < cooldown) return;
        _lastAlert[key] = DateTime.Now;
        bool wasVisible = _icon.Visible;
        _icon.Visible = true;
        _icon.ShowBalloonTip(6000, title, message, Forms.ToolTipIcon.Warning);
        if (!wasVisible)
        {
            // keep the icon long enough for the balloon, then restore the previous state
            var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
            t.Tick += (_, _) => { t.Stop(); if (!TrayModeActive) _icon.Visible = false; };
            t.Start();
        }
    }

    public bool TrayModeActive { get; set; }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}
