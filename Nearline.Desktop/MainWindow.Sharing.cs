using System.IO;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Nearline.Core;

namespace Nearline.Desktop;

public partial class MainWindow
{
    private CancellationTokenSource? _shareStop;
    private DriveInvitation? _invitation;
    private DriveReader? _reader;
    private DriveView? _view;
    private bool _browsing;

    private static string Code(string fingerprint) => $"{fingerprint[..4]} {fingerprint[4..8]}";

    private void UpdateSharePanel(Peer? selected)
    {
        if (OfferButton is null) return;
        var active = _session;
        DeviceCode.Visibility = active is null ? Visibility.Collapsed : Visibility.Visible;
        DeviceCode.Text = active is null ? "" : $"ID  {Code(active.Fingerprint)}";
        QuickCode.Text = active is null ? "" : $"This PC   ·   {Code(active.Fingerprint)}";
        DriveLabel.Text = _shareStop is not null ? "Drives  ·  Sharing" :
            _reader is not null ? "Drives  ·  Linked" : _drives?.Hosted is not null ? "Drives  ·  Windows" : "Drives";
        SharePanel.Visibility = _reader is null || _shareStop is not null ? Visibility.Visible : Visibility.Collapsed;
        BrowsePanel.Visibility = _reader is null ? Visibility.Collapsed : Visibility.Visible;
        QuickHelp.Visibility = _reader is null && _shareStop is null ? Visibility.Visible : Visibility.Collapsed;
        QuickDisk.IsEnabled = _shareStop is null;
        if (_shareStop is not null)
        {
            OfferButton.Content = "Stop sharing";
            OfferButton.IsEnabled = !_shareStop.IsCancellationRequested;
            return;
        }
        var disk = QuickDisk.SelectedItem as string;
        OfferButton.Content = disk is null ? "Share drive" : "Share " + disk[..2];
        OfferButton.IsEnabled = selected is not null && active is not null && disk is not null;
        QuickPeer.Text = active is null ? "Turn on Ready on both PCs" :
            selected is null ? (_visiblePeers.Length > 1 ? "Choose a PC at the top of this page" : "Waiting for a nearby PC…") :
            $"{selected.Name}   ·   {selected.Address}";
        QuickTrust.Text = selected is null ? "Use Nearline 1.6 or later on both Windows PCs for File Explorer." :
            $"Check the other PC shows ID {Code(selected.Fingerprint)}. Share visible files for browsing and copying only.";
    }

    private void HookDriveSharing(LanSession session)
    {
        session.DriveSending += progress => Post(() => UpdateDriveTransfer(progress));
        session.ExplorerReading += (name,bytes) => Post(() =>
        {
            if (_session != session || _shareStop is null) return;
            var now = Environment.TickCount64;
            if (now-_lastHostRead>3000)
            {
                _hostReadBytes=0; _hostReadTick=now;
                SharingState.Text=$"File Explorer is reading {name}";
            }
            _lastHostRead=now;
            _hostReadBytes+=bytes;
            if (now-_hostReadTick >= 600)
            {
                SharingState.Text=$"Explorer   ·   {_hostReadBytes/(now-_hostReadTick)/1000d:0.00} MB/s   ·   {name}";
                _hostReadTick=now;
                _hostReadBytes=0;
            }
        });
        session.DriveOffered += offer => Post(() =>
        {
            if (_session != session || _closing) { offer.Answer(false); return; }
            if (session.IsPaired(offer.Host) && DirectAccept.IsChecked == true)
            {
                offer.Answer(true);
                return;
            }
            _invitation = offer;
            InvitationText.Text = $"{offer.Host.Name} ({offer.Host.Address}) is sharing {offer.Label}   ·   ID {Code(offer.Host.Fingerprint)}\n" +
                (ExplorerDrive.Installed ? "Accept to browse in Nearline and mount a read-only drive." : "Accept to browse and copy files.");
            InvitationBar.Visibility = Visibility.Visible;
            MainScroll.ScrollToTop();
        });
        session.DriveChanged += (offer, reader) => Post(() =>
        {
            if (_session != session || _closing) { reader?.Disconnect(); return; }
            if (_invitation == offer)
            {
                _invitation = null;
                InvitationBar.Visibility = Visibility.Collapsed;
            }
            if (reader is null && _reader?.Offer != offer) return;
            ResetViewer();
            _reader = reader;
            UpdateSharePanel(PeerList.SelectedItem as Peer);
            if (reader is null)
            {
                SetNotice("The shared drive disconnected.");
                return;
            }
            DrivesNav.IsChecked = true;
            DrivesNav_Click(DrivesNav, new RoutedEventArgs());
            RemoteTitle.Text = $"{offer.Host.Name}   ·   {offer.Label}";
            _ = BrowseAsync("root");
            Dispatcher.InvokeAsync(() =>
            {
                if (_reader == reader && DrivesPage.IsVisible) BrowsePanel.BringIntoView(new Rect(0, 0, 1, 1));
            }, System.Windows.Threading.DispatcherPriority.Loaded);
        });
    }

