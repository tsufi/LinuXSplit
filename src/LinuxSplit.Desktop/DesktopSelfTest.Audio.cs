using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using LinuxSplit.Configuration;
using LinuxSplit.Layout;

namespace LinuxSplit.Desktop;

/// <summary>
/// Stage F.4: Sound Effects output devices and playback safety. Device lists are parsed from recorded pactl/aplay
/// output (no real audio setup is read or changed); players are fake scripts that record their arguments (no audio).
/// Uses its own configuration folder only.
/// </summary>
public static partial class DesktopSelfTest
{
    private const string PactlJson = """
        [{"index":45,"state":"SUSPENDED","name":"game_sink","description":"Game Audio","driver":"PipeWire"},
         {"index":85,"state":"RUNNING","name":"alsa_output.usb-headset.analog-stereo","description":"USB Headset Analog Stereo","driver":"PipeWire"},
         {"index":90,"name":"no_description","description":""}]
        """;
    private const string PactlShort = "45\tgame_sink\tPipeWire\ts32le 2ch 48000Hz\tSUSPENDED\n85\talsa_output.usb-headset.analog-stereo\tPipeWire\ts32le 2ch 48000Hz\tRUNNING\n";
    private const string AplayL = "null\n    Discard all samples (playback) or generate zero samples (capture)\ndefault\n    Default ALSA Output (currently PipeWire Media Server)\nhw:CARD=GC7,DEV=0\n    Sound Blaster GC7, USB Audio\n    Direct hardware device without any conversions\nplughw:CARD=PCH,DEV=0\n    HDA Intel PCH, ALC1220 Analog\n";

