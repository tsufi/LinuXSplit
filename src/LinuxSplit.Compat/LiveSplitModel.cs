// LiveSplit API surface used by ASL scripts: timer state, run, layout, log, dialogs and ASL settings.
// Names and signatures follow LiveSplit (MIT, see THIRD_PARTY_NOTICES.md); only what scripts use is provided.
// The timer engine does not exist yet (Phase 2): LiveSplitState is a state holder and timer commands go through
// ITimerControl, which the host provides.
using LinuxSplit.Compat;
using LiveSplit.Model.Input;
using LiveSplit.UI;

namespace LiveSplit.Model.Input
{
    public delegate void EventHandlerT<T>(object sender, T value);
}

namespace LiveSplit.Model
{
    public enum TimerPhase { NotRunning = 0, Running = 1, Ended = 2, Paused = 3 }

    public enum TimingMethod { RealTime = 0, GameTime = 1 }

    public struct Time
    {
        public static readonly Time Zero = new(TimeSpan.Zero, TimeSpan.Zero);

        public TimeSpan? RealTime { get; set; }
        public TimeSpan? GameTime { get; set; }

        public Time(TimeSpan? realTime = null, TimeSpan? gameTime = null) : this()
        {
            RealTime = realTime;
            GameTime = gameTime;
        }

        public Time(TimingMethod method, TimeSpan? time) : this()
        {
            this[method] = time;
        }

        public Time(Time time) : this(time.RealTime, time.GameTime) { }

        public TimeSpan? this[TimingMethod method]
        {
            readonly get => method == TimingMethod.RealTime ? RealTime : GameTime;
            set
            {
                if (method == TimingMethod.RealTime) RealTime = value;
                else GameTime = value;
            }
        }

        public static Time operator +(Time a, Time b) => new(a.RealTime + b.RealTime, a.GameTime + b.GameTime);
        public static Time operator -(Time a, Time b) => new(a.RealTime - b.RealTime, a.GameTime - b.GameTime);
        public override readonly string ToString() => $"{RealTime} | {GameTime}";
    }

    public interface ISegment
    {
        string Name { get; set; }
        Time PersonalBestSplitTime { get; set; }
        Time BestSegmentTime { get; set; }
        Time SplitTime { get; set; }
        Dictionary<string, string> CustomVariableValues { get; }
    }

    public class Segment : ISegment
    {
        public Segment(string name) => Name = name;
        public string Name { get; set; }
        public Time PersonalBestSplitTime { get; set; }
        public Time BestSegmentTime { get; set; }
        public Time SplitTime { get; set; }
        public Dictionary<string, string> CustomVariableValues { get; } = [];
    }

    public interface IRun : IList<ISegment>
    {
        string GameName { get; set; }
        string CategoryName { get; set; }
        TimeSpan Offset { get; set; }
        int AttemptCount { get; set; }
    }

    public class Run : List<ISegment>, IRun
    {
        public string GameName { get; set; } = "";
        public string CategoryName { get; set; } = "";
        public TimeSpan Offset { get; set; }
        public int AttemptCount { get; set; }
    }

    /// <summary>Receives timer commands from scripts (TimerModel). Implemented by the timer engine.</summary>
    public interface ITimerControl
    {
        void Execute(string command, LiveSplitState state);
    }

    public class LiveSplitState
    {
        private bool _isGameTimePaused;

        public LiveSplitState(IRun run = null, ILayout layout = null)
        {
            Run = run ?? new Run();
            Layout = layout ?? new Layout();
        }

        public IRun Run { get; set; }
        public ILayout Layout { get; set; }
        public TimerPhase CurrentPhase { get; set; }
        public string CurrentComparison { get; set; } = "Personal Best";
        public TimingMethod CurrentTimingMethod { get; set; }
        public string CurrentHotkeyProfile { get; set; } = "Default";
        public int CurrentSplitIndex { get; set; } = -1;
        public ISegment CurrentSplit => CurrentSplitIndex >= 0 && CurrentSplitIndex < Run.Count ? Run[CurrentSplitIndex] : null;

        /// <summary>The current timer value; provided by the timer engine.</summary>
        public Time CurrentTime { get; set; }
        public TimeSpan LoadingTimes { get; set; }
        public TimeSpan? GameTimePauseTime { get; set; }
        public bool IsGameTimeInitialized { get; set; }

        public bool IsGameTimePaused
        {
            get => _isGameTimePaused;
            set
            {
                if (value && !_isGameTimePaused) GameTimePauseTime = CurrentTime.GameTime ?? CurrentTime.RealTime;
                _isGameTimePaused = value;
            }
        }

        /// <summary>Where TimerModel commands go. Null means "log and ignore" (no timer engine yet).</summary>
        public ITimerControl TimerControl { get; set; }

