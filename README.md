# CS_QuickCut

A visual control panel for HLAE-based Counter-Strike 2 demo editing and rendering.

## Build

```text
dotnet build CS_QuickCut.csproj -c Release
```

Requires the .NET 8 Desktop Runtime on Windows.

## Runtime

The application connects to HLAE through the `\\.\pipe\hlve` control channel.
HLAE and a configured CS2 installation are required separately.
