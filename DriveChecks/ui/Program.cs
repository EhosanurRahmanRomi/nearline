using System.Net;
using System.Net.Sockets;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

using Nearline.Core;
using Nearline.Desktop;
using System.Reflection;
internal class Pump : SynchronizationContext
{
    public System.Collections.Concurrent.BlockingCollection<Action> Queue = new();
    public override void Post(SendOrPostCallback d, object? state) => Queue.Add(()=>d(state));
    public void Finish(Task t)
    {
        while(!t.IsCompleted)
        {
            if(Queue.TryTake(out var action,100))action();
        }
        t.GetAwaiter().GetResult();
    }
}
internal class Program
{
    [STAThread]
    static void Main()
    {
        var app=new App();
        app.InitializeComponent();
        var pump=new Pump();
        SynchronizationContext.SetSynchronizationContext(pump);
        pump.Finish(Run(pump));
    }
    static async Task Run(Pump pump)
    {
        string Make(string path)=>Directory.CreateDirectory(Path.GetFullPath(Path.Combine("work/mount/uitest",path))).FullName;
        var root=Make("source");
        for(int i=0;i<100;i++) Make($"source/Folder {i:000}");
        var nested=Make("source/Folder 062/Grandchild");
        File.WriteAllText(Path.Combine(nested,"sample.txt"),"Nearline");
        using var certA=DeviceIdentity.LoadOrCreate(Make("id1"));
        using var certB=DeviceIdentity.LoadOrCreate(Make("id2"));
        int Port(){using var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();return ((IPEndPoint)listener.LocalEndpoint).Port;}
        var aPort=Port();var bPort=Port();
        await using var a=new LanSession("UI test A",Make("receiveA"),certA,IPAddress.Loopback,aPort,false);
        await using var b=new LanSession("UI test B",Make("receiveB"),certB,IPAddress.Loopback,bPort,false);
        var peer=await a.ConnectAsync(IPAddress.Loopback,bPort);
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ready=new TaskCompletionSource<DriveReader>(TaskCreationOptions.RunContinuationsAsynchronously);
        b.DriveOffered+=offer=>offer.Answer(true);
        b.DriveChanged+=(_,reader)=>{if(reader!=null)ready.TrySetResult(reader);};
        var shareTask=Task.Run(()=>a.OfferDriveAsync(peer,root,Console.WriteLine,stop.Token));
        var reader=await ready.Task;
        var w = new MainWindow();
        var page=(FrameworkElement)w.Content;
        var flags = BindingFlags.NonPublic | BindingFlags.Instance;
        void Set(string name,object value)=>typeof(MainWindow).GetField(name,flags)!.SetValue(w,value);
        object? Get(string name)=>typeof(MainWindow).GetField(name,flags)!.GetValue(w);
        object? Call(string name,params object?[] args)=>typeof(MainWindow).GetMethod(name,flags)!.Invoke(w,args);
        async Task Browse(string action,string? path=null)
        {
            await (Task)Call("BrowseAsync",action,path)!;
            var bounds=new Size(1070,710);
            page.Measure(bounds);page.Arrange(new Rect(bounds));page.UpdateLayout();
        }
        void Check(bool ok,string msg){if(!ok)throw new Exception(msg);Console.WriteLine("PASS "+msg);}
        Call("ShowDrivesPage");
        Check((string)((TextBlock)w.FindName("ReadyLabel")).Text == "Find nearby PCs" &&
            ((FrameworkElement)w.FindName("DriveConnectionActions")).Visibility == Visibility.Visible &&
            !((Button)w.FindName("RequestEditsButton")).IsEnabled, "offline Drives offers connection and hides unavailable operations");
        Set("_session", a);
        Call("RefreshPeers");
        await (Task)Call("RefreshDrivesAsync")!;
        var otherPc = (ComboBox)w.FindName("SharePeerPicker");
        var location = (ComboBox)w.FindName("LocalDrivePicker");
        Check(otherPc.SelectedItem is Peer selected && selected.Fingerprint == b.Fingerprint &&
            (string?)location.SelectedItem == "Shared folder" &&
            ((Button)w.FindName("RequestEditsButton")).IsEnabled &&
            ((Button)w.FindName("EditAccessButton")).IsEnabled &&
            otherPc.Visibility == Visibility.Collapsed, "single Ready peer is automatically selected and the default folder is ready");
        Check(w.Background is LinearGradientBrush { GradientStops.Count: 3 }, "window gradient is set");
        var target = b.Peers().Single(p => p.Fingerprint == a.Fingerprint);
        var invitationBar = (FrameworkElement)w.FindName("EditInvitationBar");
        var presented = new TaskCompletionSource<EditAccessRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
        a.EditMountRequested += request => presented.TrySetResult(request);
        var editRequest = b.OpenEditDriveAsync(target, stop.Token);
        var incoming = await presented.Task.WaitAsync(TimeSpan.FromSeconds(4));
        Call("ShowEditInvitation", a, incoming);
        var invitationText = ((TextBlock)w.FindName("EditInvitationTitle")).Text;
        var invitationPath = ((TextBlock)w.FindName("EditInvitationLocation")).Text;
        Check(invitationBar.Visibility == Visibility.Visible && invitationText.Contains("UI test B") && invitationPath.EndsWith("Nearline Shared") &&
            ((Button)w.FindName("ApproveEditInvitation")).IsEnabled, "inline approval shows the requester and exact default location");
        Call("DeclineEditInvitation_Click", w, new RoutedEventArgs());
        try { await editRequest; throw new Exception("Declined request unexpectedly succeeded."); }
        catch (IOException error) { Check(error.Message.Contains("declined"), "inline decline reaches the other PC"); }
        Check(invitationBar.Visibility == Visibility.Collapsed, "decline clears the invitation");
        using (var ended = new CancellationTokenSource(TimeSpan.FromSeconds(4)))
        {
            while (!incoming.Disconnected.IsCancellationRequested) await Task.Delay(20, ended.Token);
        }
        presented = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Set("_shareLocation", root);
        var approveRequest = b.OpenEditDriveAsync(target, stop.Token);
        var toApprove = await presented.Task.WaitAsync(TimeSpan.FromSeconds(4));
        Call("ShowEditInvitation", a, toApprove);
        Call("ApproveEditInvitation_Click", w, new RoutedEventArgs());
        using (var granted = await approveRequest)
        {
            Check(((RadioButton)w.FindName("DrivesNav")).IsChecked == true &&
                invitationBar.Visibility == Visibility.Collapsed &&
                (await Task.Run(() => granted.Stat(""))).Folder, "one click approves the selected folder without a Windows share");
        }
        Call("StopOfferingEdits");

        typeof(MainWindow).GetField("_session", flags)!.SetValue(w, null);
        Call("RefreshPeers");
        var extreme=(RadioButton)w.FindName("ExtremeNav");
        extreme.IsChecked=true;
        extreme.RaiseEvent(new RoutedEventArgs(RadioButton.ClickEvent));
        var extent=new Size(850,650);
        page.Measure(extent);page.Arrange(new Rect(extent));page.UpdateLayout();
        Check(((FrameworkElement)w.FindName("ExtremePage")).Visibility==Visibility.Visible &&
            ((CheckBox)w.FindName("DirectAccept")).IsChecked==true,"Extreme page and paired drive preference");
        var band=(ComboBox)w.FindName("ExtremeBand");
        band.SelectedIndex=2;
        Check((string)((Button)w.FindName("ExtremeHost")).Content=="Use existing hotspot","existing hotspot option");
        ((TextBox)w.FindName("ExtremeCodeInput")).Text="BAD";
        Call("ExtremeJoin_Click",w,new RoutedEventArgs());
        Check(Get("_wifi")==null && ((TextBlock)w.FindName("Notice")).Text.Contains("12"),"invalid code never changes Wi-Fi");
        var home=(RadioButton)w.FindName("TransfersNav");
        home.IsChecked=true;
        home.RaiseEvent(new RoutedEventArgs(RadioButton.ClickEvent));
        Check(((FrameworkElement)w.FindName("ExtremePage")).Visibility==Visibility.Collapsed,"return from Extreme mode");
        var files=(ListBox)w.FindName("RemoteFiles");
        var filter=(TextBox)w.FindName("RemoteFilter");
        var back=(Button)w.FindName("BackButton");
        var forward=(Button)w.FindName("ForwardButton");
        Set("_reader",reader);
        ((FrameworkElement)w.FindName("TransfersPage")).Visibility=Visibility.Collapsed;
        ((FrameworkElement)w.FindName("DrivesPage")).Visibility=Visibility.Visible;
        ((FrameworkElement)w.FindName("SharePanel")).Visibility=Visibility.Collapsed;
        ((FrameworkElement)w.FindName("BrowsePanel")).Visibility=Visibility.Visible;
        await Browse("root");
        await (Task)Get("_mountTask")!;
        Check(files.Items.Count==100 && Get("_mounted")!=null,"100 folders and mounted drive");
        files.SelectedIndex=62;
        files.ScrollIntoView(files.SelectedItem);
        page.UpdateLayout();
        var sv=typeof(MainWindow).GetMethod("Descendant",BindingFlags.NonPublic|BindingFlags.Static)!.MakeGenericMethod(typeof(ScrollViewer));
        var scroll=(ScrollViewer)sv.Invoke(null,[files])!;
        scroll.ScrollToVerticalOffset(60);
        page.UpdateLayout();
        Console.WriteLine($"Scroll logical {scroll.CanContentScroll} viewport {scroll.ViewportHeight} extent {scroll.ExtentHeight} height {files.ActualHeight}");
        var original=scroll.VerticalOffset;
        Check(original>0,"scrolled list");
        await Browse("open");
        Check(back.IsEnabled && files.Items.Count==1,"open folder enables Back");
        await Browse("back");
        Console.WriteLine($"Offset {original} -> {scroll.VerticalOffset}");
        Check(files.SelectedIndex==62 && scroll.VerticalOffset==original && forward.IsEnabled,"Back restores selection, scroll and Forward");
        await Browse("forward");
        Check(((DriveItem)files.Items[0]).Name=="Grandchild","Forward restores directory");
        files.SelectedIndex=0;
        await Browse("open");
        await Browse("jump",@"C:\Folder 062");
        Check(files.Items.Count==1 && ((DriveItem)files.Items[0]).Name=="Grandchild","clickable breadcrumbs");
        await Browse("up");
        filter.Text="08";
        Check(files.Items.Count==11,"folder filter");
        filter.Text="";
        await Browse("root");
        files.SelectedItems.Add(files.Items[0]);files.SelectedItems.Add(files.Items[1]);
        await (Task)Call("CopySelectedAsync")!;
        Check(Directory.Exists(Make("receiveB") + @"\Folder 000")&&Directory.Exists(Make("receiveB") + @"\Folder 001"),"multi-selection copy");
        var id=Guid.NewGuid();
        Call("UpdateDriveTransfer",new DriveProgress(id,"Test","Album",10000,0));
        Call("UpdateDriveTransfer",new DriveProgress(id,"Test","Album",10000,7250));
        var dock=(Border)w.FindName("TransferDock");
        Check(dock.Visibility==Visibility.Visible && ((TransferRow)dock.DataContext).Percent==72.5,"persistent drive sender progress");
        Call("UpdateDriveTransfer",new DriveProgress(id,"Test","Album",10000,10000,true));
        Check(((TransferRow)dock.DataContext).Finished,"sender completion");
        reader.Disconnect();
        Call("ResetViewer");
        await (Task)Get("_mountTask")!;
        try {await shareTask;} catch(IOException){}
        Check(Get("_mounted")==null,"viewer teardown");
    }
}
