# FlexHotspot

FlexHotspot is a Windows desktop network helper for watching the connection your PC already uses. It also retains a legacy local Wi-Fi hotspot page.

## Connection health

- Shows the current Wi-Fi network or wired adapter, Wi-Fi signal percentage, radio link rates, channel, and local IPv4 address.
- Checks internet reachability and approximate latency.
- Displays live download and upload traffic rates for the selected adapter.
- Refreshes connection health automatically while the app is open.
- Optional recovery asks Windows to reconnect to the last Wi-Fi profile FlexHotspot observed if that Wi-Fi connection drops.
- Copies a connection diagnostics report to the clipboard.

FlexHotspot does not amplify radio power, change your router, guarantee a strong signal, or make an internet connection faster than the router and service allow. It does not automatically jump between networks. Windows normally handles Wi-Fi roaming and reconnection; the optional helper only asks Windows to reconnect to the last observed saved profile. Keep the app open for monitoring and recovery.

A strong Wi-Fi signal is not the same as a fast internet connection. Distance, walls, interference, router load, and your internet provider can still affect performance.

## Local Wi-Fi hotspot

The separate hotspot page uses the legacy Windows `netsh wlan hostednetwork` interface. Many modern Wi-Fi adapters do not support this older feature. If the app reports that Hosted Network is unsupported, use Windows **Settings → Network & Internet → Mobile hotspot** instead.

The app does not enable Internet Connection Sharing for the legacy hosted-network feature. Local communication does not necessarily require internet, but client behavior depends on Windows and the Wi-Fi driver.

## App and updates

- Dark WPF desktop interface with an embedded Windows icon.
- Checks GitHub Releases when it opens and has a manual update button.
- When a newer release is available, it can download the ZIP, replace the executable, and restart.

The updater needs internet access to check GitHub Releases and download an update.

## Download

Download `FlexHotspot-win-x64.zip` from the [GitHub Releases page](https://github.com/flexworks-lab/Wifi_spot/releases), extract it to a folder you can write to, and run `FlexHotspot.exe`. Windows requests administrator permission because the legacy hotspot controls the Windows network service.

## Build

Requires the .NET 8 SDK and Windows PowerShell.

```powershell
dotnet publish FlexHotspot/FlexHotspot.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

The project generates the Windows icon from `FlexHotspot/Assets/FlexHotspot.ico.b64` before building.

Push a version tag such as `v1.2.0` to trigger a versioned GitHub Release. Pushes to `main` also create an Actions build artifact.

## License

MIT
