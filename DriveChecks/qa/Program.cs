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
