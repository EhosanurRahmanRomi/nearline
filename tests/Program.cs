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

var declineEdit = new TaskCompletionSource<WritableDriveRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
void DeclineEdit(WritableDriveRequest request) { declineEdit.TrySetResult(request); request.Answer(false); }
b.WritableDriveRequested += DeclineEdit;
peer = await a.ConnectAsync(IPAddress.Loopback, pb);
try { await a.RequestWritableDriveAsync(peer, token); throw new Exception("Edit rejection was ignored."); }
catch (IOException error) { Check(error.Message.Contains("declined"), "Ready edit access must be approved"); }
Check((await declineEdit.Task.WaitAsync(token)).Peer.Fingerprint == a.Fingerprint, "edit request shows authenticated identity");
b.WritableDriveRequested -= DeclineEdit;

var withdrawnEdit = new TaskCompletionSource<WritableDriveRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
void HoldEdit(WritableDriveRequest request) => withdrawnEdit.TrySetResult(request);
b.WritableDriveRequested += HoldEdit;
using (var canceled = CancellationTokenSource.CreateLinkedTokenSource(token))
{
    var request = a.RequestWritableDriveAsync(peer, canceled.Token);
    var received = await withdrawnEdit.Task.WaitAsync(token);
    canceled.Cancel();
    try { await request; } catch (OperationCanceledException) { }
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
    using var stopWaiting = CancellationTokenSource.CreateLinkedTokenSource(received.Cancellation, deadline.Token);
    try { await Task.Delay(Timeout.Infinite, stopWaiting.Token); } catch (OperationCanceledException) { }
    Check(received.Cancellation.IsCancellationRequested, "withdrawing a request cancels the owner’s approval");
}
b.WritableDriveRequested -= HoldEdit;

var key=ExtremeLink.Generate();
Check(ExtremeLink.Normalize($"{key[..4]}-{key[4..8]} {key[8..]}".ToLowerInvariant())==key,"normalized session code");
try { ExtremeLink.Normalize("000000000000"); throw new Exception("bad key accepted"); }
catch (ArgumentException) { Check(true,"invalid code rejected"); }
var hostPort=NextPort();
var hostRoot=Make("hotspot");
var guestRoot=Make("guest");
ExtremeLink ClientLink(string password) => new(password,IPAddress.Loopback,IPAddress.Loopback,hostPort);
await using var hotspot=new LanSession("Host",hostRoot,ac,port:hostPort,direct:new ExtremeLink(key,IPAddress.Loopback));
try { await c.ConnectAsync(IPAddress.Loopback,hostPort); throw new Exception("normal LAN discovery accepted"); }
catch(IOException) { Check(true,"no ordinary LAN join in Extreme mode"); }
await using (var wrong=new LanSession("Wrong",Make("wrong"),cc,port:NextPort(),direct:ClientLink(ExtremeLink.Generate())))
{
    await Task.Delay(1900,token);
    Check(hotspot.Peers().Length==0 && wrong.Peers().Length==0,"wrong pairing code rejected");
}
await using var guest=new LanSession("Guest",guestRoot,bc,port:NextPort(),direct:ClientLink(key));
while (hotspot.Peers().Length==0 || guest.Peers().Length==0) await Task.Delay(40,token);
var hostPeer=guest.Peers().Single();
var guestPeer=hotspot.Peers().Single();
Check(hotspot.IsPaired(guestPeer) && guest.IsPaired(hostPeer),"mutual pairing on direct route");
static void ApprovePairedEdit(LanSession session, WritableDriveRequest request) => request.Answer(session.IsPaired(request.Peer));
hotspot.WritableDriveRequested += request => ApprovePairedEdit(hotspot, request);
guest.WritableDriveRequested += request => ApprovePairedEdit(guest, request);
await Task.WhenAll(hotspot.RequestWritableDriveAsync(guestPeer, token), guest.RequestWritableDriveAsync(hostPeer, token));
Check(true, "both Extreme peers can approve editing at the same time");
await using(var extra=new LanSession("Third",Make("extra"),cc,port:NextPort(),direct:ClientLink(key)))
{
    await Task.Delay(1700,token);
    Check(extra.Peers().Length==0 && hotspot.Peers().Single().Fingerprint==guest.Fingerprint,"third PC cannot replace a paired device");
}
try { await c.SendTextAsync(hostPeer,"unpaired",token); throw new Exception("unpaired text received"); }
catch(IOException) { Check(true,"unpaired sender blocked"); }
var message=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
hotspot.TextReceived+=x=>message.TrySetResult(x.Text);
await guest.SendTextAsync(hostPeer,"Nearline 🔗",token);
Check(await message.Task.WaitAsync(token)=="Nearline 🔗","paired text arrival");
var speed=await guest.TestSpeedAsync(hostPeer,_=>{},token);
Check(speed.Samples.Select(s=>s.Streams).SequenceEqual(new[]{1,2,4}) && speed.Best.MegabytesPerSecond>0 &&
    guest.LastSpeedTest(hostPeer)==speed,"paired speed test and stream selection");
var sending=hotspot.SendAsync(guestPeer,testFile,_=>{},token);
var returning=guest.SendFolderAsync(hostPeer,FolderPlan.Create(project,token),_=>{},token);
await Task.WhenAll(sending,returning);
Check(Hash(Path.Combine(guestRoot,sending.Result.SavedAs))==Hash(testFile) &&
    Hash(Path.Combine(hostRoot,returning.Result.SavedAs,"binary.bin"))==Hash(testFile),"paired file and folder transfers in both directions");
var directReader=new TaskCompletionSource<DriveReader>(TaskCreationOptions.RunContinuationsAsynchronously);
guest.DriveOffered+=offer=>offer.Answer(guest.IsPaired(offer.Host));
guest.DriveChanged+=(_,r)=>{if(r!=null)directReader.TrySetResult(r);};
using var driveStop=CancellationTokenSource.CreateLinkedTokenSource(token);
var sharing=hotspot.OfferDriveAsync(guestPeer,project,_=>{},driveStop.Token);
var disk=await directReader.Task.WaitAsync(token);
var contents=await disk.BrowseAsync("root");
var file=contents.Items.Single(i=>i.Name=="binary.bin");
var window=await disk.ReadWindowAsync(file,123,524288,8);
Check(window.SelectMany(p=>p).SequenceEqual(File.ReadAllBytes(testFile).Skip(123).Take(8*524288)),"paired drive with pipelined reads");
try { await disk.ReadWindowAsync(file with { Modified=file.Modified+1 },0,524288,8); throw new Exception("stale window accepted"); }
catch(IOException) { Check((await disk.BrowseAsync("root")).Items.Length==contents.Items.Length,"directory browsing recovers after a stale window"); }
driveStop.Cancel();
try { await sharing; } catch(OperationCanceledException) {}
