using Nearline.Core;
using Nearline.Desktop;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
var test = Path.GetFullPath("work/mount/local-test");
string Make(string folder) => Directory.CreateDirectory(Path.Combine(test,folder)).FullName;
var root=Make("source");
var folder=Make(@"source\Documents\Folder two");
var source=Path.Combine(folder,"বই.bin");
var sample=RandomNumberGenerator.GetBytes(24*1024*1024+511);
await File.WriteAllBytesAsync(source,sample);
File.WriteAllText(Path.Combine(root,"Example.txt"),"Test volume");
File.WriteAllText(Path.Combine(root,".skipped"),"private");
var target=Make("received");
using var certA=DeviceIdentity.LoadOrCreate(Make("client"));
using var certB=DeviceIdentity.LoadOrCreate(Make("server"));
int Port(){using var l=new TcpListener(IPAddress.Loopback,0);l.Start();return ((IPEndPoint)l.LocalEndpoint).Port;}
var aPort=Port();var bPort=Port();
var key=ExtremeLink.Generate();
await using var a=new LanSession("Demo laptop",root,certA,port:aPort,direct:new ExtremeLink(key,IPAddress.Loopback));
await using var b=new LanSession("Demo viewer",target,certB,port:bPort,direct:new ExtremeLink(key,IPAddress.Loopback,IPAddress.Loopback,aPort));
using var stop=new CancellationTokenSource(TimeSpan.FromMinutes(3));
while(a.Peers().Length==0 || b.Peers().Length==0) await Task.Delay(50,stop.Token);
var peer=a.Peers().Single();
var ready=new TaskCompletionSource<DriveReader>(TaskCreationOptions.RunContinuationsAsynchronously);
b.DriveOffered+=i=>i.Answer(b.IsPaired(i.Host));
b.DriveChanged+=(i,r)=>{if(r!=null) ready.TrySetResult(r);};
a.DriveSending+=p=>{if(p.Finished) Console.WriteLine($"Host sent {p.Name}, bytes {p.Done}, error {p.Error}");};
var host=a.OfferDriveAsync(peer,root,Console.WriteLine,stop.Token);
var reader=await ready.Task.WaitAsync(stop.Token);
void Check(bool c,string text){if(!c)throw new Exception("FAIL "+text);Console.WriteLine("PASS "+text);}
var view=await reader.BrowseAsync("root");
var doc=view.Items.Single(i=>i.Name=="Documents");
var docs=await reader.GetDirectoryAsync(doc.Node,true);
var nested=await reader.GetDirectoryAsync(docs.Items[0].Node,true);
var selected=nested.Items[0];
Check((await reader.ReadAsync(selected,211,521)).SequenceEqual(sample.Skip(211).Take(521)),"authenticated partial read");
var letter = WindowsDrives.Inspect().Free ?? throw new Exception("No free letter");
var mountPoint=letter+@"\";
Console.WriteLine("Mounting "+mountPoint);
using(var disk=new ExplorerDrive(reader,view,letter))
{
    var drive = new DriveInfo(mountPoint);
    Check(disk.Running && drive.IsReady && drive.VolumeLabel.StartsWith("Nearline"),"mounted "+drive.VolumeLabel+" as "+letter);
    Check(drive.TotalSize>0 && drive.AvailableFreeSpace>0 && drive.DriveType==DriveType.Fixed,"real capacity and fixed disk classification");
    var children=Directory.EnumerateFileSystemEntries(mountPoint).Select(Path.GetFileName).ToArray();
    Console.WriteLine(string.Join(", ",children));
    Check(children.Contains("Documents")&&!children.Contains(".skipped"),"directory enumeration");
    var file=Path.Combine(mountPoint,@"Documents\Folder two\বই.bin");
    Check(new FileInfo(file).Length==sample.Length,"nested Unicode file");
    await using(var random=File.OpenRead(file))
    {
        random.Position=524270;
        var buffer=new byte[884111];
        await random.ReadExactlyAsync(buffer);
        Check(buffer.SequenceEqual(sample.Skip(524270).Take(buffer.Length)),"seek and cross-block read");
    }
    var concurrent=reader.CopyNodeAsync(doc.Node,stop.Token);
    var copy=Path.Combine(test,"Editable-copy.bin");
    File.Copy(file,copy,true);
    var back=await reader.GetDirectoryAsync(docs.Node,true);
    Check(back.Location==docs.Location,"navigation during a copy");
    Check(File.ReadAllBytes(copy).SequenceEqual(sample),"file copied via physical Windows mount");
    Check(!new FileInfo(copy).IsReadOnly,"downloaded copy is editable");
    var saved=await concurrent;
    Check(File.ReadAllBytes(Path.Combine(target,saved,@"Folder two\বই.bin")).SequenceEqual(sample),"simultaneous in-app folder copy");
    try{using var denied=File.Open(file,FileMode.Open,FileAccess.Write);throw new Exception("Unexpected write permission");}
    catch(Exception e) when (e is UnauthorizedAccessException or IOException) {Check(true,"source protected from writes");}
    if(args.Contains("--hold")){Console.WriteLine("Holding test mount...");await Task.Delay(55000);}
}
await Task.Delay(500);
Check(!Directory.Exists(mountPoint),"unmounted cleanly");
reader.Disconnect();
try{await host;}catch(IOException){}

