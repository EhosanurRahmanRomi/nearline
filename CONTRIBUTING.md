# Contributing to Nearline

Nearline's own code and documentation are available under the [MIT license](LICENSE). You can build a personal copy, publish a fork or propose an update here. Keep the copyright and license notice with copies. The [bundled dependencies](installer/Licenses/Components.txt) retain their own terms.

## Get the source

Fork the repository on GitHub if you want to submit a pull request. Substitute your GitHub account in the clone URL for a fork. You can also [download a source ZIP](https://github.com/EhosanurRahmanRomi/nearline/archive/refs/heads/main.zip) to work without Git.

```powershell
git clone https://github.com/EhosanurRahmanRomi/nearline.git
cd nearline
git switch -c improve-transfer
```

Start with the [source map and protocol notes](docs/ARCHITECTURE.md). The Windows and Android clients build independently. You can develop both without any project credentials.

## Windows

Use Windows x64 with the .NET 10 SDK and PowerShell. The first build restores dependencies from NuGet. Open [Nearline.slnx](Nearline.slnx) in an IDE or work from the repository root.

```powershell
.\build.ps1 -Test
dotnet run --project Nearline.Desktop -c Release --no-build
```

The desktop app allows one running instance per user. Save any session text and finish transfers before closing an installed copy. A development build uses the same local account settings as the installed Windows app.

| Command | What it checks or produces |
| --- | --- |
| `.\build.ps1` | Builds the desktop app, core, tests and tools. |
| `.\build.ps1 -Test` | Runs local file, folder, text, discovery, pairing and drive tests plus a simulated delay comparison. |
| `.\build.ps1 -ExplorerTests` | With Dokan already installed, mounts and unmounts a temporary read-only test drive and checks WPF navigation. Requires a free drive letter. |
| `.\build.ps1 -Screenshots` | Renders seven WPF examples using fictional devices into `artifacts/screenshots`. Review them before copying to `docs/screenshots`. |
| `.\build.ps1 -Installer` | With Inno Setup 7, builds a self-contained Windows x64 setup and SHA-256 file in a new `artifacts/windows-*` directory. |
| `dotnet run --project tools/HotspotCheck -c Release` | Builds a temporary Wi-Fi profile in memory and reports available hotspot capabilities without switching networks. |
| `dotnet run --project tools/DriveBench -c Release` | Compares sequential reads and groups of eight on loopback. Verifies the bytes in every run. |
| `.\tools\Watch-Transfer.ps1 -Adapter 'Wi-Fi' -Seconds 30` | Samples traffic for the whole adapter and counts system TCP connections involving port 43871. Other applications can affect the reading. |

The switches can be combined. The installer build accepts `-Iscc 'C:\path\to\ISCC.exe'` if the compiler is outside PATH. It [downloads and verifies the pinned Dokan MSI](installer/Get-Dokan.ps1) without running it. The app can browse a shared drive without the driver.

Tests write synthetic data and disposable identities under `work/`. Allow several GB for a full run. Run the driver tests sequentially. You can remove the generated test folders after the processes finish. Keep local identities and diagnostic files out of commits.

## Android

Use PowerShell 7 on Windows or Linux with JDK 17, Android SDK Platform 35 and Build Tools 35.0.0. Set `JAVA_HOME` to the JDK directory and `ANDROID_HOME` to the SDK directory. The [build script](android/build.ps1) also accepts explicit `-Jdk`, `-PlatformJar`, `-BuildTools` and `-Out` paths.

```powershell
./android/build.ps1
./android/build.ps1 -Development
```

The outputs are unsigned APKs in `artifacts/`. The ordinary package is `com.nearline.transfer`. Development builds use `com.nearline.transfer.dev` so a locally signed test copy can coexist with the official app. Both use the same network port. Keep only one copy Ready at a time.

### Sign a development copy

Create a personal test keystore **outside the repository**. Run the first two commands once with the JDK bin directory on PATH. Choose a private password when prompted. The script expects the same password for the store and the key.

```powershell
$key = Join-Path $HOME 'nearline-development.p12'
keytool -genkeypair -keystore $key -storetype PKCS12 -alias nearline -keyalg RSA -keysize 2048 -validity 3650 -dname 'CN=Nearline Local Development'
```

In a trusted checkout, sign and verify the development package. If you open a new terminal, set the key path again.

```powershell
$key = Join-Path $HOME 'nearline-development.p12'
try {
    $env:NEARLINE_APK_PASSWORD = Read-Host 'Development keystore password' -MaskInput
    ./android/build.ps1 -Development -KeyStore $key
} finally {
    $env:NEARLINE_APK_PASSWORD = $null
}
```

The signed test APK is `artifacts/Nearline-dev.apk`. Use the same key when updating your test copy. Keep signing keys and passwords private. The official APK has a separate signing identity. Android checks signatures when updating an installed package. See [Android app signing](https://developer.android.com/studio/publish/app-signing).

## Submit a change

1. Keep each change focused. Include a test for a bug fix. If the wire format changes, check both clients and explain how older releases behave.
2. Review `git diff` and stage only the intended source files. Exclude personal paths, network addresses, pairing codes, transfer logs, build outputs and private keys.
3. Push your branch to your fork and open a pull request against `main`. Describe the user-visible change, tests run and any physical hardware still needed. Include sample-data screenshots for UI changes.
4. The [checks workflow](.github/workflows/windows.yml) builds the Windows solution, runs local transfer and drive checks, and tests the Android packages with a temporary CI key. Physical Wi-Fi, Explorer mounting and phone installation each need separate verification.

## Prepare a release

- Set the Windows version in [the desktop project](Nearline.Desktop/Nearline.Desktop.csproj) and [Inno Setup](installer/Nearline.iss) together. If distributing a separate product, give it a distinct installer AppId, installation directory and application identity.
- For Android updates, increase `versionCode` and set `versionName` in [AndroidManifest.xml](android/AndroidManifest.xml). An independently distributed fork should use its own unique application ID and signing key.
- Run the relevant tests above. Confirm both directions over a trusted LAN and a real hotspot. Verify transfer contents, cancellation, drive disconnect, and upgrades on test devices. Record any gaps.
- From a clean checkout, build the installer and the intended Android variant. Preserve [LICENSE](LICENSE) and the [third-party notices](installer/Licenses). Compute SHA-256 hashes **after** signing or packaging.
- Tag the tested commit in the repository you maintain. Attach the reviewed binaries and checksums to a draft GitHub release. Verify the downloads, then update the README links. Keep historical release tags intact.
