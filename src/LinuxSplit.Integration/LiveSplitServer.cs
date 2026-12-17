using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using LinuxSplit.Configuration;
using LinuxSplit.Layout;
using LinuxSplit.Timing;

namespace LinuxSplit.Integration;

/// <summary>A connected client, for the settings page.</summary>
public sealed record ClientInfo(string Endpoint, bool Local, ClientPermission Permission, DateTimeOffset Since, int Commands, int Refused, string LastCommand);

/// <summary>
/// LiveSplit Server compatible TCP server (LiveSplit's "Start TCP Server", default port 16834): one command per line,
/// answered with one line ("\r\n") for queries and nothing for actions, like LiveSplit.
/// <para>Security: off by default; localhost only unless LAN access was approved. Clients on this computer get the
/// configured local permission (LiveSplit tools cannot authenticate). LAN clients get read-only access at most until
/// they send <c>auth &lt;token&gt;</c> (a LinuXSplit extension); unauthenticated timer control is never offered on the
/// LAN. Refused commands get no reply (as unknown commands in LiveSplit) and are counted.</para>
/// All timer commands use <see cref="ITimerHost.Execute"/>, the engine's normal pipeline.
/// </summary>
public sealed class LiveSplitServer : IDisposable
{
    public const int MaxClients = 32, MaxLine = 4096, MaxAuthFailures = 5;
    private readonly ITimerHost _host;
    private readonly Func<LiveSplitServerSettings> _settings;
    private readonly Action<string>? _log;
    private readonly ConcurrentDictionary<int, Client> _clients = new();
    private readonly ConcurrentDictionary<IPAddress, (int Failures, DateTimeOffset Until)> _lockouts = new();
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private int _nextId;

    public LiveSplitServer(ITimerHost host, Func<LiveSplitServerSettings> settings, Action<string>? log = null)
    {
        _host = host;
        _settings = settings;
        _log = log;
    }

    public bool Running => _listener is not null;
    public string? Error { get; private set; }
    public int Port { get; private set; }
    public bool ListeningOnLan { get; private set; }
    public event Action? ClientsChanged;

    public IReadOnlyList<ClientInfo> Clients => [.. _clients.Values.Select(c => c.Info)];

    private sealed class Client(string endpoint, bool local, ClientPermission permission)
    {
        public readonly object Lock = new();
        public ClientPermission Permission = permission;
        public int Commands, Refused, AuthFailures;
        public string Last = "";
        public readonly DateTimeOffset Since = DateTimeOffset.Now;
        public TcpClient? Tcp;
        public ClientInfo Info { get { lock (Lock) return new(endpoint, local, Permission, Since, Commands, Refused, Last); } }
    }

    public void Start()
    {
        Stop();
        var s = _settings();
        try
        {
            var listener = new TcpListener(s.AllowLan ? IPAddress.IPv6Any : IPAddress.Loopback, s.Port);
            if (s.AllowLan) listener.Server.DualMode = true;
            listener.Start();
            _listener = listener;
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            ListeningOnLan = s.AllowLan;
            Error = null;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            _ = Task.Run(() => AcceptLoop(listener, token), token); // never on the UI thread's synchronisation context
            _log?.Invoke($"LiveSplit Server listening on {(s.AllowLan ? "all interfaces" : "localhost")}:{Port}");
        }
        catch (SocketException ex)
        {
            Error = ex.SocketErrorCode == SocketError.AddressAlreadyInUse
                ? $"Port {s.Port} is already in use (is LiveSplit or another tool running its server?)."
                : $"Cannot listen on port {s.Port}: {ex.Message}";
            _log?.Invoke("LiveSplit Server: " + Error);
        }
    }