        public event EventHandler OnSplit;
        public event EventHandler OnUndoSplit;
        public event EventHandler OnSkipSplit;
        public event EventHandler OnStart;
        public event EventHandlerT<TimerPhase> OnReset;
        public event EventHandler OnPause;
        public event EventHandler OnUndoAllPauses;
        public event EventHandler OnResume;

        public void SetGameTime(TimeSpan? gameTime)
        {
            var time = CurrentTime;
            time.GameTime = gameTime;
            CurrentTime = time;
        }

        // Raised by the timer engine.
        public void RaiseStart() => OnStart?.Invoke(this, EventArgs.Empty);
        public void RaiseSplit() => OnSplit?.Invoke(this, EventArgs.Empty);
        public void RaiseReset(TimerPhase previous) => OnReset?.Invoke(this, previous);

        internal void Command(string command)
        {
            if (TimerControl is null) ScriptEnvironment.LogSink($"[Timer] {command} requested (no timer engine attached)");
            else TimerControl.Execute(command, this);
        }
    }

    public interface ITimerModel
    {
        LiveSplitState CurrentState { get; set; }
        void Start();
        void InitializeGameTime();
        void Split();
        void SkipSplit();
        void UndoSplit();
        void Reset();
        void Reset(bool updateSplits);
        void ResetAndSetAttemptAsPB();
        void Pause();
        void UndoAllPauses();
        void ScrollUp();
        void ScrollDown();
        void SwitchComparisonPrevious();
        void SwitchComparisonNext();
    }

    public class TimerModel : ITimerModel
    {
        public LiveSplitState CurrentState { get; set; }
        private void Do(string command) => (CurrentState ?? throw new InvalidOperationException("TimerModel has no CurrentState.")).Command(command);
        public void Start() => Do("start");
        public void InitializeGameTime() { if (CurrentState is not null) CurrentState.IsGameTimeInitialized = true; }
        public void Split() => Do("split");
        public void SkipSplit() => Do("skip-split");
        public void UndoSplit() => Do("undo-split");
        public void Reset() => Do("reset");
        public void Reset(bool updateSplits) => Do(updateSplits ? "reset" : "reset-discard");
        public void ResetAndSetAttemptAsPB() => Do("reset-set-pb");
        public void Pause() => Do("pause");
        public void UndoAllPauses() => Do("undo-all-pauses");
        public void ScrollUp() { }
        public void ScrollDown() { }
        public void SwitchComparisonPrevious() => Do("comparison-previous");
        public void SwitchComparisonNext() => Do("comparison-next");
    }
}

namespace LiveSplit.UI
{
    using LiveSplit.UI.Components;

    public enum LayoutMode { Vertical, Horizontal }

    public interface ILayout
    {
        LayoutMode Mode { get; set; }
        IList<ILayoutComponent> LayoutComponents { get; set; }
        IEnumerable<IComponent> Components { get; }
    }

    public class Layout : ILayout
    {
        public LayoutMode Mode { get; set; }
        public IList<ILayoutComponent> LayoutComponents { get; set; } = new List<ILayoutComponent>();
        public IEnumerable<IComponent> Components => LayoutComponents.Select(c => c.Component);
    }
}

namespace LiveSplit.UI.Components
{
    using LiveSplit.Model;

    public interface IComponent
    {
        string ComponentName { get; }
    }

    public interface ILayoutComponent
    {
        IComponent Component { get; set; }
        string Path { get; set; }
    }

    public class LayoutComponent : ILayoutComponent
    {
        public LayoutComponent(string path, IComponent component)
        {
            Path = path;
            Component = component;
        }

        public IComponent Component { get; set; }
        public string Path { get; set; }
        public override string ToString() => Component?.ComponentName ?? Path;
    }

    public class TextComponentSettings
    {
        public string Text1 { get; set; } = "";
        public string Text2 { get; set; } = "";
    }

    /// <summary>Stand-in for LiveSplit.Text.dll, which scripts create to show values. Rendered by future layouts.</summary>
    public class TextComponent : IComponent
    {
        public string ComponentName => "Text";
        public TextComponentSettings Settings { get; set; } = new();
    }

    public class ComponentManager
    {
        public const string PATH_COMPONENTS = "Components\\";
        public static string BasePath { get; set; }

        /// <summary>Like LiveSplit: unknown component files give null. Only the text component is available.</summary>
        public static ILayoutComponent LoadLayoutComponent(string path, LiveSplitState state) =>
            string.Equals(System.IO.Path.GetFileName(path ?? ""), "LiveSplit.Text.dll", StringComparison.OrdinalIgnoreCase)
                ? new LayoutComponent(path, new TextComponent())
                : null;
    }
}

namespace LiveSplit.Options
{
    public static class Log
    {
        public static void Info(string message) => ScriptEnvironment.LogSink(message);
        public static void Warning(string message) => ScriptEnvironment.LogSink("Warning: " + message);
        public static void Error(string message) => ScriptEnvironment.LogSink("Error: " + message);
        public static void Error(Exception ex) => ScriptEnvironment.LogSink("Error: " + ex);
    }
}

