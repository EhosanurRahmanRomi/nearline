# Local, adapter-wide counters only. Pipe to Export-Csv to keep a trace.
[CmdletBinding()]
param(
    [string]$Adapter = 'Wi-Fi',
    [ValidateRange(1,3600)][int]$Seconds = 30
)
$ErrorActionPreference = 'Stop'
function Get-NearlineAdapter {
    $nic = [Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces() |
        Where-Object { $_.Name -eq $Adapter -and $_.OperationalStatus -eq 'Up' } |
        Select-Object -First 1
    if (!$nic) { throw "No connected adapter named '$Adapter'. Pass its Windows name with -Adapter." }
    $nic
}
$network = [Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties()
$prev = (Get-NearlineAdapter).GetIPStatistics()
$timer = [Diagnostics.Stopwatch]::StartNew()
$last = 0.0
while ($timer.Elapsed.TotalSeconds -lt $Seconds) {
    Start-Sleep -Milliseconds 1000
    $nic = Get-NearlineAdapter
    $sample = $nic.GetIPStatistics()
    $now = $timer.Elapsed.TotalSeconds
    $connections = @($network.GetActiveTcpConnections() | Where-Object {
        ($_.RemoteEndPoint.Port -eq 43871 -or $_.LocalEndPoint.Port -eq 43871) -and
        $_.State -eq 'Established' -and ![Net.IPAddress]::IsLoopback($_.RemoteEndPoint.Address)
    })
    [pscustomobject]@{
        Seconds = [math]::Round($now, 2)
        TxMBps = [math]::Round(($sample.BytesSent - $prev.BytesSent) / ($now - $last) / 1e6, 2)
        RxMBps = [math]::Round(($sample.BytesReceived - $prev.BytesReceived) / ($now - $last) / 1e6, 2)
        LinkMbps = [math]::Round($nic.Speed / 1e6, 1)
        SystemConnections43871 = $connections.Count
    }
    $prev = $sample
    $last = $now
}