    private void EndDriveSharing()
    {
        _invitation?.Answer(false);
        _invitation = null;
        InvitationBar.Visibility = Visibility.Collapsed;
        _reader?.Disconnect();
        ResetViewer();
        _shareStop?.Cancel();
    }

    private void ResetViewer()
    {
        StopExplorer();
        _back.Clear();
        _forward.Clear();
        _copyStatus="";
        _copyStop?.Cancel();
        _reader = null;
        _view = null;
        _browsing = false;
        RemoteFiles.ItemsSource = null;
        BrowseEmpty.Visibility = Visibility.Visible;
        BrowseEmpty.Text = "Opening…";
        Crumbs.Children.Clear();
        RemoteFilter.Clear();
        BrowseMessage.Text = MountNote.Text = "";
        CapacityBar.Visibility = Visibility.Collapsed;
    }

    private void QuickDisk_Changed(object sender, SelectionChangedEventArgs e) => UpdateSharePanel(PeerList.SelectedItem as Peer);

    private async void OfferDrive_Click(object sender, RoutedEventArgs e)
    {
        if (_shareStop is not null)
        {
            _shareStop.Cancel();
            OfferButton.IsEnabled = false;
            return;
        }
        if (_session is not { } session || PeerList.SelectedItem is not Peer peer ||
            QuickDisk.SelectedItem is not string root || _outbound is null) return;
        SetNotice(null);
        _shareStop = CancellationTokenSource.CreateLinkedTokenSource(_outbound.Token);
        var stop = _shareStop;
        QuickPeer.Text = $"{peer.Name}   ·   {peer.Address}   ·   ID {Code(peer.Fingerprint)}";
        QuickTrust.Text = $"Only this device can browse and copy from {root} in this session. Stop sharing to end access.";
        SharingState.Text = "Sending invitation…";
        UpdateSharePanel(peer);
        try
        {
            var task = Task.Run(() => session.OfferDriveAsync(peer, root, message => Post(() =>
            {
                if (_shareStop == stop) SharingState.Text = message;
            }), stop.Token), stop.Token);
            _outgoing.RemoveAll(t => t.IsCompleted);
            _outgoing.Add(task.ContinueWith(_ => { }, TaskScheduler.Default));
            await task;
            SharingState.Text = "Sharing stopped.";
        }
        catch (OperationCanceledException)
        {
            SharingState.Text = stop.IsCancellationRequested ? "Sharing stopped." : "The invitation or connection timed out. Try again.";
        }
        catch (EndOfStreamException) { SharingState.Text = "The other PC disconnected."; }
        catch (Exception error) when (error is IOException or SocketException or UnauthorizedAccessException or
            AuthenticationException or JsonException or ArgumentException or InvalidOperationException)
        {
            SharingState.Text = stop.IsCancellationRequested ? "Sharing stopped." :
                error is IOException ? error.Message : "Could not open a connection. Use Nearline 1.5 or later on both PCs.";
        }
        finally
        {
            _shareStop = null;
            stop.Dispose();
            UpdateSharePanel(PeerList.SelectedItem as Peer);
        }
    }