namespace LiveSplit.ASL
{
    using LiveSplit.Options;

    public class ASLSetting
    {
        public ASLSetting(string id, bool default_value, string label, string parent)
        {
            Id = id;
            Value = default_value;
            DefaultValue = default_value;
            Label = label;
            Parent = parent;
        }

        public string Id { get; }
        public string Label { get; }
        public bool Value { get; set; }
        public bool DefaultValue { get; }
        public string Parent { get; }
        public string ToolTip { get; set; }
        public override string ToString() => Label;
    }

    /// <summary>Same rules as LiveSplit's ASLSettings.</summary>
    public class ASLSettings
    {
        public ASLSettings()
        {
            Builder = new ASLSettingsBuilder(this);
            Reader = new ASLSettingsReader(this);
        }

        public Dictionary<string, ASLSetting> Settings { get; set; } = [];
        public List<ASLSetting> OrderedSettings { get; } = [];
        public Dictionary<string, ASLSetting> BasicSettings { get; } = [];
        public ASLSettingsBuilder Builder;
        public ASLSettingsReader Reader;

        public void AddSetting(string name, bool default_value, string description, string parent)
        {
            description ??= name;
            if (parent != null && !Settings.ContainsKey(parent))
                throw new ArgumentException($"Parent for setting '{name}' is not a setting: {parent}");
            if (Settings.ContainsKey(name))
                throw new ArgumentException($"Setting '{name}' was already added");
            var setting = new ASLSetting(name, default_value, description, parent);
            Settings.Add(name, setting);
            OrderedSettings.Add(setting);
        }

        public bool GetSettingValue(string name)
        {
            if (Settings.TryGetValue(name, out var setting))
            {
                for (; setting.Value; setting = Settings[setting.Parent])
                    if (setting.Parent == null) return true;
                return false;
            }
            Log.Info("[ASL] Custom Setting Key doesn't exist: " + name);
            return false;
        }

        public void AddBasicSetting(string name) => BasicSettings.Add(name, new ASLSetting(name, true, "", null));
        public bool GetBasicSettingValue(string name) => BasicSettings.TryGetValue(name, out var s) && s.Value;
        public bool IsBasicSettingPresent(string name) => BasicSettings.ContainsKey(name);
    }

    public class ASLSettingsBuilder
    {
        private readonly ASLSettings _s;
        public ASLSettingsBuilder(ASLSettings s) => _s = s;
        public string CurrentDefaultParent { get; set; }

        public void Add(string id, bool default_value = true, string description = null, string parent = null) =>
            _s.AddSetting(id, default_value, description, parent ?? CurrentDefaultParent);

        public void SetToolTip(string id, string text)
        {
            if (!_s.Settings.ContainsKey(id)) throw new ArgumentException($"Can't set tooltip, '{id}' is not a setting");
            _s.Settings[id].ToolTip = text;
        }
    }

    public class ASLSettingsReader
    {
        private readonly ASLSettings _s;
        public ASLSettingsReader(ASLSettings s) => _s = s;
        public dynamic this[string id] => _s.GetSettingValue(id);
        public bool ContainsKey(string key) => _s.Settings.ContainsKey(key);
        public bool StartEnabled => _s.GetBasicSettingValue("start");
        public bool ResetEnabled => _s.GetBasicSettingValue("reset");
        public bool SplitEnabled => _s.GetBasicSettingValue("split");
    }
}

namespace System.Windows.Forms
{
    public enum DialogResult { None = 0, OK = 1, Cancel = 2, Abort = 3, Retry = 4, Ignore = 5, Yes = 6, No = 7, TryAgain = 10, Continue = 11 }
    public enum MessageBoxButtons { OK = 0, OKCancel = 1, AbortRetryIgnore = 2, YesNoCancel = 3, YesNo = 4, RetryCancel = 5, CancelTryContinue = 6 }
    public enum MessageBoxIcon { None = 0, Hand = 16, Stop = 16, Error = 16, Question = 32, Exclamation = 48, Warning = 48, Asterisk = 64, Information = 64 }
    public enum MessageBoxDefaultButton { Button1 = 0, Button2 = 256, Button3 = 512, Button4 = 768 }

    /// <summary>No GUI: dialogs go to <see cref="ScriptEnvironment.MessageBoxHandler"/>.</summary>
    public static class MessageBox
    {
        public static DialogResult Show(string text) => Show(text, "");
        public static DialogResult Show(string text, string caption) => Show(text, caption, MessageBoxButtons.OK);
        public static DialogResult Show(string text, string caption, MessageBoxButtons buttons) =>
            Show(text, caption, buttons, MessageBoxIcon.None);
        public static DialogResult Show(string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon) =>
            ScriptEnvironment.MessageBoxHandler(text ?? "", caption ?? "", buttons, icon);
        public static DialogResult Show(string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon,
            MessageBoxDefaultButton defaultButton) => Show(text, caption, buttons, icon);
    }
}