foreach (var extreme in new[] { false, true })
{
    var mode = extreme ? "Extreme" : "Ready";
    var isolated = Make("edit-" + Guid.NewGuid().ToString("N"));
    var first = Directory.CreateDirectory(Path.Combine(isolated, "first")).FullName;
    var second = Directory.CreateDirectory(Path.Combine(isolated, "second")).FullName;
    var pa = Port();
    var pb = Port();
    var code = ExtremeLink.Generate();
    await using var firstSession = new LanSession("Editable host", first, certA, IPAddress.Loopback, pa, false,
        extreme ? new ExtremeLink(code, IPAddress.Loopback) : null);
    await using var secondSession = new LanSession("Editable guest", second, certB, IPAddress.Loopback, pb, false,
        extreme ? new ExtremeLink(code, IPAddress.Loopback, IPAddress.Loopback, pa) : null);
    if (!extreme) await secondSession.ConnectAsync(IPAddress.Loopback, pa);
    while (firstSession.Peers().Length == 0 || secondSession.Peers().Length == 0) await Task.Delay(35, stop.Token);
    var firstPeer = firstSession.Peers().Single();
    var secondPeer = secondSession.Peers().Single();
    using var firstShare = new EditShare(first);
    using var secondShare = new EditShare(second);
    firstSession.EditMountRequested += request => request.Approve(firstShare);
    secondSession.EditMountRequested += request => request.Approve(secondShare);
    var clients = await Task.WhenAll(firstSession.OpenEditDriveAsync(firstPeer, stop.Token),
        secondSession.OpenEditDriveAsync(secondPeer, stop.Token));
    using var firstClient = clients[0];
    using var secondClient = clients[1];
    try { firstClient.Stat(@"..\first"); throw new Exception("Traversal escaped the approved folder."); }
    catch (IOException error) when ((error.HResult & 0xffff) == 5) { Check(true, mode + " rejects traversal"); }

    if (extreme)
    {
        var outside = Path.Combine(isolated, "outside.txt");
        File.WriteAllText(outside, "private");
        try
        {
            var junction = Path.Combine(second, "outside");
            var link = new System.Diagnostics.ProcessStartInfo("cmd.exe")
            { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
            foreach (var part in new[] { "/d", "/c", "mklink", "/j", junction, isolated }) link.ArgumentList.Add(part);
            using var process = System.Diagnostics.Process.Start(link)!;
            process.WaitForExit();
            Check(process.ExitCode == 0, "test junction created");
            try { firstClient.Stat(@"outside\outside.txt"); throw new Exception("Junction escaped the approved folder."); }
            catch (IOException error) when ((error.HResult & 0xffff) == 5) { Check(true, "junction traversal rejected"); }
            Directory.Delete(junction);
        }
        finally { File.Delete(outside); }
        var systemDesktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        using var desktopShare = new EditShare(systemDesktop);
        Check(true, "host accepts the actual OneDrive Desktop root without following a junction");
    }

    var firstLetter = WindowsDrives.Inspect().Free ?? throw new Exception("No free letter");
    using var outgoing = new EditableExplorerDrive(firstClient, firstLetter);
    async Task CheckMount(string letter, string expected, string description)
    {
        var drive = new DriveInfo(letter + @"\");
        var deadline = Environment.TickCount64 + 5000;
        string? actual = null;
        do
        {
            try { actual = drive.IsReady ? drive.VolumeLabel : null; }
            catch (IOException) { actual = null; }
            if (actual == expected) break;
            await Task.Delay(100, stop.Token);
        } while (Environment.TickCount64 < deadline);
        Check(actual == expected, $"{description} at {letter} (label: {actual ?? "not ready"})");
    }
    await CheckMount(firstLetter, "Nearline - Editable guest", mode + " first writable Windows mount");
    var secondLetter = WindowsDrives.Inspect().Free ?? throw new Exception("No second free letter");
    using var incoming = new EditableExplorerDrive(secondClient, secondLetter);
    await CheckMount(secondLetter, "Nearline - Editable host", mode + " reverse writable Windows mount");
    async Task Exercise(string drive, string host)
    {
        var folder = drive + @"\New folder";
        Directory.CreateDirectory(folder);
        var original = Path.Combine(folder, "test.txt");
        var data = RandomNumberGenerator.GetBytes(3 * EditDriveClient.BlockSize + 17);
        await File.WriteAllBytesAsync(original, data);
        Check(File.ReadAllBytes(Path.Combine(host, "New folder", "test.txt")).SequenceEqual(data), mode + " Windows drive write reaches host");
        Check(File.ReadAllBytes(original).SequenceEqual(data), mode + " Windows drive read matches bytes");
        using (var modify = File.Open(original, FileMode.Open, FileAccess.Write))
        {
            modify.Position = 123;
            modify.WriteByte(42);
            modify.SetLength(912);
        }
        var renamed = Path.Combine(folder, "renamed.txt");
        File.Move(original, renamed);
        Check(File.ReadAllBytes(Path.Combine(host, "New folder", "renamed.txt")) is { Length: 912 } changed && changed[123] == 42,
            mode + " Windows drive edit, truncate and rename");
        File.Delete(renamed);
        Directory.Delete(folder);
        Check(!Directory.Exists(Path.Combine(host, "New folder")), mode + " Windows drive file and folder delete");
    }

    await Exercise(firstLetter, second);
    secondShare.Dispose();
    try { firstClient.Stat(""); throw new Exception("Revoked drive remained readable."); }
    catch (Exception error) when (error is IOException or System.Net.Sockets.SocketException)
    { Check(true, mode + " stopping access revokes the mount connection"); }
    outgoing.Dispose();

    await Exercise(secondLetter, first);
}
