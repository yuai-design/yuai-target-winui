# `yuai-target-winui`

Windows WinUI 3 (Windows App SDK / Fluent Design) target driver and port manifest (`winui.port.json`) for [Yuai](https://github.com/yuai-design/yuai), built on [`yuai-source-dotnet`](https://github.com/yuai-design/yuai-source-dotnet).

## Checking `.yuai` views against WinUI 3

```bash
yuai check ./src/Main.yuai --port-manifest ../yuai-target-winui/winui.port.json --targets winui
```

## Building on Windows (including UTM Windows VMs)

1. Build `yuai.dll` from `yuai` (`cargo build --release`).
2. Build with .NET 8 + Windows App SDK:
   ```powershell
   dotnet build src/Yuai.Target.WinUI/Yuai.Target.WinUI.csproj
   ```
See [Examples/MainWindow.cs](./Examples/MainWindow.cs) for wiring `YuaiHost` + `YuaiRootView`.
