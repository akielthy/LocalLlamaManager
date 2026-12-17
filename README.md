# Local Llama Manager

A Windows desktop app for an existing llama.cpp model router. It shows the server status and model catalog, starts and stops the server, opens Llama Chat, and copies the OpenAI-compatible API URL.

## Requirements

- Windows with the .NET 10 Desktop Runtime. Building requires the .NET 10 SDK.
- A llama.cpp build with model routing support, a `models.ini` router preset, and any model weights referenced by that preset.
- TCP port `17860` available for the router on IPv4 loopback.

The app uses `D:\LocalLLMs` as its default server directory. It expects the router preset at `models.ini` and the executable at `llama.cpp-b13024\llama-server.exe` inside that directory. Set `LOCAL_LLAMA_ROOT` to use another directory or `LOCAL_LLAMA_SERVER_EXE` to select a different executable. Use absolute paths for both overrides and make them available to the app's process. Configure them as user environment variables if using the Windows sign-in option.

## Build and run

Run these commands in PowerShell from the repository root.

```powershell
dotnet build -c Release
dotnet run -c Release
```

For a framework-dependent desktop build, publish the executable and its supporting files together.

```powershell
dotnet publish -c Release --no-self-contained -o .\publish
```

Open `publish\LocalLlamaManager.exe` or create a desktop shortcut to it. Keep the published files together and give the shortcut a stable target before turning on automatic startup.

## Use

- **Start server** launches the configured router in the background. The router loads at most one model at a time.
- **Stop server** stops the router and its model processes. Finish any active generation before stopping it.
- **Open chat** opens `http://127.0.0.1:17860`. **Copy API URL** copies the corresponding `/v1` endpoint.
- **Start server when I sign in to Windows** adds an entry for the current Windows user. It starts the router in the background at sign-in. Closing the manager window leaves the router running.

Model files, llama.cpp binaries, machine state, and build output are kept out of this repository.