    private static void AudioOutputs(string root, Action<bool, string> check)
    {
        // ---- Parsing (recorded outputs).
        var json = AudioDevices.ParsePactlJson(PactlJson);
        check(json.Select(d => d.Id).SequenceEqual(["game_sink", "alsa_output.usb-headset.analog-stereo", "no_description"]) && json[0].Label == "Game Audio" && json[2].Label == "no_description",
            $"pactl JSON sinks are listed with their descriptions ({string.Join(", ", json)})");
        check(AudioDevices.ParsePactlJson("not json").Count == 0 && AudioDevices.ParsePactlJson("{\"a\":1}").Count == 0 && AudioDevices.ParsePactlJson(null).Count == 0, "malformed pactl output lists nothing (no crash)");
        check(AudioDevices.ParsePactlShort(PactlShort).Select(d => d.Id).SequenceEqual(["game_sink", "alsa_output.usb-headset.analog-stereo"]), "older pactl (short list) is understood");
        var alsa = AudioDevices.ParseAplay(AplayL);
        check(alsa.Select(d => d.Id).SequenceEqual(["hw:CARD=GC7,DEV=0", "plughw:CARD=PCH,DEV=0"]) && alsa[0].Label.StartsWith("Sound Blaster GC7, USB Audio", StringComparison.Ordinal),
            $"aplay -L devices are listed without null and default ({string.Join(", ", alsa)})");
        var calls = new List<string>();
        string? Runner(string program, IReadOnlyList<string> args)
        {
            lock (calls) calls.Add(program + " " + string.Join(' ', args));
            return program == "aplay" ? AplayL : args.Contains("json") ? null : PactlShort; // pactl without JSON support
        }
        check(AudioDevices.List("paplay", Runner).Count == 2 && calls.Contains("pactl list short sinks"), "without pactl JSON support the short list is used");
        check(AudioDevices.List(null, Runner).Count == 0, "no player: no devices");

        // ---- Players: the chosen device is passed in each player's own way; a missing device falls back to the default.
        string dir = Path.Combine(root, "audio");
        foreach (var (name, expect) in new[] { ("pw-play", "--target=game_sink"), ("paplay", "--device=game_sink"), ("aplay", "-D game_sink") })
        {
            string playerDir = Path.Combine(dir, name);
            Directory.CreateDirectory(playerDir);
            string argsFile = Path.Combine(playerDir, "args.txt"), player = Path.Combine(playerDir, name), wav = Path.Combine(playerDir, "a.wav");
            WriteScript(player, $"#!/bin/sh\necho \"$@\" >> '{argsFile}'\n");
            File.WriteAllBytes(wav, [0]);
            var log = new List<string>();
            string? Sinks(string program, IReadOnlyList<string> args) => program == "aplay" ? "game_sink\n    Game\n" : PactlJson;
            using var output = new ProcessSoundOutput(m => { lock (log) log.Add(m); }, player, Sinks);
            string[] Lines() => File.Exists(argsFile) ? File.ReadAllLines(argsFile) : [];
            bool WaitLines(int n) { for (int i = 0; i < 300 && Lines().Length < n; i++) Thread.Sleep(10); return Lines().Length >= n; }

            output.Play(wav, 0.5);
            check(WaitLines(1) && !Lines()[0].Contains("target") && !Lines()[0].Contains("device") && !Lines()[0].Contains("-D"), $"{name}: System default passes no device ({Lines().FirstOrDefault()})");
            output.Device = "game_sink";
            output.Play(wav, 0.5);
            check(WaitLines(2) && Lines()[1].Contains(expect, StringComparison.Ordinal) && Lines()[1].EndsWith("-- " + wav, StringComparison.Ordinal), $"{name}: the chosen device is used ({Lines().ElementAtOrDefault(1)})");
            output.Device = "unplugged_sink";
            output.Play(wav, 0.5);
            WaitLines(3); // a new sound stops the previous player: let it record its arguments first
            output.Play(wav, 0.5);
            check(WaitLines(4) && !Lines()[2].Contains("unplugged") && !Lines()[3].Contains("unplugged"), $"{name}: a device that is not connected falls back to the system default ({Lines().ElementAtOrDefault(2)})");
            check(log.Count(m => m.Contains("not connected")) == 1, $"{name}: the fallback is logged once ({string.Join(" / ", log)})");
            check(output.SupportsVolume == (name != "aplay"), $"{name}: volume support is reported honestly ({output.SupportsVolume})");
            if (name == "paplay")
                check(Lines()[0].Contains("--volume=32768"), $"paplay gets the volume ({Lines()[0]})");

            // Safety: the player removed after start-up: no sound, no exception, a log line.
            File.Delete(player);
            bool threw = false;
            try { output.Play(wav, 1); } catch (Exception) { threw = true; }
            check(!threw && log.Any(m => m.Contains("could not start")), $"{name}: a removed player does not crash playback ({string.Join(" / ", log)})");
        }

        // ---- The setting: remembered per computer, applied at start, not part of layouts.
        string configRoot = Path.Combine(dir, "config");
        using (var app = new AppController(new ConfigStore(configRoot)))
        {
            check(app.Settings.Sound.OutputDevice == "" && (app.Sounds.Output as ProcessSoundOutput)?.Device is null or "", "new configurations use the system default output");
            app.SetSoundDevice(new AudioDevice("game_sink", "Game Audio"));
            check((app.Sounds.Output as ProcessSoundOutput)?.Device is null or "game_sink", "choosing a device applies it at once");
        }
        var saved = new ConfigStore(configRoot).LoadSettings().Sound;
        check(saved is { OutputDevice: "game_sink", OutputDeviceLabel: "Game Audio" }, $"the output device is saved ({saved.OutputDevice})");
        using (var app = new AppController(new ConfigStore(configRoot)))
        {
            check(app.Sounds.Output is not ProcessSoundOutput p || p.Device == "game_sink", "the saved output device is used after a restart");
            check(!LslFile.Export(app.Layout).Xml.Contains("game_sink", StringComparison.Ordinal), "the device is not written into layouts");

            // ---- Editor: the device list, a remembered device that is not connected, the aplay volume note.
            string aplayDir = Path.Combine(dir, "editor");
            Directory.CreateDirectory(aplayDir);
            string aplay = Path.Combine(aplayDir, "aplay");
            WriteScript(aplay, "#!/bin/sh\nexit 0\n");
            var fake = new ProcessSoundOutput(app.AddLog, aplay, (_, _) => AplayL) { Device = app.Settings.Sound.OutputDevice };
            app.Sounds.SetOutput(fake);
            var editor = new LayoutEditorWindow(app);
            editor.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                editor.ComponentList.SelectedIndex = editor.Working.Components.Count - 1;
                editor.AddComponent("sound");
                Dispatcher.UIThread.RunJobs();
                var box = editor.SoundDeviceBox;
                var items = (box?.ItemsSource as IEnumerable<string>)?.ToList() ?? [];
                check(box is not null && items.Count == 4 && items[0] == "System default" && items[3] == "Game Audio (not connected)" && box.SelectedIndex == 3,
                    $"the editor lists System default, the outputs and the remembered device as not connected ({string.Join(" | ", items)}; selected {box?.SelectedIndex})");
                check(editor.PropertiesPanel.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Tag as string == "volume-unsupported"), "with aplay the editor says the volume is not supported");
                box!.SelectedIndex = 1;
                Dispatcher.UIThread.RunJobs();
                check(app.Settings.Sound.OutputDevice == "hw:CARD=GC7,DEV=0" && fake.Device == "hw:CARD=GC7,DEV=0", $"choosing an output in the editor saves and applies it ({app.Settings.Sound.OutputDevice})");
                check(!editor.Working.Components.OfType<SoundComponent>().Any() || editor.Working.Components.OfType<SoundComponent>().All(s => s.OutputDevice == 0), "the device choice does not change the layout");
                box.SelectedIndex = 0;
                Dispatcher.UIThread.RunJobs();
                check(app.Settings.Sound.OutputDevice == "" && fake.Device == "", "System default can be chosen again");
            }
            finally { editor.Close(); }
        }
    }

    /// <summary>
    /// Writes a fake command-line program (a shell script) for a test and makes it executable. The tests that use
    /// these run on Linux; on Windows there is no executable bit and the scripts could not run anyway.
    /// </summary>
    private static void WriteScript(string path, string script)
    {
        File.WriteAllText(path, script);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
}
