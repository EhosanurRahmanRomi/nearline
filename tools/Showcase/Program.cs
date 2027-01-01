using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Reflection;
using System.Net;
using Nearline.Desktop;
using Nearline.Core;
using System.IO;
internal static class Program
{
    [STAThread]
    static void Main()
    {
        // Render offscreen with fictional data. Never start a listener or mount a real drive.
        var outputDir = Directory.CreateDirectory(Path.GetFullPath("artifacts/screenshots")).FullName;
        Console.WriteLine($"Writing sample screenshots to {outputDir}");
        var app = new App(); app.InitializeComponent();
        var w = new MainWindow();
        var root = (Grid)w.Content; root.Background = (Brush)w.FindResource("Canvas");
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        T Get<T>(string n) => (T)w.FindName(n);
        void Txt(string n, string s) => Get<TextBlock>(n).Text = s;
        void Show(params string[] ns) { foreach (var n in ns) Get<FrameworkElement>(n).Visibility = Visibility.Visible; }
        void Hide(params string[] ns) { foreach (var n in ns) Get<FrameworkElement>(n).Visibility = Visibility.Collapsed; }
        void Enable(params string[] ns) { foreach (var n in ns) Get<FrameworkElement>(n).IsEnabled = true; }
        void Snap(string name, int height = 748, int width = 1090)
        {
            var size = new Size(width, height); root.Measure(size); root.Arrange(new Rect(size)); root.UpdateLayout();
            var bmp = new RenderTargetBitmap((int)(width * 1.5), (int)(height * 1.5), 144, 144, PixelFormats.Pbgra32);
            bmp.Render(root); var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
            using var file = File.Create(Path.Combine(outputDir, name + ".png")); enc.Save(file);
        }
        Brush ColorOf(string hex) => (Brush)new BrushConverter().ConvertFromString(hex)!;
        const string laptop = "Travel laptop";
        // RFC 5737 documentation addresses and fictional users only.
        Txt("LocalName", "Studio PC"); Txt("LocalAddress", "192.0.2.10"); Txt("DeviceCode", "ID  D381 0F2C");
        Txt("ReadyLabel", "Go offline"); Txt("StatusText", "Ready");
        Get<TextBlock>("StatusText").Foreground = Get<System.Windows.Shapes.Ellipse>("StatusDot").Fill = ColorOf("#17644F");
        Get<Border>("StatusPill").Background = ColorOf("#DCF4EA");
        Txt("QuickFolder", @"C:\Users\Studio\Downloads\Nearline");
        typeof(MainWindow).GetField("_syncingPeers", flags)!.SetValue(w, true);
        var peers = new[] { new Peer(new string('B', 64), laptop, IPAddress.Parse("192.0.2.24"), 43871, 0) };
        foreach (var name in new[] { "PeerList", "TextPeerList", "SharePeerPicker" }) { var list = Get<System.Windows.Controls.Primitives.Selector>(name); list.ItemsSource = peers; list.SelectedIndex = 0; }
        Enable("TextPeerList", "ChooseFilesButton", "SpeedButton", "ConnectButton");
        Hide("EmptyDevices", "EmptyActivity"); Show("PeerList", "DeviceCode", "LinkSummary");
        Txt("LinkSummary", "Wi-Fi link   ·   866 Mbps"); Txt("DeviceCount", "1 ready");
        Txt("TargetName", laptop); Txt("DropHint", "Items send as soon as you drop them.");
        Get<Border>("DropTarget").Background = ColorOf("#EDF9F3");
        Get<System.Windows.Shapes.Rectangle>("DropOutline").Stroke = ColorOf("#54A78D");
        var rows = (ObservableCollection<TransferRow>)Get<ItemsControl>("ActivityList").ItemsSource;
        var upload = new TransferRow("Field recordings", laptop, 480_000_000, false, (Geometry)w.FindResource("UploadIcon"));
        var download = new TransferRow("Lab notes.pdf", laptop, 7_600_000, true, (Geometry)w.FindResource("ReceiveIcon"));
        void Rate(TransferRow r, double d) => typeof(TransferRow).GetField("_rate", flags)!.SetValue(r, d);
        download.Advance(0); upload.Advance(0); Thread.Sleep(1050);
        upload.Advance(296_000_000); Rate(upload, 18_400_000d); download.Advance(7_600_000); download.Complete(true, null);
        Rate(download, 7_150_000d);
        rows.Add(upload); rows.Add(download);
        Hide("HotspotShortcut");
        Snap("transfers", 810);
        Hide("TransfersPage", "EmptyMessages"); Show("TextPage"); Get<RadioButton>("TextNav").IsChecked = true;
        Txt("Heading", "Share text"); Txt("Subheading", "Send a link, note, or other plain text across your local network.");
        Txt("TextSendHint", "Sending to " + laptop);
        Get<TextBox>("TextComposer").Text = "Here are the waveform plots for the lab report.\nhttps://example.org/physics/waves";
        var messages = (ObservableCollection<IncomingText>)Get<ItemsControl>("MessageList").ItemsSource;
        messages.Add(new IncomingText(laptop, "The recordings are ready. Can you send the plots?"));
        messages.Add(new IncomingText(laptop, "https://example.org/physics/field-notes"));
        Enable("SendTextButton"); Snap("share-text");
        Hide("TextPage", "BrowsePanel", "SharePanel");
        Show("DrivesPage"); Get<RadioButton>("DrivesNav").IsChecked = true;
        Txt("Heading", "Shared files"); Txt("Subheading", "Open the other PC’s files in File Explorer or share a folder from this PC.");
        Hide("SharePeerLabel", "SharePeerPicker", "DriveConnectionActions");
        Txt("DrivePeer", laptop + "  ·  ID BBBB BBBB");
        Txt("HostShareState", "Choose what the other PC can edit.");
        var locations = Get<ComboBox>("LocalDrivePicker");
        locations.ItemsSource = new[] { "Shared folder", "Desktop", @"C:\" };
        locations.SelectedIndex = 0;
        Txt("LocationLabel", @"C:\Users\Studio\Nearline Shared");
        Hide("SharePeerLabel", "SharePeerPicker", "DriveConnectionActions", "QuickHelp");
        Show("DriveConnectByIp");
        Enable("DriveConnectByIp");
        Enable("RequestEditsButton", "ConnectSharedDrive", "EditAccessButton");
        Get<Expander>("ShareInstructions").IsExpanded = true;
        Snap("writable-drive", 680);
        Get<Expander>("ShareInstructions").IsExpanded = false;
        Show("EditInvitationBar");
        Enable("ApproveEditInvitation", "ShareDesktopInvitation");
        Txt("EditInvitationTitle", laptop + " (ID BBBB BBBB) requests edit access");
        Txt("EditInvitationLocation", @"Folder or drive to share: C:\Users\Studio\Nearline Shared");
        Snap("edit-request", 610, 870);
        Hide("EditInvitationBar");
        Hide("EditableShareCard", "ShareInstructions", "QuickHelp", "BrowseEmpty");
        Show("DrivesPage", "BrowsePanel"); Get<RadioButton>("DrivesNav").IsChecked = true;

        Txt("RemoteTitle", laptop + "   ·   C:"); Txt("MountNote", "Connected in This PC as Y:   ·   Disconnect to eject.");
        typeof(MainWindow).GetMethod("SetTrail", flags)!.Invoke(w, new object[] { @"C:\Users\Studio\Documents" });
        typeof(MainWindow).GetMethod("SetCapacity", flags)!.Invoke(w, new object[] { new DriveView("", 1, [], 1, 512000000000, 208000000000) });
        Get<Border>("TransferDock").DataContext = upload; Show("TransferDock");
        var dir = Get<ListBox>("RemoteFiles"); long t = new DateTime(2026, 11, 12, 8, 20, 0, DateTimeKind.Utc).Ticks;
        dir.ItemsSource = new DriveItem[] { new(0, "Lab reports", true, 0, 2, t), new(1, "Waveforms", true, 0, 3, t - TimeSpan.TicksPerDay), new(2, "Calibration.csv", false, 42700, 4, t), new(3, "Experiment plan.pdf", false, 350000, 5, t), new(4, "Spectrogram.png", false, 8432000, 6, t) };
        dir.SelectedIndex = 1; Enable("BackButton", "UpButton", "OpenItemButton", "CopyItemButton", "OpenExplorerButton");
        Txt("RemoteCount", "1 selected"); Txt("BrowseMessage", "Double-click to open a folder or copy a file. Use Ctrl or Shift to select several.");
        Snap("drives", 780);
        Hide("DrivesPage", "TransferDock");
        var nav = Get<RadioButton>("ExtremeNav"); nav.IsChecked = true;
        nav.RaiseEvent(new RoutedEventArgs(RadioButton.ClickEvent));
        Hide("DeviceCode");
        Txt("StatusText", "Offline"); Get<Border>("StatusPill").Background = ColorOf("#E7EDF4");
        Get<TextBlock>("StatusText").Foreground = Get<System.Windows.Shapes.Ellipse>("StatusDot").Fill = ColorOf("#45566C");
        Snap("extreme", 672);
        Txt("StatusText", "Extreme"); Get<Border>("StatusPill").Background = ColorOf("#DCF4EA");
        Get<TextBlock>("StatusText").Foreground = Get<System.Windows.Shapes.Ellipse>("StatusDot").Fill = ColorOf("#17644F");
        Hide("ExtremeChoices", "ExtremeActions");
        Show("DeviceCode", "ExtremeActive", "ExtremeProgress", "CodePanel", "ExtremeDot");
        Txt("ExtremeTitle", "5 GHz hotspot ready");
        Txt("ExtremeSummary", "On the second PC, open Extreme mode and enter this code under Connect with Wi-Fi.");
        Txt("CodeLabel", "Pairing code");
        Txt("ExtremeCode", "ABCD EFGH 2345");
        Txt("WifiPasswordText", "Wi-Fi password  11111111");
        Txt("CodeHelp", "Join " + ExtremeLink.NetworkName("ABCDEFGH2345") + " using the Wi-Fi password shown here. Then enter the separate pairing code.");
        Get<Button>("ExtremeEnd").Content = "Stop hotspot";
        Snap("pairing", 680);
        Hide("CodePanel", "ExtremeProgress");
        Show("ExtremeActions");
        Txt("ExtremeTitle", "Connected to Travel laptop");
        Txt("ExtremeSummary", "Device ID  A832 51C7   ·   Files and text are ready in both directions.");
        Txt("DirectRoute", "Hosting   192.0.2.10   →   192.0.2.24");
        Get<Button>("SpeedButton").Content = "Test speed";
        Snap("connected", 670);
        // Render the live WPF card against an original release cover.
        var size = new Size(870, 655);
        root.Measure(size); root.Arrange(new Rect(size)); root.UpdateLayout();
        var card = Get<Border>("ExtremeActive");
        var cover = new DrawingVisual();
        using (var dc = cover.RenderOpen())
        {
            void Label(string text, double x, double y, double font, string fg, FontWeight weight)
            {
                var face = new Typeface(new FontFamily("Segoe UI Variable Display, Segoe UI"), FontStyles.Normal, weight, FontStretches.Normal);
                var ft = new FormattedText(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, font, ColorOf(fg), 1.5);
                dc.DrawText(ft, new Point(x, y));
            }
            var bg = new LinearGradientBrush(Color.FromRgb(13, 25, 45), Color.FromRgb(24, 54, 75), 20);
            dc.DrawRectangle(bg, null, new Rect(0, 0, 1190, 436));
            dc.PushClip(new RectangleGeometry(new Rect(0, 0, 1190, 436)));
            foreach (var radius in new[] { 246, 282, 318, 354, 390 })
            {
                dc.DrawEllipse(null, new Pen(ColorOf("#224BCEAD"), 1.4), new Point(843, 223), radius, radius);
            }
            dc.Pop();
            dc.DrawRoundedRectangle(ColorOf("#A8F2D2"), null, new Rect(55, 53, 48, 48), 13, 13);
            dc.PushTransform(new TranslateTransform(66, 67));
            dc.PushTransform(new ScaleTransform(1.25, 1.25));
            dc.PushTransform(new TranslateTransform(-2, -3));
            dc.DrawGeometry(null, new Pen(ColorOf("#143F34"), 2.1) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }, (Geometry)w.FindResource("LogoIcon"));
            dc.Pop(); dc.Pop(); dc.Pop();
            Label("Nearline", 117, 54, 31, "#FFFFFF", FontWeights.SemiBold);
            Label("Connect two PCs", 52, 136, 52, "#F7FCFF", FontWeights.SemiBold);
            Label("with one code.", 52, 196, 52, "#A8F2D2", FontWeights.SemiBold);
            Label("Share files, drives and text over a", 56, 285, 22, "#C5D9EA", FontWeights.Normal);
            Label("direct Wi-Fi connection.", 56, 315, 22, "#C5D9EA", FontWeights.Normal);
            var width = card.ActualWidth; var height = card.ActualHeight;
            var x = 1190 - width - 57; var y = (436 - height + 48) / 2;
            dc.DrawRoundedRectangle(ColorOf("#1EFFFFFF"), new Pen(ColorOf("#426DB9B7"), 1), new Rect(x - 13, y - 55, width + 26, height + 68), 24, 24);
            dc.DrawEllipse(ColorOf("#93F0C9"), null, new Point(x + 15, y - 26), 5, 5);
            Label("Extreme mode", x + 30, y - 40, 18, "#ECFAFF", FontWeights.SemiBold);
            Label("Windows 1.9.1", x + width - 123, y - 37, 16, "#C3DEE8", FontWeights.Normal);
            dc.DrawRectangle(new VisualBrush(card) { Stretch = Stretch.Fill, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, width, height) }, null, new Rect(x, y, width, height));
        }
        var output = new RenderTargetBitmap(1785, 654, 144, 144, PixelFormats.Pbgra32); output.Render(cover);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(output));
        using var stream = File.Create(Path.Combine(outputDir, "extreme-cover.png")); encoder.Save(stream);
    }
}
