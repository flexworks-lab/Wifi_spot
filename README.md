# FlexHotspot

FlexHotspot is a Windows desktop app for creating and managing a local Wi-Fi hotspot.

## App

- A dark WPF desktop interface for network name, password, hotspot state, and connected-client information.
- A FlexHotspot icon embedded in the Windows executable and shown in the app window.
- Automatic GitHub Releases checks when the app opens, plus a manual **Check for updates** button.
- When a newer release is available, the app can download it, close, replace its executable, and restart.

The updater needs an internet connection to check GitHub Releases and download an update. The hotspot itself does not need an internet connection.

## Download

Download `FlexHotspot-win-x64.zip` from the [GitHub Releases page](https://github.com/flexworks-lab/Wifi_spot/releases), extract it to a folder you can write to, and run `FlexHotspot.exe`. Windows requests administrator permission because the app controls Windows networking.

## Compatibility note

FlexHotspot currently uses the Windows `netsh wlan hostednetwork` interface. Microsoft and Wi-Fi adapter vendors have deprecated or removed support for this legacy feature on many newer Windows 10/11 systems. The app checks the adapter's reported support before enabling **Start hotspot**. If unsupported, use **Open Windows hotspot settings** to access the Windows-managed Mobile Hotspot feature.

The hosted-network feature creates a local Wi-Fi network; this app does not enable Internet Connection Sharing. Local communication does not require internet, but whether a device can join without an upstream connection depends on Windows, the Wi-Fi driver, and the adapter.

## Build

Requires the .NET 8 SDK and Windows PowerShell.

```powershell
dotnet publish FlexHotspot/FlexHotspot.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

The project generates the icon from `FlexHotspot/Assets/FlexHotspot.ico.b64` before building. The executable is written to `publish/FlexHotspot.exe`.

## Releases and updates

Push a version tag such as `v1.1.0` to trigger the Windows release workflow. The workflow builds a version-matched executable, packages it as `FlexHotspot-win-x64.zip`, and publishes the GitHub Release. The in-app updater uses that latest stable release.

## License

MIT
