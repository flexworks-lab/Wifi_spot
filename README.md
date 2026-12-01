# FlexHotspot

A Windows desktop control panel for creating a local Wi-Fi hotspot.

## Features
- Configure a Wi-Fi network name (SSID) and password.
- Start and stop Windows' legacy hosted-network feature.
- Show hotspot status and client MAC addresses when Windows reports them.
- Open Windows 10/11 Mobile Hotspot settings as a compatibility fallback.

## Compatibility note
FlexHotspot currently uses the Windows \`netsh wlan hostednetwork\` interface. Microsoft and Wi-Fi adapter vendors have deprecated or removed support for this legacy feature on many newer Windows 10/11 systems. The app checks the adapter's reported support before enabling Start. If unsupported, use **Open Windows hotspot settings** to access the Windows-managed Mobile Hotspot feature.

The hosted-network feature creates a local Wi-Fi network; this app does not enable Internet Connection Sharing. Local communication does not require internet, but whether a device can join without an upstream connection depends on Windows, the Wi-Fi driver, and the adapter.

Run as administrator. Use a strong password and only share it with people you trust.

## Build
Requires the .NET 8 SDK and Windows.

\`\`\`powershell
dotnet publish FlexHotspot/FlexHotspot.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
\`\`\`

The executable is written to \`publish/FlexHotspot.exe\`.

## License
MIT