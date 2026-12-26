using System.Drawing;
using System.Windows.Forms;

namespace ExplorerABC;

/// <summary>System-tray icon: shows status, offers "refresh index", "start with Windows" and "exit".</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly ToolStripMenuItem _statusItem;
    private readonly ToolStripMenuItem _refreshItem;
    private readonly ToolStripMenuItem _autoStartItem;
    private readonly AutoStartService _autoStart;
    private bool _disposed;

    public event Action? RefreshRequested;
    public event Action? ExitRequested;

    public TrayIcon(bool showBalloon, AutoStartService? autoStart = null)
    {
        Icon? icon = null;
        try
        {
            if (!string.IsNullOrEmpty(Environment.ProcessPath) && File.Exists(Environment.ProcessPath))
                icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath);
        }
        catch { }
        icon ??= SystemIcons.Application;

        _autoStart = autoStart ?? new AutoStartService();

        var menu = new ContextMenuStrip();
        _statusItem = new ToolStripMenuItem("正在连接文件资源管理器…") { Enabled = false };
        _refreshItem = new ToolStripMenuItem("刷新索引");
        _refreshItem.Click += (_, _) => RefreshRequested?.Invoke();
        _autoStartItem = new ToolStripMenuItem("开机自启") { CheckOnClick = false };
        _autoStartItem.Click += (_, _) => ToggleAutoStart();
        var exitItem = new ToolStripMenuItem("退出");
        exitItem.Click += (_, _) => ExitRequested?.Invoke();
        menu.Items.Add(_statusItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_refreshItem);
        menu.Items.Add(_autoStartItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(exitItem);
        // Read the registry each time the menu opens, so the check mark reflects reality even if
        // the Run value was changed outside the app (Task Manager, registry editor, uninstall script).
        menu.Opening += (_, _) => SyncAutoStartItem();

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
                    "字母索引栏会固定显示在当前文件资源管理器右侧；右键托盘图标可刷新索引、开关开机自启或退出。",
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

    private void SyncAutoStartItem()
    {
        if (_disposed) return;
        try
        {
            _autoStartItem.Checked = _autoStart.IsEnabled();
        }
        catch
        {
            _autoStartItem.Checked = false;
        }
    }

    private void ToggleAutoStart()
    {
        if (_disposed) return;
        try
        {
            bool enabled = _autoStart.Toggle();
            _autoStartItem.Checked = enabled;
            Log.Info($"autostart {(enabled ? "enabled" : "disabled")} via tray; command={_autoStart.Command}");
            try
            {
                _icon.ShowBalloonTip(1800,
                    enabled ? "已开启开机自启" : "已关闭开机自启",
                    enabled ? "下次登录 Windows 时会自动启动 ExplorerABC。" : "下次登录 Windows 时不再自动启动 ExplorerABC。",
                    ToolTipIcon.Info);
            }
            catch { }
        }
        catch (Exception ex)
        {
            Log.Warn($"autostart toggle failed: {ex.Message}");
            try
            {
                _autoStartItem.Checked = _autoStart.IsEnabled();
                _icon.ShowBalloonTip(2500, "无法修改开机自启", ex.Message, ToolTipIcon.Warning);
            }
            catch { }
        }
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
