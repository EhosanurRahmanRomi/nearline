using Nearline.Core;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Authentication;

var root = Path.GetFullPath("work/quicktests/run-"+Guid.NewGuid().ToString("N"));
string Make(string path) => Directory.CreateDirectory(Path.Combine(root,path)).FullName;
var source=Make("source");
var target=Make("target");
var project=Make(@"source\Project");
var empty=Make(@"source\Project\Empty");
Make(@"source\.hidden");
File.WriteAllText(Path.Combine(source,".not-listed"),"test");
File.WriteAllText(Path.Combine(source,"hidden.txt"),"test");
File.SetAttributes(Path.Combine(source,"hidden.txt"),FileAttributes.Hidden);
File.WriteAllText(Path.Combine(project,".excluded"),"test");
File.WriteAllText(Path.Combine(project,"বাংলা.txt"),"Nearline test 🪷");
for (int i=0;i<48;i++) File.WriteAllText(Path.Combine(source,"test"+i+".txt"),"payload "+i);
var testFile=Path.Combine(project,"binary.bin");
await File.WriteAllBytesAsync(testFile, RandomNumberGenerator.GetBytes(35*1024*1024));
using var ac=DeviceIdentity.LoadOrCreate(Make("id1"));
using var bc=DeviceIdentity.LoadOrCreate(Make("id2"));
using var cc=DeviceIdentity.LoadOrCreate(Make("id3"));
int NextPort() {using var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();return ((IPEndPoint)listener.LocalEndpoint).Port;}
int pa=NextPort(),pb=NextPort(),pc=NextPort();
await using var a=new LanSession("Test PC",Make("origin"),ac,IPAddress.Loopback,pa,false);
await using var b=new LanSession("Test PC",target,bc,IPAddress.Loopback,pb,false);
await using var c=new LanSession("Test PC",Make("other"),cc,IPAddress.Loopback,pc,false);
using var max=new CancellationTokenSource(TimeSpan.FromSeconds(50));
var token=max.Token;
var peer=await a.ConnectAsync(IPAddress.Loopback,pb);
bool approve=false;
var open=new TaskCompletionSource<DriveReader>(TaskCreationOptions.RunContinuationsAsynchronously);
var closed=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var holdOffer=false;
var receivedOffer=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
b.DriveOffered+=inv=>{if(holdOffer)receivedOffer.TrySetResult();else inv.Answer(approve);};
b.DriveChanged+=(_,reader)=>{if(reader!=null)open.TrySetResult(reader);else closed.TrySetResult();};
void Check(bool ok,string title){if(!ok)throw new Exception("FAIL "+title);Console.WriteLine("PASS "+title);}
try { await a.OfferDriveAsync(peer,source,_=>{},token); throw new Exception("Unexpected grant");}
catch(IOException err){Check(err.Message.Contains("declined"),"reject invitation before listing");}
await closed.Task.WaitAsync(token);
closed=new(TaskCreationOptions.RunContinuationsAsynchronously);
holdOffer=true;
using(var pending = CancellationTokenSource.CreateLinkedTokenSource(token))
{
    var offer=a.OfferDriveAsync(peer,source,_=>{},pending.Token);
    await receivedOffer.Task.WaitAsync(token);
    pending.Cancel();
    try{ await offer; } catch(OperationCanceledException){}
    await closed.Task.WaitAsync(TimeSpan.FromSeconds(4));
    Check(!open.Task.IsCompleted,"withdrawn invite disappears before acceptance");
}
holdOffer=false;
closed=new(TaskCreationOptions.RunContinuationsAsynchronously);
try { await a.OfferDriveAsync(peer with {Fingerprint=c.Fingerprint},source,_=>{},token);throw new Exception("Unverified recipient"); }
catch(IOException){Check(true,"unselected third identity rejected");}
approve=true;
using var share=CancellationTokenSource.CreateLinkedTokenSource(token);
var hostTask=a.OfferDriveAsync(peer,source,_=>{},share.Token);
var reader=await open.Task.WaitAsync(token);
var list=await reader.BrowseAsync("root");
Check(list.Items.Length==49 && !list.Items.Any(i=>i.Name.StartsWith(".")||i.Name=="hidden.txt"),"visible-only listing and 7 frame batches");
var up=await reader.BrowseAsync("up");
Check(up.Location==list.Location,"root cannot move above offered directory");
try {await reader.CopyAsync(list.Revision,0);throw new Exception("Stale grant");}catch(IOException){Check(true,"stale selection rejected");}
try {await reader.CopyAsync(up.Revision,-1);throw new Exception("Invalid item");}catch(IOException){Check(true,"invalid selection rejected");}
var nested=await reader.BrowseAsync("open",up.Revision,up.Items.Single(i=>i.Name=="Project").Key);
Check(nested.Items.Length==3,"open a subfolder and filter private items");
var receipt=await reader.CopyAsync(nested.Revision,nested.Items.Single(i=>i.Name=="binary.bin").Key);
string Hash(string path){using var str=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(str));}
Check(Hash(testFile)==Hash(Path.Combine(target,receipt)),"requested 35 MiB copy arrived intact");
var back=await reader.BrowseAsync("up");
var saved=await reader.CopyAsync(back.Revision,back.Items.Single(i=>i.Name=="Project").Key);
Check(Directory.Exists(Path.Combine(target,saved,"Empty")) && File.Exists(Path.Combine(target,saved,"বাংলা.txt")) && !File.Exists(Path.Combine(target,saved,".excluded")) && Hash(testFile)==Hash(Path.Combine(target,saved,"binary.bin")),"recursive copy and Unicode names");
share.Cancel();
try{await hostTask;}catch(OperationCanceledException){}
await closed.Task.WaitAsync(TimeSpan.FromSeconds(7));
try{await reader.BrowseAsync("root");throw new Exception("access after closure");}catch(OperationCanceledException){Check(true,"host stop revoked viewer");}
peer=await a.ConnectAsync(IPAddress.Loopback,pb);
open=new(TaskCreationOptions.RunContinuationsAsynchronously);
var again=a.OfferDriveAsync(peer,source,_=>{},token);
var second=await open.Task.WaitAsync(token);
await second.BrowseAsync("root");
second.Disconnect();
try {await again.WaitAsync(TimeSpan.FromSeconds(5));}catch(IOException){}
Check(again.IsCompleted,"viewer disconnect ended sharing");
peer=await a.ConnectAsync(IPAddress.Loopback,pb);
open=new(TaskCreationOptions.RunContinuationsAsynchronously);
var third=a.OfferDriveAsync(peer,source,_=>{},token);
var reading=await open.Task.WaitAsync(token);
var top=await reading.BrowseAsync("root");
var sub=await reading.BrowseAsync("open",top.Revision,top.Items.Single(i=>i.Name=="Project").Key);
var failed=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
b.Receiving+=item=>reading.Disconnect();
b.ReceiveFinished+=(_,saved,error)=>{if(saved==null) failed.TrySetResult();};
try{await reading.CopyAsync(sub.Revision,sub.Items.Single(i=>i.Name=="binary.bin").Key);}catch(Exception e) when(e is OperationCanceledException or IOException){}
try{await third.WaitAsync(TimeSpan.FromSeconds(5));}catch(Exception e)when(e is IOException or OperationCanceledException){}
await failed.Task.WaitAsync(TimeSpan.FromSeconds(5));
Check(!File.Exists(Path.Combine(target,"binary (1).bin")),"disconnect cancels ongoing copy");