    private void AcceptDrive_Click(object sender, RoutedEventArgs e) => AnswerDrive(true);
    private void DeclineDrive_Click(object sender, RoutedEventArgs e) => AnswerDrive(false);
    private void AnswerDrive(bool accept)
    {
        _invitation?.Answer(accept);
        InvitationBar.Visibility = Visibility.Collapsed;
    }

    private void LeaveDrive_Click(object sender, RoutedEventArgs e) => _reader?.Disconnect();
    private async void Root_Click(object sender, RoutedEventArgs e) => await BrowseAsync("root");
    private async void Profile_Click(object sender, RoutedEventArgs e) => await BrowseAsync("profile");
    private async void Parent_Click(object sender, RoutedEventArgs e) => await BrowseAsync("up");
    private async void BrowseRefresh_Click(object sender, RoutedEventArgs e) => await BrowseAsync("refresh");
    private async void OpenRemote_Click(object sender, RoutedEventArgs e) => await BrowseAsync("open");
    private async void CopyRemote_Click(object sender, RoutedEventArgs e) => await CopySelectedAsync();
    private void RemoteFiles_Changed(object sender, SelectionChangedEventArgs e) => UpdateBrowseControls();
    private async void RemoteFiles_Open(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(RemoteFiles, e.OriginalSource as DependencyObject) is ListBoxItem { DataContext: DriveItem item })
        {
            if (item.Folder) await BrowseAsync("open");
            else await CopySelectedAsync();
        }
    }

    private async void RemoteFiles_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || RemoteFiles.SelectedItem is not DriveItem item) return;
        e.Handled = true;
        if (item.Folder && RemoteFiles.SelectedItems.Count == 1) await BrowseAsync("open");
        else await CopySelectedAsync();
    }

    private sealed record Visit(int Node, string Path, string? Selected, double Offset, string Filter);
    private readonly Stack<Visit> _back = new(), _forward = new();
    private CancellationTokenSource? _copyStop;
    private string _copyStatus = "";

    private void UpdateBrowseControls()
    {
        if (CopyItemButton is null || OpenItemButton is null) return;
        var count = RemoteFiles.SelectedItems.Count;
        BrowseTools.IsEnabled = RemoteFiles.IsEnabled = !_browsing;
        BackButton.IsEnabled = _back.Count > 0;
        ForwardButton.IsEnabled = _forward.Count > 0;
        UpButton.IsEnabled = _view?.Location.TrimEnd('\\').Contains('\\') == true;
        CopyItemButton.IsEnabled = !_browsing && count > 0 && _copyStop is null;
        CopyItemButton.Content = count > 1 ? $"Copy {count} items" : "Copy to this PC";
        OpenItemButton.IsEnabled = !_browsing && count == 1 && RemoteFiles.SelectedItem is DriveItem { Folder: true };
        RemoteCount.Text = count > 0 ? $"{count:N0} selected" : $"{RemoteFiles.Items.Count:N0} items";
    }

    private static T? Descendant<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i=0; i< System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root,i);
            if (child is T target) return target;
            if (Descendant<T>(child) is T found) return found;
        }
        return null;
    }

    private Visit? CurrentVisit() => _view is null ? null : new Visit(_view.Node, _view.Location,
        (RemoteFiles.SelectedItem as DriveItem)?.Name, Descendant<ScrollViewer>(RemoteFiles)?.VerticalOffset ?? 0, RemoteFilter.Text);

    private async void Back_Click(object sender, RoutedEventArgs e) => await BrowseAsync("back");
    private async void Forward_Click(object sender, RoutedEventArgs e) => await BrowseAsync("forward");
    private async void Window_MouseNavigate(object sender, MouseButtonEventArgs e)
    {
        if (_reader is null || !DrivesPage.IsVisible || e.ChangedButton is not (MouseButton.XButton1 or MouseButton.XButton2)) return;
        e.Handled = true;
        await BrowseAsync(e.ChangedButton == MouseButton.XButton1 ? "back" : "forward");
    }
    private async void Window_Navigate(object sender, KeyEventArgs e)
    {
        if (_reader is null || !DrivesPage.IsVisible) return;
        var key=e.Key == Key.System ? e.SystemKey : e.Key;
        if (Keyboard.Modifiers == ModifierKeys.Control && key == Key.F)
        {
            RemoteFilter.Focus(); RemoteFilter.SelectAll(); e.Handled=true; return;
        }
        if (RemoteFilter.IsKeyboardFocusWithin && key==Key.Escape)
        {
            RemoteFilter.Clear(); RemoteFiles.Focus(); e.Handled=true; return;
        }
        var action = Keyboard.Modifiers == ModifierKeys.Alt ? key switch
        {
            Key.Left => "back", Key.Right => "forward", Key.Up => "up", _ => ""
        } : key == Key.F5 ? "refresh" :
            key == Key.Back && Keyboard.FocusedElement is not TextBox ? (_back.Count>0 ? "back" : "up") : "";
        if (action.Length == 0) return;
        e.Handled = true;
        await BrowseAsync(action);
    }

    private void FilterChanged(object sender, TextChangedEventArgs e)
    {
        FilterPrompt.Visibility = RemoteFilter.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_view is not null && RemoteFiles is not null) FilterItems();
    }
    private void FilterItems()
    {
        if (_view is null) return;
        var query=RemoteFilter.Text.Trim();
        RemoteFiles.ItemsSource = query.Length==0 ? _view.Items :
            _view.Items.Where(item=>item.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToArray();
        BrowseEmpty.Text = query.Length==0 ? "This folder has no visible items." : "No items match this filter.";
        BrowseEmpty.Visibility = RemoteFiles.Items.Count==0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateBrowseControls();
    }

    private void SetTrail(string location)
    {
        Crumbs.Children.Clear();
        var path="";
        var parts=location.Split('\\',StringSplitOptions.RemoveEmptyEntries);
        foreach(var part in parts)
        {
            if (path.Length!=0)
                Crumbs.Children.Add(new TextBlock { Text="›", VerticalAlignment=VerticalAlignment.Center, Foreground=IdleColor });
            path = path.Length==0 ? part+@"\" : Path.Combine(path,part);
            var target = path;
            var button = new Button { Content=part, Style=(Style)FindResource("Button"), ToolTip=target, MaxWidth=208,
                Background=System.Windows.Media.Brushes.Transparent, BorderThickness=new Thickness(0),
                Padding=new Thickness(7,2,7,2), MinHeight=26, FontSize=12 };
            button.Click+=async (_,_)=>await BrowseAsync("jump",target);
            Crumbs.Children.Add(button);
        }
        CrumbScroll.ScrollToRightEnd();
    }

    private static async Task<DriveView> FollowPath(DriveReader reader,string location)
    {
        var view=await reader.BrowseAsync("root");
        foreach(var name in location.Split('\\',StringSplitOptions.RemoveEmptyEntries).Skip(1))
        {
            var item=view.Items.FirstOrDefault(x=>x.Folder && x.Name.Equals(name,StringComparison.OrdinalIgnoreCase));
            if (item is null) throw new IOException("Folder is no longer available. Return to Drive root.");
            view=await reader.BrowseAsync("open",view.Revision,item.Key);
        }
        return view;
    }

    private async Task BrowseAsync(string action, string? path=null)
    {
        if (_reader is not { } reader || _browsing) return;
        var item=RemoteFiles.SelectedItem as DriveItem;
        if (action=="open" && item is not {Folder:true}) return;
        if (action=="back" && _back.Count==0 || action=="forward" && _forward.Count==0) return;
        var stack = action=="back" ? _back : action=="forward" ? _forward : null;
        if (stack?.Count==0) return;
        var current = CurrentVisit();
        var visit = stack?.Peek();
        _browsing=true;
        UpdateBrowseControls();
        try
        {
            BrowseMessage.Text="Opening folder…";
            DriveView view;
            if (visit is not null)
                view = visit.Node > 0 ? await reader.GetDirectoryAsync(visit.Node,true) : await FollowPath(reader,visit.Path);
            else if (action=="jump") view=await FollowPath(reader,path!);
            else view=await reader.BrowseAsync(action,_view?.Revision ?? 0,item?.Key ?? -1);
            if (_reader!=reader) return;
            if (visit is not null)
            {
                stack!.Pop();
                if(current is not null) (stack==_back ? _forward : _back).Push(current);
            }
            else if(current is not null && current.Path!=view.Location)
            {
                _back.Push(current);
                _forward.Clear();
            }
            else if(current?.Path==view.Location) visit=current;
            _view=view;
            SetTrail(view.Location);
            SetCapacity(view);
            RemoteFilter.Text = visit?.Filter ?? "";
            FilterItems();
            if (visit?.Selected is string selected)
                RemoteFiles.SelectedItem = view.Items.FirstOrDefault(i=>i.Name==selected);
            if (action=="up" && current is not null)
                RemoteFiles.SelectedItem = view.Items.FirstOrDefault(i=>i.Name==Path.GetFileName(current.Path));
            RemoteFiles.UpdateLayout();
            Descendant<ScrollViewer>(RemoteFiles)?.ScrollToVerticalOffset(visit?.Offset ?? 0);
            if (action=="up" && RemoteFiles.SelectedItem is not null) RemoteFiles.ScrollIntoView(RemoteFiles.SelectedItem);
            BrowseMessage.Text=_copyStop is null ? "Double-click to open a folder or copy a file. Use Ctrl or Shift to select several." : _copyStatus;
            if (view.Node==1 && _mounted is null && _mountTask.IsCompleted && current is null) StartExplorer(reader,view);
            else if (view.Node==0)
            {
                OpenExplorerButton.IsEnabled=false;
                MountNote.Text="Update the sharing PC to Nearline 1.6 or later for a drive letter.";
            }
        }
        catch (Exception error) when (IsBrowseError(error))
        {
            if (_reader==reader) BrowseMessage.Text=error is IOException ? error.Message : "The connection ended.";
        }
        finally
        {
            if (_reader==reader)
            {
                _browsing=false;
                UpdateBrowseControls();
            }
        }
    }

    private static bool IsBrowseError(Exception error) => error is IOException or SocketException or OperationCanceledException or
        JsonException or AuthenticationException or InvalidOperationException or UnauthorizedAccessException;

    private async Task CopySelectedAsync()
    {
        if (_reader is not { } reader || _view is not { } view || _copyStop is not null || _browsing) return;
        var choices=RemoteFiles.SelectedItems.Cast<DriveItem>().ToArray();
        if(choices.Length==0) return;
        using var stop=new CancellationTokenSource();
        _copyStop=stop;
        var legacy=view.Node==0;
        _browsing=legacy;
        UpdateBrowseControls();
        var completed=0;
        try
        {
            string last="";
            foreach(var item in choices)
            {
                stop.Token.ThrowIfCancellationRequested();
                _copyStatus=$"Copying {completed+1} of {choices.Length}   ·   {item.Name}";
                BrowseMessage.Text=_copyStatus;
                last=legacy ? await reader.CopyAsync(view.Revision,item.Key) :
                    await reader.CopyNodeAsync(item.Node,stop.Token);
                if(_reader!=reader) return;
                completed++;
            }
            BrowseMessage.Text=choices.Length==1 ? $"Saved {last} in your receive folder." : $"Saved {completed} items in your receive folder.";
        }
        catch(Exception error) when(IsBrowseError(error))
        {
            if(_reader==reader) BrowseMessage.Text=stop.IsCancellationRequested ? $"Canceled. {completed} completed." : $"Saved {completed} of {choices.Length}. {error.Message}";
        }
        finally
        {
            _copyStop=null;
            _copyStatus="";
            if (_reader==reader && legacy) _browsing=false;
            UpdateBrowseControls();
            UpdateDock();
        }
    }
}
