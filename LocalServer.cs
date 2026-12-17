using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace LocalLlamaManager;

internal enum ServerState { Stopped, Starting, Running, PortInUse }

internal sealed record ModelState(string Name, string Status);

internal sealed record ServerSnapshot(ServerState State, int? ProcessId, IReadOnlyList<ModelState> Models);

internal sealed class LocalServer
{
    private const int Port = 17860;
    internal const string ChatUrl = "http://127.0.0.1:17860";
    internal const string ApiUrl = ChatUrl + "/v1";
    private static readonly string Root = GetConfiguredPath("LOCAL_LLAMA_ROOT", @"D:\LocalLLMs");
    private static readonly string Executable = GetConfiguredPath("LOCAL_LLAMA_SERVER_EXE",
        Path.Combine(Root, "llama.cpp-b13024", "llama-server.exe"));
    private static readonly string Runtime = Path.GetDirectoryName(Executable)!;
    private static readonly string Preset = Path.Combine(Root, "models.ini");
    private static readonly string ProcessFile = Path.Combine(Root, "manager-server.json");
    private static readonly HttpClient Http = new(new HttpClientHandler { UseProxy = false })
    {
        Timeout = TimeSpan.FromSeconds(3)
    };

    internal async Task<ServerSnapshot> ReadAsync()
    {
        var snapshot = Inspect();
        if (snapshot.State != ServerState.Running)
            return snapshot;

        try
        {
            using var response = await Http.GetAsync(ApiUrl + "/models");
            response.EnsureSuccessStatusCode();
            using var document = JsonDocument.Parse(await response.Content.ReadAsStreamAsync());
            var models = new List<ModelState>();
            foreach (var model in document.RootElement.GetProperty("data").EnumerateArray())
            {
                var name = model.GetProperty("id").GetString() ?? "";
                var status = model.TryGetProperty("status", out var details) &&
                             details.TryGetProperty("value", out var value)
                    ? value.GetString() ?? "Available"
                    : "Available";
                models.Add(new(name, status));
            }
            return snapshot with { Models = models.OrderBy(m => m.Name).ToArray() };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return snapshot with { State = ServerState.Starting };
        }
    }