    private async Task AcceptLoop(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient tcp;
            try { tcp = await listener.AcceptTcpClientAsync(ct); }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException) { return; }
            _ = Serve(tcp, ct);
        }
    }

    /// <summary>The permission a new connection gets before authenticating.</summary>
    public static ClientPermission InitialPermission(LiveSplitServerSettings s, bool local) =>
        local ? s.LocalPermission : (s.LanPermission == ClientPermission.Control ? ClientPermission.Read : s.LanPermission);

    private async Task Serve(TcpClient tcp, CancellationToken ct)
    {
        var remote = (IPEndPoint?)tcp.Client.RemoteEndPoint;
        var address = remote?.Address is { IsIPv4MappedToIPv6: true } m ? m.MapToIPv4() : remote?.Address;
        bool local = Access.IsLocal(address);
        var s = _settings();
        var permission = InitialPermission(s, local);
        bool lockedOut = address is not null && _lockouts.TryGetValue(address, out var lo) && lo.Until > DateTimeOffset.Now;
        if (_clients.Count >= MaxClients || (!local && !s.AllowLan) || (permission == ClientPermission.None && !local && lockedOut))
        {
            tcp.Dispose();
            return;
        }
        int id = Interlocked.Increment(ref _nextId);
        var client = new Client(remote?.ToString() ?? "?", local, permission) { Tcp = tcp };
        _clients[id] = client;
        ClientsChanged?.Invoke();
        try
        {
            tcp.NoDelay = true;
            var stream = tcp.GetStream();
            var line = new StringBuilder();
            var buffer = new byte[1024];
            var decoder = Encoding.UTF8.GetDecoder();
            var chars = new char[1024];
            while (!ct.IsCancellationRequested)
            {
                int n = await stream.ReadAsync(buffer, ct);
                if (n == 0) break;
                int c = decoder.GetChars(buffer, 0, n, chars, 0);
                for (int i = 0; i < c; i++)
                {
                    char ch = chars[i];
                    if (ch == '\n' || ch == '\r')
                    {
                        if (line.Length > 0)
                        {
                            string? reply = Handle(client, address, line.ToString());
                            line.Clear();
                            if (reply is not null) await stream.WriteAsync(Encoding.UTF8.GetBytes(reply + "\r\n"), ct);
                            if (client.AuthFailures >= MaxAuthFailures) return;
                        }
                        continue;
                    }
                    if (line.Length >= MaxLine) { _log?.Invoke($"LiveSplit Server: {client.Info.Endpoint} sent an over-long line; disconnected"); return; }
                    line.Append(ch);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException) { }
        finally
        {
            _clients.TryRemove(id, out _);
            tcp.Dispose();
            ClientsChanged?.Invoke();
        }
    }

    /// <summary>Handles one command line; returns the reply line, or null for no reply (actions, refused or unknown commands).</summary>
    internal string? Handle(object clientObj, IPAddress? address, string line)
    {
        var client = (Client)clientObj;
        string text = line.Trim();
        int space = text.IndexOf(' ');
        string command = (space < 0 ? text : text[..space]).ToLowerInvariant();
        string arg = space < 0 ? "" : text[(space + 1)..].Trim();
        lock (client.Lock) { client.Commands++; client.Last = command; }

        if (command == "auth")
        {
            if (Access.TokenMatches(arg, _settings().ControlToken))
            {
                lock (client.Lock) client.Permission = ClientPermission.Control;
                ClientsChanged?.Invoke();
                return "authenticated";
            }
            lock (client.Lock) client.AuthFailures++;
            if (address is not null && !Access.IsLocal(address))
            {
                var (failures, _) = _lockouts.GetValueOrDefault(address);
                _lockouts[address] = (failures + 1, failures + 1 >= 10 ? DateTimeOffset.Now.AddMinutes(1) : DateTimeOffset.MinValue);
            }
            _log?.Invoke($"LiveSplit Server: wrong token from {client.Info.Endpoint}");
            return "error: invalid token";
        }
        var need = Need(command);
        if (need is null) { _log?.Invoke($"LiveSplit Server: unsupported command '{command}' from {client.Info.Endpoint}"); return null; }
        if (!Access.Allows(client.Info.Permission, need.Value))
        {
            lock (client.Lock) client.Refused++;
            _log?.Invoke($"LiveSplit Server: '{command}' refused for {client.Info.Endpoint} ({client.Info.Permission})");
            return null;
        }
        try { return Run(command, arg); }
        catch (Exception ex) when (ex is FormatException or ArgumentException or OverflowException) { return null; } // malformed argument: ignored like LiveSplit
    }

    private static readonly HashSet<string> Queries =
    [
        "ping", "getdelta", "getlastsplittime", "getcomparisonsplittime", "getcurrentrealtime", "getcurrentgametime", "getcurrenttime", "getfinaltime",
        "getbestpossibletime", "getpredictedtime", "getsplitindex", "getcurrentsplitname", "getprevioussplitname", "getcurrenttimerphase",
        "getattemptcount", "getcompletedcount",
    ];

    private static readonly HashSet<string> Actions =
    [
        "starttimer", "startorsplit", "split", "unsplit", "skipsplit", "pause", "resume", "reset", "initgametime", "setgametime", "setloadingtimes",
        "pausegametime", "unpausegametime", "setcomparison", "switchto",
    ];

    /// <summary>The permission a command needs; null for commands LinuXSplit does not support.</summary>
    public static ClientPermission? Need(string command) =>
        Queries.Contains(command) ? ClientPermission.Read : Actions.Contains(command) ? ClientPermission.Control : null;

    private static string F(double? ms) => ms is { } v ? TimeFormat.Timer(v, 2) : "-";
    private static string D(double? ms) => ms is { } v ? (v < 0 ? "−" : "+") + TimeFormat.Timer(Math.Abs(v), 2) : "-";

    private static TimeSpan ParseTime(string text) =>
        TimeFormat.TryParse(text, out var t) ? t : TimeSpan.Parse(text, CultureInfo.InvariantCulture);

    private string? Run(string command, string arg)
    {
        var s = _host.State();
        double now = _host.NowMs;
        bool game = s.TimingMethod == nameof(TimingMethod.GameTime);
        int index = s.CurrentSplitIndex, count = s.Segments.Count;
        double? Comparison(int i, string name)
        {
            if (i < 0 || i >= count) return null;
            return name switch
            {
                "" or ComparisonNames.CurrentComparison => s.Segments[i].ComparisonMs,
                TimerEngine.PersonalBestComparison => s.Segments[i].PersonalBestMs,
                _ => s.ComparisonLookup?.Ms(name, i),
            };
        }
        switch (command)
        {
            case "ping": return "pong";
            case "getcurrenttimerphase": return s.Phase;
            case "getsplitindex": return index.ToString(CultureInfo.InvariantCulture);
            case "getattemptcount": return s.Run.AttemptCount.ToString(CultureInfo.InvariantCulture);
            case "getcompletedcount": return (s.Run.FinishedRuns + (s.Phase == "Ended" ? 1 : 0)).ToString(CultureInfo.InvariantCulture);
            case "getcurrentrealtime": return F(IntegrationModel.Times(s, now).Real);
            case "getcurrentgametime": return F(IntegrationModel.Times(s, now).Game);
            case "getcurrenttime": return F(IntegrationModel.Current(s, now));
            case "getcurrentsplitname": return index >= 0 && index < count ? Subsplits.DisplayName(s.Segments[index].Name) : "-";
            case "getprevioussplitname": return index > 0 && index - 1 < count ? Subsplits.DisplayName(s.Segments[index - 1].Name) : "-";
            case "getlastsplittime": return F(index > 0 ? IntegrationModel.Split(s, Math.Min(index, count) - 1) : null);
            case "getcomparisonsplittime": return F(Comparison(Math.Min(Math.Max(index, 0), count - 1), arg));
            case "getdelta":
            {
                if (arg.Length == 0 || arg == s.Comparison) return D(IntegrationModel.Delta(s, now));
                int last = s.Phase == "Ended" ? count - 1 : index - 1;
                for (int i = last; i >= 0; i--)
                    if (IntegrationModel.Split(s, i) is { } split && Comparison(i, arg) is { } cmp) return D(split - cmp);
                return "-";
            }
            case "getfinaltime":
                return s.Phase == "Ended" ? F(IntegrationModel.Split(s, count - 1)) : F(Comparison(count - 1, arg));
            case "getbestpossibletime":
            {
                // Time so far (the last split, or the live time if later) plus the best segments still to come.
                int from = s.Phase == "NotRunning" ? 0 : Math.Min(index, count);
                double so = s.Phase == "NotRunning" ? 0 : Math.Max(from > 0 ? IntegrationModel.Split(s, from - 1) ?? 0 : 0, 0);
                double rest = 0;
                for (int i = from; i < count; i++) { if (s.Segments[i].BestSegmentMs is not { } b) return "-"; rest += b; }
                return F(so + rest);
            }
            case "getpredictedtime":
            {
                double? final = Comparison(count - 1, arg);
                double? delta = arg.Length == 0 ? IntegrationModel.Delta(s, now) : null;
                return F(final + (delta ?? 0));
            }
        }
        // Actions: through the engine pipeline; no reply, like LiveSplit.
        switch (command)
        {
            case "starttimer": _host.Execute(TimerCommand.Start); break;
            case "startorsplit": _host.Execute(TimerCommand.SplitOrStart); break;
            case "split": _host.Execute(TimerCommand.Split); break;
            case "unsplit": _host.Execute(TimerCommand.UndoSplit); break;
            case "skipsplit": _host.Execute(TimerCommand.SkipSplit); break;
            case "pause": _host.Execute(TimerCommand.Pause); break;
            case "resume": _host.Execute(TimerCommand.Resume); break;
            case "reset": _host.Execute(TimerCommand.Reset); break;
            case "initgametime": _host.Execute(TimerCommand.InitializeGameTime); break;
            case "pausegametime": _host.Execute(TimerCommand.PauseGameTime); break;
            case "unpausegametime": _host.Execute(TimerCommand.ResumeGameTime); break;
            case "setgametime": _host.Execute(TimerCommand.SetGameTime, ParseTime(arg)); break;
            case "setloadingtimes":
            {
                // Game time = real time − loading times (LiveSplit): set it through SetGameTime.
                var real = IntegrationModel.Times(s, now).Real ?? 0;
                _host.Execute(TimerCommand.SetGameTime, TimeSpan.FromMilliseconds(Math.Max(0, real)) - ParseTime(arg));
                break;
            }
            case "switchto":
                var method = arg.ToLowerInvariant() switch { "realtime" => TimingMethod.RealTime, "gametime" => TimingMethod.GameTime, _ => throw new FormatException() };
                _host.Execute(TimerCommand.SetTimingMethod, method: method);
                break;
            case "setcomparison":
                _host.SelectComparison(arg); // unknown names are ignored
                break;
        }
        return null;
    }

    public void Stop()
    {
        _cts?.Cancel();
        try { _listener?.Stop(); } catch (SocketException) { }
        _listener = null;
        foreach (var c in _clients.Values) c.Tcp?.Dispose();
        _clients.Clear();
        ClientsChanged?.Invoke();
    }

    public void Dispose() => Stop();
}
