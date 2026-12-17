using System.Diagnostics;

namespace LocalLlamaManager;

internal sealed class ManagerWindow : Form
{
    private static readonly Color Canvas = Color.FromArgb(21, 25, 32);
    private static readonly Color Panel = Color.FromArgb(30, 36, 45);
    private static readonly Color TextColor = Color.FromArgb(239, 244, 249);
    private static readonly Color Muted = Color.FromArgb(172, 190, 207);
    private static readonly Color Accent = Color.FromArgb(124, 219, 188);
    private readonly LocalServer server;
    private readonly Label status;
    private readonly Label feedback;
    private readonly Button start;
    private readonly Button stop;
    private readonly Button chat;
    private readonly ListView models;
    private readonly CheckBox startup;
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 2000 };
    private ServerSnapshot? snapshot;
    private string? lastModelList;
    private bool refreshing;
    private bool busy;
    private bool readingStartup;

    internal ManagerWindow(LocalServer server)
    {
        this.server = server;
        Text = "Local Llama Manager";
        Icon = SystemIcons.Application;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(704, 478);
        MinimumSize = new Size(640, 470);
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = Canvas;
        ForeColor = TextColor;
        Font = new Font("Segoe UI", 10);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, Padding = new Padding(26, 19, 26, 15),
            ColumnCount = 1, RowCount = 7
        };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        foreach (var height in new[] { 48, 37, 55, 30 })
            layout.RowStyles.Add(new(SizeType.Absolute, height));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.Absolute, 41));
        layout.RowStyles.Add(new(SizeType.Absolute, 35));
        Controls.Add(layout);

        var title = MakeLabel("Local Llama Manager", TextColor);
        title.Font = new Font("Segoe UI Semibold", 23);
        layout.Controls.Add(title, 0, 0);

        status = MakeLabel("Checking server...", Muted);
        status.Font = new Font("Segoe UI Semibold", 11);
        layout.Controls.Add(status, 0, 1);

        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
        start = MakeButton("Start server");
        stop = MakeButton("Stop server");
        chat = MakeButton("Open chat", true);
        var copy = MakeButton("Copy API URL");
        foreach (var button in new[] { start, stop, chat, copy }) actions.Controls.Add(button);
        layout.Controls.Add(actions, 0, 2);

        var modelHeading = MakeLabel("Models", TextColor);
        modelHeading.Font = new Font("Segoe UI Semibold", 11);
        layout.Controls.Add(modelHeading, 0, 3);

        models = new ListView
        {
            Dock = DockStyle.Fill, View = View.Details, HeaderStyle = ColumnHeaderStyle.None,
            FullRowSelect = true, MultiSelect = false, BackColor = Panel, ForeColor = TextColor,
            BorderStyle = BorderStyle.FixedSingle, Margin = Padding.Empty
        };
        models.AccessibleName = "Models and loading status";
        models.Columns.Add("Model", 420);
        models.Columns.Add("Status", 125);
        models.Resize += (_, _) => ResizeColumns();
        layout.Controls.Add(models, 0, 4);

        startup = new CheckBox
        {
            Dock = DockStyle.Fill, Text = "Start server when I sign in to Windows",
            ForeColor = TextColor, Margin = new Padding(0, 6, 0, 0)
        };
        layout.Controls.Add(startup, 0, 5);
        feedback = MakeLabel(LocalServer.ChatUrl, Muted);
        layout.Controls.Add(feedback, 0, 6);

        start.Enabled = stop.Enabled = chat.Enabled = false;
        start.Click += async (_, _) => await RunAsync(() =>
        {
            var result = server.Start();
            feedback.Text = result.Started ? "Server launched in the background." : "The server is already open.";
            return Task.CompletedTask;
        });
        stop.Click += async (_, _) =>
        {
            if (snapshot?.ProcessId is int id)
                await RunAsync(async () =>
                {
                    await server.StopAsync(id);
                    feedback.Text = "Server stopped.";
                });
        };
        chat.Click += (_, _) => TryUi(() => Process.Start(new ProcessStartInfo(LocalServer.ChatUrl) { UseShellExecute = true }));
        copy.Click += (_, _) => TryUi(() =>
        {
            Clipboard.SetText(LocalServer.ApiUrl);
            feedback.Text = "Copied " + LocalServer.ApiUrl;
        });
        startup.CheckedChanged += (_, _) =>
        {
            if (readingStartup) return;
            TryUi(() =>
            {
                SignInStartup.SetEnabled(startup.Checked);
                feedback.Text = startup.Checked ? "Server will start the next time you sign in." : "Automatic startup is off.";
            });
            ReadStartup();
        };
        timer.Tick += async (_, _) => await RefreshAsync();
        Shown += async (_, _) =>
        {
            ResizeColumns();
            ReadStartup();
            timer.Start();
            await RefreshAsync();
        };
        FormClosed += (_, _) => timer.Dispose();
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (busy) return;
        busy = true;
        UpdateButtons();
        try { await action(); }
        catch (Exception ex) { feedback.Text = ex.Message; }
        finally
        {
            busy = false;
            UpdateButtons();
            await RefreshAsync();
        }
    }

    private async Task RefreshAsync()
    {
        if (refreshing || busy || IsDisposed) return;
        refreshing = true;
        try
        {
            var current = await server.ReadAsync();
            if (IsDisposed || busy) return;
            snapshot = current;
            (status.Text, status.ForeColor) = current.State switch
            {
                ServerState.Running => ("Running  |  127.0.0.1:17860", Accent),
                ServerState.Starting => ("Server is starting or busy...", Color.FromArgb(245, 204, 129)),
                ServerState.PortInUse => ("Port 17860 is occupied by another application", Color.FromArgb(247, 158, 158)),
                _ => ("Stopped", Muted)
            };
            UpdateModels(current.Models);
        }
        catch (Exception ex)
        {
            if (IsDisposed) return;
            snapshot = null;
            status.Text = "Could not check server status";
            status.ForeColor = Muted;
            feedback.Text = ex.Message;
        }
        finally
        {
            refreshing = false;
            if (!IsDisposed) UpdateButtons();
        }
    }

    private void UpdateModels(IReadOnlyList<ModelState> latest)
    {
        var fingerprint = string.Join("\n", latest.Select(m => m.Name + "\t" + m.Status));
        if (fingerprint == lastModelList) return;
        lastModelList = fingerprint;
        models.BeginUpdate();
        try
        {
            models.Items.Clear();
            if (latest.Count == 0) models.Items.Add(new ListViewItem("Models appear when the server is ready.") { ForeColor = Muted });
            foreach (var model in latest)
            {
                var row = new ListViewItem([model.Name, model.Status switch
                {
                    "loaded" => "Loaded",
                    "unloaded" => "Available",
                    "loading" => "Loading",
                    _ => model.Status
                }]);
                if (model.Status == "loaded") row.ForeColor = Accent;
                models.Items.Add(row);
            }
        }
        finally { models.EndUpdate(); }
    }

    private void ResizeColumns()
    {
        var statusWidth = Math.Max(105, models.ClientSize.Width / 5);
        models.Columns[0].Width = Math.Max(0, models.ClientSize.Width - statusWidth - SystemInformation.VerticalScrollBarWidth);
        models.Columns[1].Width = statusWidth;
    }

    private void UpdateButtons()
    {
        start.Enabled = !busy && snapshot?.State == ServerState.Stopped;
        stop.Enabled = !busy && snapshot?.ProcessId != null;
        chat.Enabled = !busy && snapshot?.State == ServerState.Running;
    }

    private void ReadStartup()
    {
        readingStartup = true;
        try { startup.Checked = SignInStartup.IsEnabled(); }
        catch (Exception ex) { startup.Enabled = false; feedback.Text = ex.Message; }
        finally { readingStartup = false; }
    }

    private void TryUi(Action action)
    {
        try { action(); }
        catch (Exception ex) { feedback.Text = ex.Message; }
    }

    private static Label MakeLabel(string text, Color color) => new()
    {
        Text = text, ForeColor = color, Dock = DockStyle.Fill, Margin = Padding.Empty,
        TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true
    };

    private static Button MakeButton(string text, bool primary = false)
    {
        var button = new Button
        {
            Text = text, Width = 133, Height = 38, FlatStyle = FlatStyle.Flat,
            BackColor = primary ? Accent : Panel, ForeColor = primary ? Canvas : TextColor,
            Margin = new Padding(0, 5, 9, 0), UseVisualStyleBackColor = false
        };
        button.FlatAppearance.BorderColor = primary ? Accent : Color.FromArgb(63, 76, 91);
        return button;
    }
}
