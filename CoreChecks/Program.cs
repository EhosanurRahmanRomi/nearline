using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text.Json;
using Nearline.Core;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

if (args.Length == 1 && args[0] == "--android-peer")
{
    var basePath = Path.Combine(Environment.CurrentDirectory, "work", "qa", "android-peer");
    var received = Directory.CreateDirectory(Path.Combine(basePath, "received")).FullName;
    var source = Directory.CreateDirectory(Path.Combine(basePath, "source")).FullName;
    var sample = Path.Combine(source, "nearline-windows-sample.txt");
    await File.WriteAllTextAsync(sample, "Nearline cross-platform file from Windows.\n");
    using var identity = DeviceIdentity.LoadOrCreate(Path.Combine(basePath, "identity"));
    await using var qa = new LanSession("Windows QA", received, identity, IPAddress.Loopback, discovery: false);
    var incomingText = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    var incomingFile = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    qa.TextReceived += text =>
    {
        Console.WriteLine($"Android → Windows text received ({text.Text.Length} characters): {text.Text}");
        incomingText.TrySetResult(text.Text);
    };
    qa.ReceiveFinished += (_, saved, error) =>
    {
        if (saved is not null)
        {
            Console.WriteLine($"Android → Windows file received: {Path.GetFileName(saved)}");
            incomingFile.TrySetResult(saved);
        }
        else if (error is not null) Console.WriteLine($"Android → Windows file error: {error}");
    };
    Console.WriteLine("Windows QA listening on loopback. Connect Android manually to 10.0.2.2.");
    using var duration = new CancellationTokenSource(TimeSpan.FromMinutes(6));
    Peer? phone = null;
    while (phone is null)
    {
        phone = qa.Peers().FirstOrDefault();
        await Task.Delay(250, duration.Token);
    }
    Console.WriteLine($"Android TLS identity discovered for {phone.Name}.");
    var viaEmulator = phone with { Address = IPAddress.Loopback, Port = 43873 };
    await Task.WhenAll(
        qa.SendTextAsync(viaEmulator, "Windows to Android https://example.com/nearline", duration.Token),
        qa.SendAsync(viaEmulator, sample, _ => { }, duration.Token));
    Console.WriteLine("Windows → Android delivered both the file and the text.");
    await Task.WhenAll(incomingText.Task, incomingFile.Task).WaitAsync(duration.Token);
    Console.WriteLine("Cross-platform file and text transfers completed in both directions.");
    return;
}

if (args.Length == 1 && args[0] == "--ui-peer")
{
    var basePath = Path.Combine(Environment.CurrentDirectory, "work", "qa", "ui-peer");
    var destinationFolder = Directory.CreateDirectory(Path.Combine(basePath, "received")).FullName;
    using var certificate = DeviceIdentity.LoadOrCreate(Path.Combine(basePath, "identity"));
    await using var peer = new LanSession("Nearline test receiver", destinationFolder, certificate, port: 43872, discovery: false);
    var address = IPAddress.Parse(LanSession.LocalAddressLabel());
    using var sender = new UdpClient(new IPEndPoint(address, 0));
    var target = new IPEndPoint(address, LanSession.Port);
    var packet = JsonSerializer.SerializeToUtf8Bytes(new
    {
        App = "Nearline", Version = 1, peer.Fingerprint, Device = "Nearline test receiver", Port = 43872, Ready = true
    });
    var delivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    peer.ReceiveFinished += (_, saved, _) =>
    {
        if (saved is not null)
        {
            Console.WriteLine($"PASS: desktop app delivered {Path.GetFileName(saved)} ({new FileInfo(saved).Length} bytes)");
            delivered.TrySetResult();
        }
    };
    Console.WriteLine("Local UI peer ready.");
    using var duration = new CancellationTokenSource(TimeSpan.FromMinutes(3));
    try
    {
        while (!delivered.Task.IsCompleted)
        {
            await sender.SendAsync(packet, target, duration.Token);
            await Task.WhenAny(delivered.Task, Task.Delay(900, duration.Token));
            duration.Token.ThrowIfCancellationRequested();
        }
        await Task.Delay(1500, duration.Token);
    }
    catch (OperationCanceledException)
    {
        Console.Error.WriteLine("UI peer timed out without a transfer.");
        Environment.ExitCode = 2;
    }
    return;
}

