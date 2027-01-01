using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media;
using Nearline.Core;

namespace Nearline.Desktop;

public partial class MainWindow
{
    private ExplorerDrive? _mounted;
    private Task _mountTask = Task.CompletedTask;
    private bool _installing;
    private readonly Dictionary<Guid,TransferRow> _driveTransfers = [];
    private long _explorerTick;
    private long _explorerBytes;
    private long _lastExplorerRead;
    private long _lastHostRead, _hostReadBytes, _hostReadTick;
    private void TickExplorer()
    {
        var now = Environment.TickCount64;
        if (_lastExplorerRead!=0 && now-_lastExplorerRead>3000 && _mounted is { } volume)
        {
            _lastExplorerRead=0;
            MountNote.Text=$"Connected in This PC as {volume.Letter}   ·   Disconnect to eject.";
        }
        if (_lastHostRead!=0 && now-_lastHostRead>3000)
        {
            _lastHostRead=0;
            if (_shareStop is not null && (SharingState.Text.StartsWith("Explorer   ·") || SharingState.Text.StartsWith("File Explorer is")))
                SharingState.Text="Drive connected. The other PC can browse and copy files.";
        }
    }
    private const string DriverHash = "69FF8CB37BFEC3A75921C85FFD1C6370B50A9EC4ECEF2CF3A009D488DCBF5465";

    private void UpdateDriveTransfer(DriveProgress progress)
    {
        if (!_driveTransfers.TryGetValue(progress.Id,out var row))
        {
            row = new TransferRow(progress.Name, progress.Peer, Math.Max(0,progress.Size), false,
                (Geometry)FindResource(progress.Size < 0 ? "FolderIcon" : "UploadIcon"));
            if (progress.Size<0) row.PrepareFolder();
            _driveTransfers[progress.Id]=row;
            AddRow(row);
        }
        if (progress.Size>=0)
        {
            if (row.Preparing) row.SetFolderSize(progress.Size);
            row.Advance(progress.Done);
        }
        if (progress.Finished)
        {
            row.Complete(progress.Error is null,progress.Error);
            _driveTransfers.Remove(progress.Id);
            UpdateActivity();
        }
    }

    private void UpdateDock()
    {
        var active = _activity.Where(row=>!row.Finished).ToArray();
        TransfersLabel.Text = active.Length==0 ? "Transfers" : $"Transfers ({active.Length})";
        DockActivity.Content = active.Length>1 ? $"All {active.Length}" : "Details";
        if (active.Length>0)
        {
            TransferDock.DataContext=active[0];
            TransferDock.Visibility=Visibility.Visible;
        }
        else if (TransferDock.DataContext is TransferRow last && !_activity.Contains(last))
            TransferDock.Visibility=Visibility.Collapsed;
        DismissDock.Visibility=active.Length==0 ? Visibility.Visible : Visibility.Collapsed;
        CancelQueue.Visibility=_copyStop is not null && _view?.Node>0 && active.Length>0 ?
            Visibility.Visible : Visibility.Collapsed;
    }

