using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ChronoTap.Core.Native;

namespace ChronoTap.App.Views;

public partial class CoordinatePickerWindow : Window
{
    public int PickedX { get; private set; }
    public int PickedY { get; private set; }

    public CoordinatePickerWindow()
    {
        InitializeComponent();

        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;

        Loaded += (_, _) =>
        {
            Activate();
            Focus();
            UpdateCursorVisuals();
        };
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        UpdateCursorVisuals(e.GetPosition(OverlayCanvas));
    }

    private void UpdateCursorVisuals(Point? localPoint = null)
    {
        if (Win32Interop.GetCursorPos(out var physical))
        {
            PickedX = physical.X;
            PickedY = physical.Y;
            CoordText.Text = $"物理坐标: X={physical.X}, Y={physical.Y}";
        }

        var pt = localPoint ?? Mouse.GetPosition(OverlayCanvas);
        HorizontalLine.X1 = 0;
        HorizontalLine.X2 = ActualWidth;
        HorizontalLine.Y1 = pt.Y;
        HorizontalLine.Y2 = pt.Y;

        VerticalLine.X1 = pt.X;
        VerticalLine.X2 = pt.X;
        VerticalLine.Y1 = 0;
        VerticalLine.Y2 = ActualHeight;

        var badgeX = pt.X + 18;
        var badgeY = pt.Y + 18;
        if (badgeX + 240 > ActualWidth) badgeX = pt.X - 245;
        if (badgeY + 60 > ActualHeight) badgeY = pt.Y - 65;

        Canvas.SetLeft(CoordinateBadge, Math.Max(8, badgeX));
        Canvas.SetTop(CoordinateBadge, Math.Max(8, badgeY));
    }

    private void OnMouseLeftDown(object sender, MouseButtonEventArgs e)
    {
        ConfirmPick();
    }

    private void OnCancelClick(object sender, MouseButtonEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            DialogResult = false;
            Close();
        }
        else if (e.Key is Key.Space or Key.Enter)
        {
            ConfirmPick();
        }
    }

    private void ConfirmPick()
    {
        if (Win32Interop.GetCursorPos(out var physical))
        {
            PickedX = physical.X;
            PickedY = physical.Y;
        }

        DialogResult = true;
        Close();
    }
}