var root = Path.Combine(Environment.CurrentDirectory, "work", "qa", "run-" + Guid.NewGuid().ToString("N"));
var nestedEntry = typeof(FolderPlan).GetNestedType("Entry", System.Reflection.BindingFlags.NonPublic)!;
var testPath = typeof(FolderPlan).GetMethod("Destination", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
foreach (var invalid in new[]{"../file", "/file", "a\\b", "f:stream", "unknown/child", "aux.exe", "name.", " ", "./name", "a//b", ".nearline-x.part"})
{
    var item = Activator.CreateInstance(nestedEntry, invalid, false, 0L);
    try { testPath.Invoke(null, [root,item,new HashSet<string>()]); throw new Exception("Invalid path accepted: " + invalid); }
    catch(System.Reflection.TargetInvocationException error) when(error.InnerException is IOException) {}
}
Check(true, "folder name, path and parent validation");
var receiveA = Directory.CreateDirectory(Path.Combine(root, "receiver-a")).FullName;
var receiveB = Directory.CreateDirectory(Path.Combine(root, "receiver-b")).FullName;
var changedB = Directory.CreateDirectory(Path.Combine(root, "receiver-b-new")).FullName;
var fromA = Directory.CreateDirectory(Path.Combine(root, "source-a")).FullName;
var fromB = Directory.CreateDirectory(Path.Combine(root, "source-b")).FullName;
var identityA = Path.Combine(root, "identity-a");
using var certA = DeviceIdentity.LoadOrCreate(identityA);
using var certAAgain = DeviceIdentity.LoadOrCreate(identityA);
using var certB = DeviceIdentity.LoadOrCreate(Path.Combine(root, "identity-b"));
Check(DeviceIdentity.Fingerprint(certA) == DeviceIdentity.Fingerprint(certAAgain) && certAAgain.HasPrivateKey, "persistent Windows identity");

var loopback = IPAddress.Loopback;
var portA = GetPort();
var portB = GetPort();
while (portB == portA) portB = GetPort();
using (var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2)))
{
    await using var a = new LanSession("PC Alpha", receiveA, certA, loopback, portA, discovery: false);
    await using var b = new LanSession("PC Bravo", receiveB, certB, loopback, portB, discovery: false);
    var peerB = await a.ConnectAsync(loopback, portB);
    var peerA = b.Peers().Single();
    Check(peerA.Name == "PC Alpha" && peerA.Port == portA && peerB.Name == "PC Bravo", "one IP connection discovers both sides");

    var textA = new TaskCompletionSource<IncomingText>(TaskCreationOptions.RunContinuationsAsynchronously);
    var textB = new TaskCompletionSource<IncomingText>(TaskCreationOptions.RunContinuationsAsynchronously);
    a.TextReceived += message => textA.TrySetResult(message);
    b.TextReceived += message => textB.TrySetResult(message);
    const string sampleText = "https://example.com/nearline\nবাংলা & emoji 📨";
    await Task.WhenAll(a.SendTextAsync(peerB, sampleText, deadline.Token), b.SendTextAsync(peerA, sampleText, deadline.Token));
    Check((await textA.Task.WaitAsync(deadline.Token)).Text == sampleText &&
        (await textB.Task.WaitAsync(deadline.Token)).Text == sampleText, "Unicode text and links arrive intact in both directions");

    var aFile = Path.Combine(fromA, "sample-α.exe");
    var bFile = Path.Combine(fromB, "sample-β.dat");
    await MakeFileAsync(aFile, 64);
    await MakeFileAsync(bFile, 64);
    var watch = Stopwatch.StartNew();
    await Task.WhenAll(a.SendAsync(peerB, aFile, _ => { }, deadline.Token), b.SendAsync(peerA, bFile, _ => { }, deadline.Token));
    Console.WriteLine($"128 MiB full-duplex streaming finished in {watch.Elapsed.TotalSeconds:F2}s over loopback.");
    Check(await HashAsync(aFile) == await HashAsync(Path.Combine(receiveB, Path.GetFileName(aFile))) &&
          await HashAsync(bFile) == await HashAsync(Path.Combine(receiveA, Path.GetFileName(bFile))), "two-way file contents match byte for byte");

    var empty = Path.Combine(fromA, "keep-both.txt");
    await File.WriteAllBytesAsync(empty, []);
    var original = Path.Combine(receiveB, "keep-both.txt");
    await File.WriteAllTextAsync(original, "original");
    var duplicates = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => a.SendAsync(peerB, empty, _ => { }, deadline.Token)));
    Check(duplicates.Select(item => item.SavedAs).Distinct().Count() == 3 &&
        duplicates.All(item => new FileInfo(Path.Combine(receiveB, item.SavedAs)).Length == 0) &&
        await File.ReadAllTextAsync(original) == "original", "concurrent duplicates, empty files and no overwrites");

    var tree = Directory.CreateDirectory(Path.Combine(fromA, "Photos.2026")).FullName;
    var nested = Directory.CreateDirectory(Path.Combine(tree, "বাংলা", "🦉")).FullName;
    Directory.CreateDirectory(Path.Combine(tree, "Empty"));
    await File.WriteAllBytesAsync(Path.Combine(tree, "empty.txt"), []);
    await File.WriteAllTextAsync(Path.Combine(nested, "notes.txt"), sampleText);
    File.Copy(aFile, Path.Combine(nested, "large.bin"));
    File.Copy(bFile, Path.Combine(tree, "another.bin"));
    var plan = FolderPlan.Create(tree, deadline.Token);
    var total = 0L;
    var sent = await a.SendFolderAsync(peerB, plan, n => total = n, deadline.Token);
    var targetTree = Path.Combine(receiveB, sent.SavedAs);
    Check(total == plan.Size && Directory.Exists(Path.Combine(targetTree, "Empty")) &&
        File.Exists(Path.Combine(targetTree, "empty.txt")) &&
        await File.ReadAllTextAsync(Path.Combine(targetTree, "বাংলা", "🦉", "notes.txt")) == sampleText &&
        await HashAsync(Path.Combine(targetTree, "বাংলা", "🦉", "large.bin")) == await HashAsync(aFile) &&
        await HashAsync(Path.Combine(targetTree, "another.bin")) == await HashAsync(bFile),
        "folder with 2 parallel-stream files, Unicode directories, empty file and empty subfolder");
    Directory.CreateDirectory(Path.Combine(fromB, "Photos.2026"));
    var smallPlan = FolderPlan.Create(Path.Combine(fromB, "Photos.2026"), deadline.Token);
    var emptyTree = await a.SendFolderAsync(peerB, smallPlan, _ => {}, deadline.Token);
    Check(emptyTree.SavedAs == "Photos.2026 (1)" && !Directory.EnumerateFileSystemEntries(Path.Combine(receiveB,emptyTree.SavedAs)).Any(),
        "empty root and duplicate folder naming");
    using var cancelTree = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
    var treeFailure = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    b.ReceiveFinished += (item, saved, _) => { if (item.IsFolder && saved is null) treeFailure.TrySetResult(); };
    var cut = a.SendFolderAsync(peerB, plan, n => { if(n > 0) cancelTree.Cancel(); }, cancelTree.Token);
    try { await cut; } catch (OperationCanceledException) when(cancelTree.IsCancellationRequested) {}
    await treeFailure.Task.WaitAsync(deadline.Token);
    await WaitForAsync(() => !Directory.EnumerateDirectories(receiveB, "*.part").Any());
    Check(Directory.GetDirectories(receiveB).Length == 2, "interrupted folder removed without merging or overwriting");
    var changing = Directory.CreateDirectory(Path.Combine(fromA,"changing")).FullName;
    var changingPath = Path.Combine(changing,"initially-empty.txt");
    await File.WriteAllTextAsync(changingPath,"");
    var changingPlan = FolderPlan.Create(changing,deadline.Token);
    await File.WriteAllTextAsync(changingPath, "changed");
    try { await a.SendFolderAsync(peerB, changingPlan, _=>{}, deadline.Token); throw new Exception("Expected a source change failure"); }
    catch(IOException e) when (e.Message.Contains("changed while sending")) {}
    await WaitForAsync(() => !Directory.EnumerateDirectories(receiveB, "*.part").Any());
    Check(!Directory.Exists(Path.Combine(receiveB,"changing")), "changed source prevents incomplete delivery");
    var series = Directory.CreateDirectory(Path.Combine(fromA, "data-set")).FullName;
    for (var i=0;i<225;i++) await File.WriteAllTextAsync(Path.Combine(series,i+".txt"),sampleText);
    var payload = Path.Combine(series,"compressible.dat");
    await File.WriteAllBytesAsync(payload,Enumerable.Range(0, 2000009).Select(i => (byte)(i % 193)).ToArray());
    var mixed = await a.SendFolderAsync(peerB, FolderPlan.Create(series, deadline.Token), _=>{}, deadline.Token);
    Check(Directory.GetFiles(Path.Combine(receiveB,mixed.SavedAs)).Length == 226 &&
        await HashAsync(payload) == await HashAsync(Path.Combine(receiveB,mixed.SavedAs,"compressible.dat")) &&
        await File.ReadAllTextAsync(Path.Combine(receiveB,mixed.SavedAs,"39.txt")) == sampleText, "coalesced small files with a compressed single-stream file");
    var ft = typeof(FolderPlan).Assembly.GetType("Nearline.Core.FileTransfer")!;
    using(var handle = File.OpenHandle(payload, options:FileOptions.Asynchronous))
    {
        var writer = Activator.CreateInstance(ft,handle,RandomAccess.GetLength(handle),true,(Action<long>)(_=>{}),true)!;
        var wire = new MemoryStream();
        await (Task)ft.GetMethod("CopyAsync")!.Invoke(writer,[new List<Stream>{wire},false,deadline.Token])!;
        Check(wire.Length < RandomAccess.GetLength(handle)/2,$"packing reduced a repetitive 2,000,009-byte fixture to {wire.Length} framed bytes");
    }
    foreach(var keepLock in new[]{false,true})
    {
        var caseName = keepLock ? "held" : "transient";
        var toLock = Directory.CreateDirectory(Path.Combine(fromA,caseName)).FullName;
        File.Copy(payload,Path.Combine(toLock,"data.bin"));
        SafeFileHandle? locked = null;
        void LockFolder(IncomingFile item,long count)
        {
            if(item.Name != caseName || locked != null || count<1) return;
            var staging = Directory.EnumerateDirectories(receiveB, ".nearline-*.part").Select(p=>Path.Combine(p,caseName)).Single(Directory.Exists);
            locked=CreateFileW(staging,0x80000000,3,IntPtr.Zero,3,0x02000000,IntPtr.Zero);
            if (locked.IsInvalid) throw new Exception("Could not reproduce lock.");
            if(!keepLock) _=Task.Run(async()=> {await Task.Delay(850); locked.Dispose();});
        }
        b.ReceiveProgress += LockFolder;
        var watchLock=Stopwatch.StartNew();
        var receipt = await a.SendFolderAsync(peerB, FolderPlan.Create(toLock, deadline.Token), _=>{}, deadline.Token);
        b.ReceiveProgress -= LockFolder;
        Console.WriteLine($"Lock test {caseName} held {locked!=null}, result {receipt.SavedAs} in {watchLock.ElapsedMilliseconds}ms");
        locked?.Dispose();
        Check(locked!=null && watchLock.ElapsedMilliseconds>=800 && (keepLock ? receipt.SavedAs.Contains(".nearline-") : receipt.SavedAs == caseName) &&
            await HashAsync(Path.Combine(receiveB,receipt.SavedAs,"data.bin"))==await HashAsync(payload), $"Windows {caseName} folder lock saved with intact content in {watchLock.ElapsedMilliseconds} ms");
    }
    var v13Path=Environment.GetEnvironmentVariable("NEARLINE_TEST_V13_DLL");
    if(File.Exists(v13Path))
    {
        var loader = new System.Runtime.Loader.AssemblyLoadContext("v13", true);
        var legacyAssembly = loader.LoadFromAssemblyPath(v13Path);
        var v13Session=legacyAssembly.GetType("Nearline.Core.LanSession")!;
        var v13Plan=legacyAssembly.GetType("Nearline.Core.FolderPlan")!;
        int oldPort=GetPort();
        var oldRoot=Directory.CreateDirectory(Path.Combine(root,"older-device")).FullName;
        await using var prior=(IAsyncDisposable)Activator.CreateInstance(v13Session,"Old",oldRoot,certB,loopback,oldPort,false)!;
        var oldPeer = await a.ConnectAsync(loopback,oldPort);
        var v13Copy = await a.SendFolderAsync(oldPeer,plan,_=>{},deadline.Token);
        Check(await HashAsync(Path.Combine(oldRoot, v13Copy.SavedAs,"another.bin"))==await HashAsync(bFile),"1.4 folder to published 1.3 receiver");
        var oldTarget = Activator.CreateInstance(legacyAssembly.GetType("Nearline.Core.Peer")!,a.Fingerprint,"A",loopback,portA,0L);
        var priorPlan = v13Plan.GetMethod("Create")!.Invoke(null,[tree,deadline.Token]);
        await (Task)v13Session.GetMethod("SendFolderAsync")!.Invoke(prior,[oldTarget,priorPlan,(Action<long>)(_=>{}),deadline.Token])!;
        Check(await HashAsync(Path.Combine(receiveA, "Photos.2026","another.bin"))==await HashAsync(bFile),"published 1.3 folder to 1.4 receiver");
    }
    b.SetReceiveFolder(changedB);
    var changed = await a.SendAsync(peerB, empty, _ => { }, deadline.Token);
    Check(File.Exists(Path.Combine(changedB, changed.SavedAs)), "receive folder changes while Ready");

    try
    {
        await a.SendAsync(peerB with { Fingerprint = new string('A', 64) }, aFile, _ => { }, deadline.Token);
        throw new Exception("A mismatched TLS fingerprint was accepted.");
    }
    catch (AuthenticationException) { Console.WriteLine("PASS: destination TLS mismatch rejected"); }

    var arrival = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var failure = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    using var interrupt = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
    var abortedFile = Path.Combine(fromA, "interrupt.dat");
    await using (var sizing = File.Create(abortedFile)) sizing.SetLength(512L * 1024 * 1024);
    b.Receiving += _ => arrival.TrySetResult();
    b.ReceiveFinished += (_, saved, _) => { if (saved is null) failure.TrySetResult(); };
    var interrupted = a.SendAsync(peerB, abortedFile, _ => { }, interrupt.Token);
    await arrival.Task.WaitAsync(deadline.Token);
    interrupt.Cancel();
    try { await interrupted; }
    catch (OperationCanceledException) when (interrupt.IsCancellationRequested) { }
    await failure.Task.WaitAsync(deadline.Token);
    for (var attempt = 0; attempt < 20 && Directory.GetFiles(changedB, "*.part").Length > 0; attempt++) await Task.Delay(50);
    Check(!File.Exists(Path.Combine(changedB, "interrupt.dat")) && Directory.GetFiles(changedB, "*.part").Length == 0,
        "interrupted transfers clean up their partial files");
}