    private void CancelQueue_Click(object sender,RoutedEventArgs e) => _copyStop?.Cancel();
    private void DismissDock_Click(object sender,RoutedEventArgs e) => TransferDock.Visibility=Visibility.Collapsed;
    private void ShowActivity_Click(object sender,RoutedEventArgs e)
    {
        TransfersNav.IsChecked=true;
        TransfersNav_Click(TransfersNav,e);
        Dispatcher.InvokeAsync(()=>ActivityList.BringIntoView(),System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void UpdateDriverHelp()
    {
        EnableDriver.Visibility=ExplorerDrive.Installed ? Visibility.Collapsed : Visibility.Visible;
        ExplorerHelp.Text=ExplorerDrive.Installed ?
            "Accept a drive from a PC running Nearline 1.6 or later to see it in This PC. The drive disconnects when sharing stops or either app goes offline." :
            "Dokan adds a read-only drive to File Explorer. You can already browse in Nearline or open an editable share without the driver.";
    }

    private void SetCapacity(DriveView view)
    {
        if(view.Capacity<=0) {CapacityLabel.Text="Read-only";CapacityBar.Visibility=Visibility.Collapsed;return;}
        var free=Math.Clamp(view.Free,0,view.Capacity);
        CapacityLabel.Text=$"{free/1073741824d:0.#} GB free of {view.Capacity/1073741824d:0.#} GB   ·   Read-only";
        CapacityBar.Value=100d*(view.Capacity-free)/view.Capacity;
        CapacityBar.Foreground=CapacityBar.Value>=90 ? Brushes.IndianRed : BrushFrom("#258BAE");
        CapacityBar.Visibility=Visibility.Visible;
    }

    private void StopExplorer()
    {
        var old=_mounted;
        _mounted=null;
        if (old!=null) _mountTask=Task.WhenAll(_mountTask, Task.Run(old.Dispose));
        _lastExplorerRead=_explorerBytes=_explorerTick=0;
    }

    private void StartExplorer(DriveReader reader,DriveView root)
    {
        OpenExplorerButton.Content=ExplorerDrive.Installed ? "Mounting…" : "Enable Explorer drive";
        OpenExplorerButton.IsEnabled=!ExplorerDrive.Installed;
        if (!ExplorerDrive.Installed)
        {
            MountNote.Text="Enable Explorer once to see this drive in This PC. Nearline works without the driver.";
            return;
        }
        MountNote.Text="Connecting to Windows File Explorer…";
        _mountTask=MountAsync(_mountTask,reader,root);
    }

    private async Task MountAsync(Task previous,DriveReader reader,DriveView root)
    {
        try
        {
            await previous;
            if(_reader!=reader || !reader.Connected) return;
            var drive=await Task.Run(()=>
            {
                var letter=WindowsDrives.Inspect().Free ?? throw new IOException("No free drive letter.");
                return new ExplorerDrive(reader,root,letter);
            });
            if(_reader!=reader || !reader.Connected)
            {
                await Task.Run(drive.Dispose);
                return;
            }
            _mounted=drive;
            drive.Reading+=(name,bytes,_)=>Post(()=>
            {
                if (_mounted!=drive) return;
                var now=Environment.TickCount64;
                if (now-_lastExplorerRead>3000)
                {
                    _explorerBytes=0; _explorerTick=now;
                    MountNote.Text=$"Explorer is reading {name}";
                }
                _explorerBytes+=bytes;
                _lastExplorerRead=now;
                if (now-_explorerTick>=600)
                {
                    MountNote.Text=$"Explorer   ·   {_explorerBytes/(now-_explorerTick)/1000d:0.00} MB/s   ·   {name}";
                    _explorerBytes=0; _explorerTick=now;
                }
            });
            RemoteTitle.Text=$"{reader.Offer.Host.Name}   ·   {reader.Offer.Label}   →   {drive.Letter}";
            OpenExplorerButton.Content="Open in Explorer";
            MountNote.Text=$"Connected in This PC as {drive.Letter}   ·   Disconnect to eject.";
        }
        catch (Exception error)
        {
            if (_reader!=reader) return;
            MountNote.Text=error is IOException ? error.Message : "Windows could not mount the drive. Check Dokan or restart Windows. In-app browsing is available.";
            OpenExplorerButton.Content="Retry mount";
        }
        finally { if (_reader==reader) OpenExplorerButton.IsEnabled=true; }
    }

    private async Task InstallExplorerSupportAsync()
    {
        if (_installing || ExplorerDrive.Installed) return;
        try
        {
                _installing=true;
                EnableDriver.IsEnabled=OpenExplorerButton.IsEnabled=false;
                var file=Path.Combine(AppContext.BaseDirectory,"Extras","Dokan_x64.msi");
                if (!File.Exists(file))
                    throw new IOException("This portable build can browse and copy files in Nearline. Use the full installer to add the optional read-only File Explorer drive.");
                var hash=await Task.Run(()=>
                {
                    using var stream=File.OpenRead(file);
                    return Convert.ToHexString(SHA256.HashData(stream));
                });
                if(hash!=DriverHash) throw new IOException("Driver verification failed. Reinstall Nearline.");
                var settings=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"msiexec.exe"))
                    {UseShellExecute=true,Verb="runas"};
                foreach (var arg in new[]{"/i",file,"/passive","/norestart"}) settings.ArgumentList.Add(arg);
                using var install=Process.Start(settings) ?? throw new IOException("Windows could not start setup.");
                await install.WaitForExitAsync();
                if(install.ExitCode==3010) {SetNotice("Restart Windows to finish installing Explorer support.");return;}
                if(install.ExitCode!=0 || !ExplorerDrive.Installed) throw new IOException($"Dokan installation stopped. Windows code {install.ExitCode}.");
                UpdateDriverHelp();
                SetNotice("Explorer support is ready.");
        }
        catch(Win32Exception error) when(error.NativeErrorCode==1223) { SetNotice("Explorer setup canceled."); }
        catch(Exception error) when(IsBrowseError(error)||error is Win32Exception or ArgumentException)
        { SetNotice(error.Message); }
        finally
        {
            _installing=false;
            EnableDriver.IsEnabled=true;
            if(_mountTask.IsCompleted) OpenExplorerButton.IsEnabled=true;
        }
    }

    private async void Explorer_Click(object sender,RoutedEventArgs e)
    {
        if (_installing) return;
        await InstallExplorerSupportAsync();
        if (!ExplorerDrive.Installed) return;
        try
        {
            if(_reader is not { } reader || _view?.Node is not >0) return;
            if(_mounted is {Running:true} mount)
            {
                var location=_view.Location;
                var driveRoot=mount.Letter+@"\";
                var path=driveRoot;
                if(location.StartsWith(reader.Offer.Label+@"\",StringComparison.Ordinal) &&
                   !location[3..].Contains('/') && location[3..].Split('\\').All(part=>
                      part is not ("." or "..") && part.IndexOfAny(Path.GetInvalidFileNameChars())<0))
                {
                    var candidate=Path.GetFullPath(driveRoot+location[3..]);
                    if(candidate.StartsWith(driveRoot,StringComparison.OrdinalIgnoreCase)) path=candidate;
                }
                var explorer=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"explorer.exe")){UseShellExecute=true};
                explorer.ArgumentList.Add(path);
                Process.Start(explorer);
            }
            else
            {
                var root=await reader.GetDirectoryAsync(1);
                if(_reader==reader) StartExplorer(reader,root);
            }
        }
        catch(Win32Exception error) when(error.NativeErrorCode==1223) { SetNotice("Explorer setup canceled."); }
        catch(Exception error) when(IsBrowseError(error)||error is Win32Exception or ArgumentException)
        {SetNotice(error.Message);}
        finally
        {
            _installing=false;
            EnableDriver.IsEnabled=true;
            if(_mountTask.IsCompleted) OpenExplorerButton.IsEnabled=true;
        }
    }
}
