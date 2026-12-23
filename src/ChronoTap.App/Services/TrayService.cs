using System.Runtime.InteropServices;
using ChronoTap.Core.Models;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace ChronoTap.App.Services;

public sealed class TrayService : IDisposable
{
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly WinForms.ContextMenuStrip _menu;
    private readonly WinForms.ToolStripMenuItem _recordItem;
    private readonly WinForms.ToolStripMenuItem _replayItem;
    private readonly WinForms.ToolStripMenuItem _stopItem;
    private readonly Dictionary<AutomationState, Drawing.Icon> _stateIcons;
    private bool _disposed;

    public event Action? ShowWindowRequested;
    public event Action? ToggleRecordRequested;
    public event Action? ToggleReplayPauseRequested;
    public event Action? EmergencyStopRequested;
    public event Action? ExitRequested;

    public TrayService()
    {
        _stateIcons = new Dictionary<AutomationState, Drawing.Icon>
        {
            [AutomationState.Idle] = CreateBadgeIcon(Drawing.Color.FromArgb(0x25, 0x63, 0xEB), "C"),
            [AutomationState.CountdownToRecord] = CreateBadgeIcon(Drawing.Color.FromArgb(0xF5, 0x9E, 0x0B), "3"),
            [AutomationState.Recording] = CreateBadgeIcon(Drawing.Color.FromArgb(0xEF, 0x44, 0x44), "●"),
            [AutomationState.Replaying] = CreateBadgeIcon(Drawing.Color.FromArgb(0x10, 0xB9, 0x81), "▶"),
            [AutomationState.Paused] = CreateBadgeIcon(Drawing.Color.FromArgb(0xF5, 0x9E, 0x0B), "‖"),
            [AutomationState.Stopping] = CreateBadgeIcon(Drawing.Color.FromArgb(0x64, 0x74, 0x8B), "■")
        };

        _menu = new WinForms.ContextMenuStrip();
        _menu.Items.Add("显示主窗口", null, (_, _) => ShowWindowRequested?.Invoke());
        _menu.Items.Add(new WinForms.ToolStripSeparator());

        _recordItem = new WinForms.ToolStripMenuItem("开始录制", null, (_, _) => ToggleRecordRequested?.Invoke());
        _replayItem = new WinForms.ToolStripMenuItem("开始重放当前脚本", null, (_, _) => ToggleReplayPauseRequested?.Invoke());
        _stopItem = new WinForms.ToolStripMenuItem("紧急停止", null, (_, _) => EmergencyStopRequested?.Invoke());

        _menu.Items.Add(_recordItem);
        _menu.Items.Add(_replayItem);
        _menu.Items.Add(_stopItem);
        _menu.Items.Add(new WinForms.ToolStripSeparator());
        _menu.Items.Add("彻底退出程序", null, (_, _) => ExitRequested?.Invoke());

        _notifyIcon = new WinForms.NotifyIcon
        {
            Icon = _stateIcons[AutomationState.Idle],
            Text = "ChronoTap - 空闲待命",
            Visible = true,
            ContextMenuStrip = _menu
        };
        _notifyIcon.DoubleClick += (_, _) => ShowWindowRequested?.Invoke();
    }

    public void UpdateState(AutomationState state, string? detail = null)
    {
        if (_disposed)
        {
            return;
        }

        if (_stateIcons.TryGetValue(state, out var icon))
        {
            _notifyIcon.Icon = icon;
        }

        var statusLabel = state switch
        {
            AutomationState.Recording => "正在录制操作",
            AutomationState.Replaying => "正在重放脚本",
            AutomationState.Paused => "重放已暂停",
            AutomationState.CountdownToRecord => "录制倒计时中",
            AutomationState.Stopping => "正在停止",
            _ => "空闲待命"
        };

        var tip = string.IsNullOrWhiteSpace(detail)
            ? $"ChronoTap - {statusLabel}"
            : $"ChronoTap - {statusLabel} ({detail})";
        _notifyIcon.Text = tip.Length > 63 ? tip[..63] : tip;

        _recordItem.Text = state == AutomationState.Recording ? "停止录制" : "开始录制";
        _replayItem.Text = state switch
        {
            AutomationState.Replaying => "暂停重放",
            AutomationState.Paused => "继续重放",
            _ => "开始重放当前脚本"
        };
        _stopItem.Enabled = state != AutomationState.Idle;
    }

    public void ShowBalloon(string title, string message, bool isWarning = false)
    {
        if (_disposed)
        {
            return;
        }

        _notifyIcon.ShowBalloonTip(
            timeout: 2800,
            tipTitle: title,
            tipText: message,
            tipIcon: isWarning ? WinForms.ToolTipIcon.Warning : WinForms.ToolTipIcon.Info);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
        foreach (var icon in _stateIcons.Values)
        {
            icon.Dispose();
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private static Drawing.Icon CreateBadgeIcon(Drawing.Color bgColor, string symbol)
    {
        using var bmp = new Drawing.Bitmap(32, 32);
        using (var g = Drawing.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Drawing.Color.Transparent);

            using var brush = new Drawing.SolidBrush(bgColor);
            using var pen = new Drawing.Pen(Drawing.Color.White, 2f);
            g.FillEllipse(brush, 2, 2, 28, 28);
            g.DrawEllipse(pen, 2, 2, 28, 28);

            using var font = new Drawing.Font("Segoe UI", 13f, Drawing.FontStyle.Bold, Drawing.GraphicsUnit.Pixel);
            using var sf = new Drawing.StringFormat
            {
                Alignment = Drawing.StringAlignment.Center,
                LineAlignment = Drawing.StringAlignment.Center
            };
            g.DrawString(symbol, font, Drawing.Brushes.White, new Drawing.RectangleF(0, 1, 32, 31), sf);
        }

        var hIcon = bmp.GetHicon();
        try
        {
            return (Drawing.Icon)Drawing.Icon.FromHandle(hIcon).Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }
}