await using (var reopened = new LanSession("PC Alpha", receiveA, certA, loopback, portA, discovery: true))
{
    var otherId = DeviceIdentity.Fingerprint(certB);
    using var beacon = new UdpClient(AddressFamily.InterNetwork);
    var destination = new IPEndPoint(loopback, portA);
    await beacon.SendAsync(Packet(otherId, true), destination);
    await WaitForAsync(() => reopened.Peers().SingleOrDefault()?.Name == "Beacon PC");
    await beacon.SendAsync(Packet(otherId, false), destination);
    await WaitForAsync(() => reopened.Peers().Length == 0);
    Check(true, "UDP discovery, Ready removal and listener restart");
}

// The second session deliberately sends no UDP beacons. A single sighting should
// survive missed announcements when TCP still proves the same device identity.
var recoveryA = GetPort();
var recoveryB = GetPort();
while (recoveryB == recoveryA) recoveryB = GetPort();
await using (var discoverer = new LanSession("PC Alpha", receiveA, certA, loopback, recoveryA, discovery: true))
await using (var silentPeer = new LanSession("PC Bravo", receiveB, certB, loopback, recoveryB, discovery: false))
{
    using var beacon = new UdpClient(AddressFamily.InterNetwork);
    await beacon.SendAsync(Packet(silentPeer.Fingerprint, true, recoveryB), new IPEndPoint(loopback, recoveryA));
    await WaitForAsync(() => discoverer.Peers().SingleOrDefault()?.Name == "Beacon PC");
    silentPeer.SetDeviceName("Second laptop");
    await Task.Delay(TimeSpan.FromSeconds(12));
    var recovered = discoverer.Peers().SingleOrDefault();
    Check(recovered is { Name: "Second laptop" } && recovered.Fingerprint == silentPeer.Fingerprint,
        "a live peer stays visible without UDP and updates its display name over authenticated TCP");
}

