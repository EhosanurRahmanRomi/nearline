using System.Net;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Nearline.Desktop;

internal sealed class ConnectWindow : Window
{
    public IPAddress? Address { get; private set; }

    public ConnectWindow(string? lastAddress = null)
    {
        Title = "Connect by IP";
        Width = 422;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        Background = (Brush)FindResource("Paper");
        Foreground = (Brush)FindResource("Ink");
        var panel = new StackPanel { Margin = new Thickness(21) };
        panel.Children.Add(new TextBlock { Text = "Find the other PC", Style = (Style)FindResource("H2") });
        panel.Children.Add(new TextBlock
        {
            Text = "On the other PC, click Find nearby PCs and copy its address from Settings.",
            Style = (Style)FindResource("Body"),
            Margin = new Thickness(0, 6, 0, 12)
        });
        var box = new TextBox { FontSize = 15, Padding = new Thickness(7), MaxLength = 15, Text = lastAddress ?? "" };
        AutomationProperties.SetName(box, "IPv4 address");
        panel.Children.Add(box);
        var error = new TextBlock
        {
            Foreground = (Brush)FindResource("Error"), Text = "Enter an IPv4 address such as 192.168.1.20.",
            Margin = new Thickness(0, 7, 0, 0), Visibility = Visibility.Collapsed
        };
        panel.Children.Add(error);
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0)
        };
        actions.Children.Add(new Button { Content = "Cancel", IsCancel = true, Style = (Style)FindResource("Button") });
        var accept = new Button
        {
            Content = "Connect", IsDefault = true, Style = (Style)FindResource("PrimaryButton"), Margin = new Thickness(8, 0, 0, 0)
        };
        accept.Click += (_, _) =>
        {
            var input = box.Text.Trim();
            if (input.Count(character => character == '.') != 3 || !IPAddress.TryParse(input, out var address) ||
                address.AddressFamily != AddressFamily.InterNetwork || address.ToString() != input)
            {
                error.Visibility = Visibility.Visible;
                box.Focus();
                return;
            }
            Address = address;
            DialogResult = true;
        };
        actions.Children.Add(accept);
        panel.Children.Add(actions);
        Content = panel;
        Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
    }
}
