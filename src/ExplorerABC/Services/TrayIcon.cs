using System.Drawing;
using System.Windows.Forms;

namespace ExplorerABC;

/// <summary>System-tray icon: shows status, offers "refresh index" and "exit".</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly ToolStripMenuItem _statusItem;
    private readonly ToolStripMenuItem _refreshItem;
    private bool _disposed;

    public event Action? RefreshRequested;
    public event Action? ExitRequested;

    public TrayIcon(bool showBalloon)
    {
        Icon? icon = null;
        try
        {
            if (!string.IsNullOrEmpty(Environment.ProcessPath) && File.Exists(Environment.ProcessPath))
                icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath);
        }
        catch { }
        icon ??= SystemIcons.Application;

        var menu = new ContextMenuStrip();
        _statusItem = new ToolStripMenuItem("正在连接文件资源管理器…") { Enabled = false };
        _refreshItem = new ToolStripMenuItem("刷新索引");
        _refreshItem.Click += (_, _) => RefreshRequested?.Invoke();
        var exitItem = new ToolStripMenuItem("退出");
        exitItem.Click += (_, _) => ExitRequested?.Invoke();
        menu.Items.Add(_statusItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_refreshItem);
        menu.Items.Add(exitItem);

        _icon = new NotifyIcon
        {
            Icon = icon,
            Text = "ExplorerABC · 字母索引栏",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.DoubleClick += (_, _) => RefreshRequested?.Invoke();

        if (showBalloon)
        {
            try
            {
                _icon.ShowBalloonTip(3500, "ExplorerABC 已启动",
                    "字母索引栏会固定显示在当前文件资源管理器右侧；托盘图标可刷新索引或退出。",
                    ToolTipIcon.Info);
            }
            catch { }
        }
    }

    public void SetStatus(string status)
    {
        if (_disposed) return;
        try
        {
            // Only the context-menu item is updated from the polling loop. Changing NotifyIcon.Text
            // calls Shell_NotifyIcon, which can block the UI thread while the taskbar is restarting
            // (for example right after Explorer restarts). The tray tooltip stays static.
            _statusItem.Text = status;
        }
        catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            _icon.Visible = false;
            _icon.Dispose();
        }
        catch { }
    }
}