    internal (bool Started, int? ProcessId) Start()
    {
        using var mutex = new Mutex(false, @"Local\LocalLlamaManager17860");
        try { if (!mutex.WaitOne(TimeSpan.FromSeconds(5))) throw new InvalidOperationException("Another manager operation is still in progress."); }
        catch (AbandonedMutexException) { }
        try
        {
            var snapshot = Inspect();
            if (snapshot.State == ServerState.PortInUse)
                throw new InvalidOperationException("Port 17860 is occupied by a different application.");
            if (snapshot.State != ServerState.Stopped)
                return (false, snapshot.ProcessId);

            if (!File.Exists(Executable))
                throw new FileNotFoundException("Set LOCAL_LLAMA_SERVER_EXE to the llama.cpp executable.", Executable);
            if (!File.Exists(Preset))
                throw new FileNotFoundException("The selected server directory requires a models.ini preset.", Preset);

            var start = new ProcessStartInfo(Executable)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Runtime
            };
            foreach (string arg in new[]
            {
                "--host", "127.0.0.1", "--port", Port.ToString(), "--cors-origins", "localhost",
                "--models-preset", Preset, "--models-max", "1", "--log-disable"
            })
                start.ArgumentList.Add(arg);
            start.Environment["LLAMA_CACHE"] = Path.Combine(Root, "llama-cache");
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Windows could not launch llama.cpp.");
            var identity = new ProcessIdentity(process.Id, process.StartTime.ToUniversalTime().Ticks);
            File.WriteAllText(ProcessFile, JsonSerializer.Serialize(identity));
            return (true, process.Id);
        }
        finally { mutex.ReleaseMutex(); }
    }

    internal async Task StopAsync(int expectedId)
    {
        var snapshot = Inspect();
        if (snapshot.ProcessId != expectedId || snapshot.State == ServerState.PortInUse)
            throw new InvalidOperationException("The server changed. Refresh its status and try again.");
        using var process = GetManagedProcess(expectedId) ?? throw new InvalidOperationException("The local server has already stopped.");
        process.Kill(entireProcessTree: true);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await process.WaitForExitAsync(timeout.Token);
    }

    private static ServerSnapshot Inspect()
    {
        int? listener = FindListener(Port);
        if (listener is int id)
        {
            using var process = id == 0 ? null : GetManagedProcess(id);
            return process == null
                ? new(ServerState.PortInUse, null, [])
                : new(ServerState.Running, id, []);
        }

        if (File.Exists(ProcessFile))
        {
            ProcessIdentity? identity = null;
            try { identity = JsonSerializer.Deserialize<ProcessIdentity>(File.ReadAllText(ProcessFile)); }
            catch (Exception ex) when (ex is IOException or JsonException) { }
            if (identity != null)
            {
                using var process = GetManagedProcess(identity.Id);
                if (process != null && process.StartTime.ToUniversalTime().Ticks == identity.StartTicks)
                    return new(ServerState.Starting, identity.Id, []);
            }
        }
        return new(ServerState.Stopped, null, []);
    }

    private static Process? GetManagedProcess(int id)
    {
        Process? process = null;
        try
        {
            process = Process.GetProcessById(id);
            if (string.Equals(process.MainModule?.FileName, Executable, StringComparison.OrdinalIgnoreCase))
                return process;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        process?.Dispose();
        return null;
    }

    private static int? FindListener(int port)
    {
        const uint BufferTooSmall = 122;
        const int IPv4 = 2;
        const int OwnerPidListener = 3;
        int size = 0;
        uint result = GetExtendedTcpTable(IntPtr.Zero, ref size, false, IPv4, OwnerPidListener, 0);
        while (result == BufferTooSmall)
        {
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                result = GetExtendedTcpTable(buffer, ref size, false, IPv4, OwnerPidListener, 0);
                if (result != 0) continue;
                int count = Marshal.ReadInt32(buffer);
                int? otherListener = null;
                for (int i = 0; i < count; i++)
                {
                    int row = sizeof(int) + i * 6 * sizeof(int);
                    var rawPort = (ushort)Marshal.ReadInt32(buffer, row + 2 * sizeof(int));
                    if (BinaryPrimitives.ReverseEndianness(rawPort) != port) continue;
                    int address = Marshal.ReadInt32(buffer, row + sizeof(int));
                    int pid = Marshal.ReadInt32(buffer, row + 5 * sizeof(int));
                    if (address == 0x0100007f) return pid;
                    otherListener = 0;
                }
                return otherListener;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        if (result != 0)
            throw new System.ComponentModel.Win32Exception((int)result);
        return null;
    }

    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order,
        int addressFamily, int tableClass, uint reserved);

    private static string GetConfiguredPath(string variable, string fallback)
    {
        var value = Environment.GetEnvironmentVariable(variable);
        return Path.GetFullPath(string.IsNullOrWhiteSpace(value) ? fallback : value);
    }

    private sealed record ProcessIdentity(int Id, long StartTicks);
}

internal static class SignInStartup
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "LocalLlamaManager";
    private static string Command => $"\"{Environment.ProcessPath}\" --start-server";

    internal static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return string.Equals(key?.GetValue(Name) as string, Command, StringComparison.OrdinalIgnoreCase);
    }

    internal static void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        var existing = key.GetValue(Name) as string;
        if (existing != null && !string.Equals(existing, Command, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("An existing startup entry with this name belongs to a different copy of the manager.");
        if (enabled)
            key.SetValue(Name, Command, RegistryValueKind.String);
        else
            key.DeleteValue(Name, false);
    }
}