static byte[] Packet(string fingerprint, bool ready, int port = 43871) => JsonSerializer.SerializeToUtf8Bytes(new
{
    App = "Nearline", Version = 1, Fingerprint = fingerprint, Device = "Beacon PC", Port = port, Ready = ready
});

[DllImport("kernel32.dll", CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint mode,uint flags,IntPtr template);

static async Task WaitForAsync(Func<bool> check)
{
    for (var attempt = 0; attempt < 50; attempt++)
    {
        if (check()) return;
        await Task.Delay(100);
    }
    throw new Exception("Expected discovery state was not observed.");
}

static async Task<string> HashAsync(string path)
{
    await using var file = File.OpenRead(path);
    return Convert.ToHexString(await SHA256.HashDataAsync(file));
}

static async Task MakeFileAsync(string path, int mib)
{
    var buffer = new byte[1024 * 1024];
    await using var file = File.Create(path);
    for (var index = 0; index < mib; index++)
    {
        RandomNumberGenerator.Fill(buffer);
        await file.WriteAsync(buffer);
    }
}

static int GetPort()
{
    var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    var port = ((IPEndPoint)listener.LocalEndpoint).Port;
    listener.Stop();
    return port;
}

static void Check(bool condition, string description)
{
    if (!condition) throw new Exception("FAIL: " + description);
    Console.WriteLine("PASS: " + description);
}
