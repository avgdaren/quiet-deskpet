using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WinForms = System.Windows.Forms;

namespace QuietDeskPet
{
    public class CharacterConfig
    {
        public string Id = "default";
        public string Name = "桌宠";
        public string Subtitle = "";
        public string Author = "";
        public string SourceNote = "";
        public double CanvasWidth = 1086;
        public double CanvasHeight = 1448;
        public int DefaultHeight = 192;
        public int PeekHeight = 112;
        public double SeatAnchorX = 660;
        public double SeatAnchorY = 1080;
        public string CompanionLabel = "小憩";
        public string ReadingLabel = "读书";
        public Dictionary<string, string> FrameLabels = null;
        public string BubbleBgHex = "#F8F6F2";
        public string BubbleBorderHex = "#D4C8BC";
        public string BubbleTextHex = "#3A322E";
        public string WakeLine = "嗯，我在。";
        public string[] QuietLines = new[] { "嗯，我在。", "慢慢来，不着急。" };
        public string ActionLabel = "";
        public string ActionUrl = "";
        public string SingAudioFile = "";
        public string SingAudioTitle = "";
        public Dictionary<string, string[]> ActivityLines = null;

        [ScriptIgnore]
        public string PackDir;
        [ScriptIgnore]
        public string SpriteDir;
        [ScriptIgnore]
        public bool IsEmbedded;
    }

    public class EmbeddedSpriteEntry
    {
        public string Name = "";
        public string Kind = "full";   // full | patch
        public string Res = "";
        public int X = 0;
        public int Y = 0;
        public int W = 0;
        public int H = 0;
    }

    public class EmbeddedManifest
    {
        public string Id = "";
        public int BaseWidth = 0;
        public int BaseHeight = 0;
        public bool HasAudio = false;
        public bool HasWings = false;
        public EmbeddedSpriteEntry[] Sprites = new EmbeddedSpriteEntry[0];
    }

    public class WingPartSpec
    {
        public string Id = "";
        public string File = "";
        public int X = 0;
        public int Y = 0;
        public int W = 0;
        public int H = 0;
        public double PivotX = 0;
        public double PivotY = 0;
        public int Side = -1;
        public double Phase = 0.0;
        public double Amp = 1.0;
        public string AnimMode = "shiver"; // shiver | spin3d | spin2d
        public double IdleSpeedDegPerSec = 0.0;
        public double BurstSpeedDegPerSec = 0.0;
    }

    public class WingRigConfig
    {
        public int CanvasWidth = 554;
        public int CanvasHeight = 640;
        public string CutoutFile = "wing_cutout.png";
        public string[] SkipFrames = new string[0];
        public WingPartSpec[] Wings = new WingPartSpec[0];
    }

    public class ActiveWingVisual
    {
        public WingPartSpec Spec;
        public RotateTransform Rotate;
        public ScaleTransform Scale;
        public double SpinPhaseDeg;
        public long LastTickMs;
    }

    public class PetUserState
    {
        public string ActiveCharacterId = "";
        public string TeaPartyPartnerId = "";
        public int SpriteHeight = 192;
        public string SeatMode = "taskbar-sit";   // taskbar-sit | above-taskbar
        public bool AutoBlink = true;
        public bool AutoIdleCompanionship = true;
        public bool WingAnimation = true;
        public bool ReducedMotion = false;
        public bool ShowClickBubble = true;
        public bool DragTilt = true;
        public bool UnveiledOpenEyes = false;
        public bool ActivityAware = true;
        public bool FullscreenAutoDim = true;
        public bool MusicEnabled = true;
        public bool MusicLoop = false;
        public double MusicVolume = 0.45;
        public double Opacity = 1.0;
        public bool HiddenToTray = false;
        public bool Topmost = true;
        public double Left = -9999;
        public double Top = -9999;
    }

    public class AlphaMask
    {
        public byte[] Alpha;
        public int Width;
        public int Height;
    }

    public class QueueItem
    {
        public string Name;
        public long EndMs;
    }

    public class StateSpec
    {
        public string Name;
        public string Label;
        public int HoldMs;
        public long IdleStartMs;
        public long IdleEndMs;
        public bool IsPeek;
    }

    /// <summary>
    /// Single-timeline state machine supporting 1 to 18 frames gracefully.
    /// Automatically skips optional frames that a character pack does not include.
    /// </summary>
    public class PetTimeline
    {
        public readonly Dictionary<string, StateSpec> Specs = new Dictionary<string, StateSpec>();
        public string Edge;            // null | "left" | "right"
        public string Pin;             // null | "companion" | "reading" | "doze"
        public bool Dragging;
        public bool ReducedMotion;
        public bool AutoBlink = true;
        public bool AutoIdle = true;

        private Func<string, bool> _hasFrame;
        private int _tapIndex;
        private long _idleAnchorMs;
        private long _nextBlinkMs;
        private long _nextSpontaneousMs;
        private string _spontaneousFrame;
        private long _spontaneousEndMs;
        public string LastSpontaneousFrame;
        public long LastSpontaneousStartMs = -1;
        private long _lastTapMs = -10000;
        private readonly List<QueueItem> _queue = new List<QueueItem>();
        private readonly Random _rng = new Random();

        private static readonly string[] IdleOrder = new[]
        {
            "doze", "sleepy", "reading", "sip", "companion",
            "tea", "sing", "bread", "feast", "hair_tuck", "pray", "poke"
        };
        private static readonly string[] TapPool = new[]
        {
            "smile", "curious", "bread", "poke", "feast", "sing", "pray", "tea", "moonlight"
        };
        private static readonly string[] PinnableStates = new[]
        {
            "companion", "reading", "moonlight", "bread", "feast", "tea", "sing", "pray", "poke", "doze"
        };

        public PetTimeline(long nowMs, Func<string, bool> hasFrame)
        {
            _hasFrame = hasFrame;
            Register("idle", "静坐", 0, 0, 0, false);
            Register("blink", "眨眼微动", 180, 0, 0, false);
            Register("smile", "轻笑", 950, 0, 0, false);
            Register("drag", "拎起", 0, 0, 0, false);
            Register("landing", "落座", 340, 0, 0, false);
            Register("wave", "招手", 1200, 0, 0, false);
            Register("curious", "好奇", 1100, 0, 0, false);
            Register("smile_warm", "暖笑", 950, 0, 0, false);
            Register("listening", "聆听", 1800, 0, 0, false);
            Register("poke", "戳一戳", 2100, 90000, 92200, false);
            Register("pray", "合十祈祷", 2000, 150000, 152200, false);
            Register("hair_tuck", "挽发", 1550, 180000, 181550, false);
            Register("bread", "啃大列巴", 5600, 0, 0, false);
            Register("feast", "炫甜点", 2800, 240000, 243000, false);
            Register("sing", "哼歌", 2400, 300000, 302600, false);
            Register("tea", "捧茶", 2600, 360000, 362800, false);
            Register("moonlight", "月神光翼", 3000, 0, 0, false);
            Register("eclipse", "月全食", 2600, 0, 0, false);
            Register("companion", "小憩", 0, 480000, 780000, false);
            Register("sip", "互动", 1500, 570000, 571500, false);
            Register("reading", "读书", 0, 780000, 1198000, false);
            Register("reading_unveiled", "摘眼罩睁眼", 0, 0, 0, false);
            Register("sleepy", "犯困", 2000, 1198000, 1200000, false);
            Register("doze", "打盹", 0, 1200000, 0, false);
            Register("waking", "揉眼", 760, 0, 0, false);
            Register("peek_left", "左探头", 0, 0, 0, true);
            Register("peek_right", "右探头", 0, 0, 0, true);

            Reset(nowMs);
            PlayIfAvailable(new[] { "wave" }, nowMs);
        }

        public void SetFrameLabels(Dictionary<string, string> labels)
        {
            if (labels == null) return;
            foreach (var kv in labels)
            {
                if (!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value) && Specs.ContainsKey(kv.Key))
                {
                    Specs[kv.Key].Label = kv.Value.Trim();
                }
            }
        }

        public static bool IsPinnable(string name)
        {
            return Array.IndexOf(PinnableStates, name) >= 0;
        }

        public void SetCompanionLabel(string label)
        {
            if (!string.IsNullOrWhiteSpace(label) && Specs.ContainsKey("companion"))
            {
                Specs["companion"].Label = label.Trim();
            }
        }

        public void SetReadingLabel(string label)
        {
            if (!string.IsNullOrWhiteSpace(label) && Specs.ContainsKey("reading"))
            {
                Specs["reading"].Label = label.Trim();
            }
        }

        private void Register(string name, string label, int holdMs, long idleStartMs, long idleEndMs, bool isPeek)
        {
            Specs[name] = new StateSpec
            {
                Name = name,
                Label = label,
                HoldMs = holdMs,
                IdleStartMs = idleStartMs,
                IdleEndMs = idleEndMs,
                IsPeek = isPeek
            };
        }

        private bool Has(string name)
        {
            return _hasFrame != null && _hasFrame(name);
        }

        public void PlayFor(string name, int holdMs, long nowMs)
        {
            if (string.IsNullOrEmpty(name) || !Has(name) || holdMs <= 0) return;
            _queue.Clear();
            _queue.Add(new QueueItem { Name = name, EndMs = nowMs + holdMs });
        }

        public void Reset(long nowMs)
        {
            _idleAnchorMs = nowMs;
            _nextBlinkMs = nowMs + 6000 + _rng.Next(0, 5000);
            _nextSpontaneousMs = nowMs + 22000 + _rng.Next(0, 23000);
            _spontaneousFrame = null;
            _spontaneousEndMs = 0;
            _queue.Clear();
            Pin = null;
            Edge = null;
        }

        private string PickSpontaneousFrame(out int holdMs)
        {
            // Weighted cozy idle snacking & mini-activities (prominent chance to pull out Dalieba!)
            var bag = new List<string>();
            Action<string, int> add = (name, weight) =>
            {
                if (!Has(name)) return;
                for (int i = 0; i < weight; i++) bag.Add(name);
            };
            add("bread", 5);
            add("feast", 2);
            add("tea", 2);
            add("sing", 1);
            add("pray", 1);

            if (bag.Count == 0)
            {
                holdMs = 0;
                return null;
            }
            string pick = bag[_rng.Next(0, bag.Count)];
            if (pick == "bread") holdMs = 5400 + _rng.Next(0, 1800);
            else if (pick == "feast") holdMs = 4200 + _rng.Next(0, 1400);
            else if (pick == "tea") holdMs = 4400 + _rng.Next(0, 1400);
            else holdMs = 3400 + _rng.Next(0, 1200);
            return pick;
        }

        public void PlayIfAvailable(string[] names, long nowMs)
        {
            _queue.Clear();
            long end = nowMs;
            foreach (var name in names)
            {
                if (!Has(name)) continue;
                StateSpec spec;
                int hold = (Specs.TryGetValue(name, out spec) && spec.HoldMs > 0) ? spec.HoldMs : 1200;
                end += hold;
                _queue.Add(new QueueItem { Name = name, EndMs = end });
            }
        }

        public string Active(long nowMs)
        {
            if (Dragging) return Has("drag") ? "drag" : "idle";
            if (!string.IsNullOrEmpty(Edge))
            {
                string pk = "peek_" + Edge;
                if (Has(pk)) return pk;
            }

            for (int i = 0; i < _queue.Count; i++)
            {
                if (nowMs < _queue[i].EndMs && Has(_queue[i].Name)) return _queue[i].Name;
            }

            if (!string.IsNullOrEmpty(Pin) && Has(Pin)) return Pin;

            if (AutoIdle)
            {
                long elapsed = nowMs - _idleAnchorMs;
                foreach (var name in IdleOrder)
                {
                    if (!Has(name)) continue;
                    if (ReducedMotion && (name == "sip" || name == "hair_tuck" || name == "sleepy" || name == "poke" || name == "pray" || name == "feast" || name == "bread" || name == "sing" || name == "tea")) continue;
                    StateSpec s = Specs[name];
                    if (s.IdleStartMs == 0 && s.IdleEndMs == 0) continue;
                    // If "reading" isn't in this pack, let "companion" span until sleepy/doze (1200s)
                    long effectiveEnd = s.IdleEndMs;
                    if (name == "companion" && !Has("reading")) effectiveEnd = Has("sleepy") ? 1198000 : 1200000;
                    if (elapsed >= s.IdleStartMs && (effectiveEnd == 0 || elapsed < effectiveEnd))
                    {
                        return name;
                    }
                }

                // Spontaneous random idle snacking & cozy mini-actions (e.g. randomly munching Dalieba!)
                if (!ReducedMotion)
                {
                    if (!string.IsNullOrEmpty(_spontaneousFrame) && nowMs < _spontaneousEndMs && Has(_spontaneousFrame))
                    {
                        return _spontaneousFrame;
                    }
                    if (nowMs >= _nextSpontaneousMs)
                    {
                        int holdMs;
                        string pick = PickSpontaneousFrame(out holdMs);
                        if (!string.IsNullOrEmpty(pick))
                        {
                            _spontaneousFrame = pick;
                            _spontaneousEndMs = nowMs + holdMs;
                            LastSpontaneousFrame = pick;
                            LastSpontaneousStartMs = nowMs;
                            _nextSpontaneousMs = _spontaneousEndMs + 34000 + _rng.Next(0, 40000);
                            return pick;
                        }
                        _nextSpontaneousMs = nowMs + 45000;
                    }
                }
            }

            if (!ReducedMotion && AutoBlink && Has("blink") && nowMs >= _nextBlinkMs)
            {
                if (nowMs < _nextBlinkMs + Specs["blink"].HoldMs) return "blink";
                _nextBlinkMs = nowMs + 6000 + _rng.Next(0, 5000);
            }

            return "idle";
        }

        public string HandleEvent(string kind, long nowMs, string value)
        {
            string last = Active(nowMs);

            if (kind == "drag")
            {
                Dragging = true;
                _queue.Clear();
                return Active(nowMs);
            }

            if (kind == "cancel")
            {
                Dragging = false;
                return Active(nowMs);
            }

            if (Dragging && kind != "drop") return Active(nowMs);

            Dragging = false;
            Reset(nowMs);

            if (kind == "drop" || kind == "dock")
            {
                if ((value == "left" && Has("peek_left")) || (value == "right" && Has("peek_right")))
                {
                    Edge = value;
                }
                else if (!ReducedMotion && Has("landing"))
                {
                    PlayIfAvailable(new[] { "landing" }, nowMs);
                }
                return Active(nowMs);
            }

            if (kind == "pin" && IsPinnable(value) && Has(value))
            {
                Pin = value;
                return Pin;
            }

            if (kind == "show" && !string.IsNullOrEmpty(value) && Specs.ContainsKey(value) && Has(value))
            {
                if (value.StartsWith("peek_")) Edge = value.Substring(5);
                else if (value == "companion" || value == "reading" || value == "doze" || value == "moonlight" || value == "eclipse") Pin = value;
                else if (value == "sip") { if (Has("companion")) Pin = "companion"; PlayIfAvailable(new[] { "sip" }, nowMs); }
                else if (value == "sleepy") { if (Has("doze")) Pin = "doze"; PlayIfAvailable(new[] { "sleepy" }, nowMs); }
                else if (value != "idle") PlayIfAvailable(new[] { value }, nowMs);
                return Active(nowMs);
            }

            if (kind == "tap")
            {
                if (last.StartsWith("peek_"))
                {
                    return "idle";
                }
                if (last == "doze" || last == "sleepy")
                {
                    string warm = Has("smile_warm") ? "smile_warm" : "smile";
                    if (!ReducedMotion && Has("waking")) PlayIfAvailable(new[] { "waking", warm }, nowMs);
                    else PlayIfAvailable(new[] { warm }, nowMs);
                }
                else if (last == "companion")
                {
                    if (Has("sip"))
                    {
                        Pin = "companion";
                        PlayIfAvailable(new[] { "sip" }, nowMs);
                    }
                    else
                    {
                        PlayIfAvailable(new[] { Has("smile_warm") ? "smile_warm" : "smile" }, nowMs);
                    }
                }
                else if (last == "reading")
                {
                    // Stay hugging the plushie/book on single click so user can hear her dedicated lines (double-click to switch)!
                    if (nowMs - _lastTapMs < 380 && Has("moonlight"))
                    {
                        PlayIfAvailable(new[] { "moonlight" }, nowMs);
                    }
                    else if (Has("listening"))
                    {
                        PlayIfAvailable(new[] { "listening" }, nowMs);
                    }
                    else
                    {
                        Pin = "reading";
                    }
                }
                else if (last == "tea" && Pin == "tea")
                {
                    // Stay holding her teacup when pinned in tea so user can read her tea-party lines (double-click to switch)!
                    if (nowMs - _lastTapMs < 380 && Has("moonlight"))
                    {
                        PlayIfAvailable(new[] { "moonlight" }, nowMs);
                    }
                    else
                    {
                        Pin = "tea";
                    }
                }
                else if (nowMs - _lastTapMs < 380 && (Has("moonlight") || Has("eclipse") || Has("smile_warm") || Has("smile")))
                {
                    string special = Has("moonlight") ? "moonlight" : (Has("eclipse") ? "eclipse" : (Has("smile_warm") ? "smile_warm" : "smile"));
                    PlayIfAvailable(new[] { special }, nowMs);
                }
                else
                {
                    var avail = new List<string>();
                    foreach (var cand in TapPool)
                    {
                        if (Has(cand)) avail.Add(cand);
                    }
                    if (avail.Count > 0)
                    {
                        string pick = avail[_tapIndex % avail.Count];
                        _tapIndex++;
                        PlayIfAvailable(new[] { pick }, nowMs);
                    }
                }
                _lastTapMs = nowMs;
            }

            return Active(nowMs);
        }
    }

    public static class NativeMethods
    {
        public const int WM_NCHITTEST = 0x0084;
        public const int HTTRANSPARENT = -1;
        public const int HTCLIENT = 1;

        public const int WM_HOTKEY = 0x0312;
        public const int MOD_ALT = 0x0001;
        public const int MOD_CONTROL = 0x0002;
        public const int MOD_NOREPEAT = 0x4000;
        public const int HOTKEY_ID_TOGGLE = 0x5144; // "QD"

        public const int GWL_EXSTYLE = -20;
        public const int WS_EX_TOOLWINDOW = 0x00000080;

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int count);

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SetProcessDPIAware();

        [DllImport("shcore.dll")]
        public static extern int SetProcessDpiAwareness(int awareness);
    }

    public class PetWindow : Window
    {
        private const double BubbleHeadroom = 74.0;
        private const double MinWindowWidth = 240.0;
        private const double DragThreshold = 5.0;
        private const double DockEdgeThreshold = 32.0;
        private const int CursorEdgePhysicalThreshold = 24;
        private const double TaskbarSnapThreshold = 24.0;
        private const byte AlphaHitThreshold = 40;

        private static readonly int[] HeightPresets = new[] { 144, 176, 192, 224, 256, 288 };
        private static readonly string[] AllFrameNames = new[]
        {
            "idle", "blink", "smile", "drag", "landing", "wave",
            "curious", "smile_warm", "listening",
            "poke", "pray", "bread", "feast", "sing", "tea", "moonlight", "eclipse",
            "hair_tuck", "companion", "sip", "reading", "reading_unveiled", "sleepy", "doze", "waking",
            "peek_left", "peek_right"
        };

        private readonly string _appDir;
        private readonly string _charactersRoot;
        private readonly string _statePath;
        private PetUserState _state;

        private List<CharacterConfig> _packs = new List<CharacterConfig>();
        private CharacterConfig _activePack;

        private readonly Dictionary<string, BitmapSource> _sprites = new Dictionary<string, BitmapSource>();
        private readonly Dictionary<string, BitmapSource> _bodyNoWingSprites = new Dictionary<string, BitmapSource>();
        private readonly Dictionary<string, AlphaMask> _masks = new Dictionary<string, AlphaMask>();
        private WingRigConfig _wingRig;
        private readonly List<ActiveWingVisual> _activeWings = new List<ActiveWingVisual>();
        private Viewbox _wingViewbox;
        private Canvas _wingCanvas;
        private bool _usingWingRigOnScreen;
        private long _wingBurstStartMs = -999999;
        private double _wingBurstDurationMs = 560.0;
        private double _wingBurstAmp = 0.0;
        private long _lastHandledSpontaneousMs = -1;
        private int _lastReadingLineIndex = -1;
        private int _lastTeaLineIndex = -1;

        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private PetTimeline _timeline;
        private string _renderedState = "";
        private AlphaMask _currentMask;
        private MediaPlayer _musicPlayer;
        private bool _isMusicPlaying;

        private Grid _rootGrid;
        private Border _bubbleBorder;
        private TextBlock _bubbleText;
        private Grid _spriteContainer;
        private System.Windows.Controls.Image _spritePrevImage;
        private System.Windows.Controls.Image _spriteImage;
        private RotateTransform _spriteTilt;
        private ScaleTransform _spriteScale;
        private TranslateTransform _spriteTranslate;
        private long _transitionEndMs;
        private WinForms.Screen _dockTargetScreen;
        private string _dragDockHintSide;

        private DispatcherTimer _activityTimer;
        private string _lastDetectedCategory = "other";
        private string _pendingCategory = "other";
        private int _pendingCategoryTicks;
        private long _lastActivityReactMs = -999999;
        private long _workContinuousStartMs = -1;
        private bool _workBreakReminded;
        private long _lastLateNightReactMs = -999999;
        private bool _isFullscreenDimmed;
        private string _currentActivityLabel = "桌面静坐";

        private double _spriteWidth;
        private double _spriteHeight;
        private double _spriteOffsetX;
        private bool _isCurrentlyPeeking;

        private bool _hasPreDockPos;
        private double _preDockLeft;
        private double _preDockTop;

        private WinForms.NotifyIcon _trayIcon;
        private WinForms.ContextMenuStrip _trayMenu;
        private System.Drawing.Icon _trayDrawingIcon;

        private DispatcherTimer _tickTimer;
        private DispatcherTimer _bubbleTimer;
        private int _lastLineIndex = -1;
        private readonly Random _rng = new Random();

        private bool _isPointerDown;
        private bool _isDragging;
        private bool _dragStartedFromPeek;
        private System.Windows.Point _dragStartScreen;
        private double _lastDragDipX;
        private double _currentTiltAngle;
        private double _windowStartLeft;
        private double _windowStartTop;

        private HwndSource _hwndSource;
        private bool _hotkeyRegistered;
        private bool _isClosingForExit;
        private readonly bool _isCompanionWindow;
        private readonly string _forcedCharacterId;
        private readonly PetWindow _primaryOwner;
        private PetWindow _companionWindow;
        private DispatcherTimer _partnerReactTimer;
        private bool _suppressNextPlushieSync;
        private bool _suppressNextMoonlightSync;
        private long _lastProximitySnuggleMs = -10000;

        public PetWindow(string appDir) : this(appDir, null, null) { }

        public PetWindow(string appDir, string forcedCharacterId, PetWindow primaryOwner)
        {
            _appDir = appDir;
            _forcedCharacterId = forcedCharacterId;
            _primaryOwner = primaryOwner;
            _isCompanionWindow = (primaryOwner != null);
            _charactersRoot = Path.Combine(_appDir, "characters");
            string stateFileName = _isCompanionWindow && !string.IsNullOrWhiteSpace(forcedCharacterId)
                ? ("pet_state_" + forcedCharacterId + ".json")
                : "pet_state.json";
            if (Directory.Exists(_charactersRoot))
            {
                _statePath = Path.Combine(_appDir, stateFileName);
            }
            else
            {
                string localDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "QuietDeskPet");
                _statePath = Path.Combine(localDir, stateFileName);
            }
            _state = LoadUserState();
            if (_isCompanionWindow && !string.IsNullOrWhiteSpace(_forcedCharacterId))
            {
                _state.ActiveCharacterId = _forcedCharacterId;
                _state.HiddenToTray = false;
            }

            _timeline = new PetTimeline(NowMs(), HasFrame);
            SyncTimelineFlags();

            Title = "Quiet DeskPet";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = System.Windows.Media.Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = _state.Topmost;
            Opacity = ClampOpacity(_state.Opacity);
            TryApplyWindowIcon();

            BuildVisualTree();
            DiscoverCharacterPacks();
            SelectInitialCharacterPack();
            SetupTimers();
            SetupContextMenu();
            if (!_isCompanionWindow) SetupTrayIcon();
            ApplyViewportForState("idle", false);

            SourceInitialized += OnSourceInitialized;
            Loaded += OnLoaded;
            Closing += OnWindowClosing;
        }

        private long NowMs()
        {
            return _clock.ElapsedMilliseconds;
        }

        private double AspectRatio()
        {
            if (_activePack != null && _activePack.CanvasHeight > 0)
            {
                return _activePack.CanvasWidth / _activePack.CanvasHeight;
            }
            return 1086.0 / 1448.0;
        }

        private double SeatXRatio()
        {
            if (_activePack != null && _activePack.CanvasWidth > 0)
            {
                return _activePack.SeatAnchorX / _activePack.CanvasWidth;
            }
            return 660.0 / 1086.0;
        }

        private double SeatYRatio()
        {
            if (_activePack != null && _activePack.CanvasHeight > 0)
            {
                return _activePack.SeatAnchorY / _activePack.CanvasHeight;
            }
            return 1080.0 / 1448.0;
        }

        private void SyncTimelineFlags()
        {
            _timeline.ReducedMotion = _state.ReducedMotion;
            _timeline.AutoBlink = _state.AutoBlink;
            _timeline.AutoIdle = _state.AutoIdleCompanionship;
        }

        public static List<CharacterConfig> ScanCharacterPacks(string charactersRoot)
        {
            var result = new List<CharacterConfig>();
            var ser = new JavaScriptSerializer();
            if (Directory.Exists(charactersRoot))
            {
                foreach (var dir in Directory.GetDirectories(charactersRoot))
                {
                    string cfgPath = Path.Combine(dir, "character.json");
                    string spriteDir = Path.Combine(dir, "sprites");
                    if (!Directory.Exists(spriteDir)) continue;
                    if (!File.Exists(Path.Combine(spriteDir, "idle.png"))) continue;

                    CharacterConfig cfg = null;
                    if (File.Exists(cfgPath))
                    {
                        try
                        {
                            string json = File.ReadAllText(cfgPath, Encoding.UTF8);
                            cfg = ser.Deserialize<CharacterConfig>(json);
                        }
                        catch { }
                    }
                    cfg = NormalizeCharacterConfig(cfg, Path.GetFileName(dir));
                    cfg.PackDir = dir;
                    cfg.SpriteDir = spriteDir;
                    result.Add(cfg);
                }
            }
            if (result.Count == 0)
            {
                var embList = LoadAllEmbeddedPackConfigs();
                if (embList != null && embList.Count > 0)
                {
                    result.AddRange(embList);
                }
                else
                {
                    var emb = LoadEmbeddedPackConfig(null);
                    if (emb != null) result.Add(emb);
                }
            }
            result.Sort((a, b) => string.Compare(a.Id, b.Id, StringComparison.OrdinalIgnoreCase));
            return result;
        }

        private static string EmbRes(string packId, string suffix)
        {
            if (string.IsNullOrWhiteSpace(packId)) return "emb_" + suffix;
            return "emb_" + packId.Trim().ToLowerInvariant() + "_" + suffix;
        }

        public static List<CharacterConfig> LoadAllEmbeddedPackConfigs()
        {
            var list = new List<CharacterConfig>();
            try
            {
                var asm = Assembly.GetExecutingAssembly();
                using (var s = asm.GetManifestResourceStream("emb_packs.json"))
                {
                    if (s == null) return list;
                    using (var sr = new StreamReader(s, Encoding.UTF8))
                    {
                        var ser = new JavaScriptSerializer();
                        var ids = ser.Deserialize<string[]>(sr.ReadToEnd());
                        if (ids != null)
                        {
                            foreach (var id in ids)
                            {
                                var cfg = LoadEmbeddedPackConfig(id);
                                if (cfg != null) list.Add(cfg);
                            }
                        }
                    }
                }
            }
            catch { }
            return list;
        }

        private static CharacterConfig NormalizeCharacterConfig(CharacterConfig cfg, string fallbackId)
        {
            if (cfg == null) cfg = new CharacterConfig();
            if (string.IsNullOrWhiteSpace(cfg.Id)) cfg.Id = fallbackId;
            if (string.IsNullOrWhiteSpace(cfg.Name)) cfg.Name = cfg.Id;
            if (cfg.CanvasWidth <= 0) cfg.CanvasWidth = 1086;
            if (cfg.CanvasHeight <= 0) cfg.CanvasHeight = 1448;
            if (cfg.DefaultHeight < 96) cfg.DefaultHeight = 192;
            if (cfg.PeekHeight < 64) cfg.PeekHeight = 112;
            if (cfg.SeatAnchorX <= 0) cfg.SeatAnchorX = cfg.CanvasWidth * 0.5;
            if (cfg.SeatAnchorY <= 0) cfg.SeatAnchorY = cfg.CanvasHeight * 0.75;
            if (cfg.QuietLines == null || cfg.QuietLines.Length == 0)
            {
                cfg.QuietLines = new[] { "嗯，我在。" };
            }
            return cfg;
        }

        public static EmbeddedManifest LoadEmbeddedManifest(string packId = null)
        {
            try
            {
                var asm = Assembly.GetExecutingAssembly();
                Stream s = !string.IsNullOrWhiteSpace(packId)
                    ? asm.GetManifestResourceStream(EmbRes(packId, "manifest.json"))
                    : null;
                if (s == null) s = asm.GetManifestResourceStream("emb_manifest.json");
                using (s)
                {
                    if (s == null) return null;
                    using (var sr = new StreamReader(s, Encoding.UTF8))
                    {
                        var ser = new JavaScriptSerializer();
                        return ser.Deserialize<EmbeddedManifest>(sr.ReadToEnd());
                    }
                }
            }
            catch
            {
                return null;
            }
        }

        public static CharacterConfig LoadEmbeddedPackConfig(string packId = null)
        {
            var manifest = LoadEmbeddedManifest(packId);
            if (manifest == null) return null;
            try
            {
                var asm = Assembly.GetExecutingAssembly();
                CharacterConfig cfg = null;
                Stream s = !string.IsNullOrWhiteSpace(packId)
                    ? asm.GetManifestResourceStream(EmbRes(packId, "character.json"))
                    : null;
                if (s == null) s = asm.GetManifestResourceStream("emb_character.json");
                using (s)
                {
                    if (s != null)
                    {
                        using (var sr = new StreamReader(s, Encoding.UTF8))
                        {
                            var ser = new JavaScriptSerializer();
                            cfg = ser.Deserialize<CharacterConfig>(sr.ReadToEnd());
                        }
                    }
                }
                string fb = !string.IsNullOrWhiteSpace(packId) ? packId : (string.IsNullOrWhiteSpace(manifest.Id) ? "embedded" : manifest.Id);
                cfg = NormalizeCharacterConfig(cfg, fb);
                cfg.IsEmbedded = true;
                cfg.PackDir = "";
                cfg.SpriteDir = "";
                return cfg;
            }
            catch
            {
                return null;
            }
        }

        public static void LoadEmbeddedSprites(Dictionary<string, BitmapSource> outSprites, Dictionary<string, AlphaMask> outMasks, string packId = null)
        {
            var manifest = LoadEmbeddedManifest(packId);
            if (manifest == null || manifest.Sprites == null) return;
            var asm = Assembly.GetExecutingAssembly();

            byte[] idleBgra = null;
            int baseW = manifest.BaseWidth;
            int baseH = manifest.BaseHeight;

            // Load idle first so delta patches can composite onto it bit-for-bit
            foreach (var entry in manifest.Sprites)
            {
                if (entry.Name != "idle") continue;
                var bmp = LoadBitmapFromResource(asm, entry.Res);
                if (bmp != null)
                {
                    outSprites["idle"] = bmp;
                    var fmt = new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0);
                    baseW = fmt.PixelWidth;
                    baseH = fmt.PixelHeight;
                    idleBgra = new byte[baseW * 4 * baseH];
                    fmt.CopyPixels(idleBgra, baseW * 4, 0);
                    if (outMasks != null) outMasks["idle"] = BuildAlphaMaskFromBgra(idleBgra, baseW, baseH);
                }
                break;
            }

            foreach (var entry in manifest.Sprites)
            {
                if (entry.Name == "idle" || string.IsNullOrWhiteSpace(entry.Res)) continue;
                if (string.Equals(entry.Kind, "patch", StringComparison.OrdinalIgnoreCase) && idleBgra != null)
                {
                    var patchBmp = LoadBitmapFromResource(asm, entry.Res);
                    if (patchBmp == null) continue;
                    var pFmt = new FormatConvertedBitmap(patchBmp, PixelFormats.Bgra32, null, 0);
                    int pw = pFmt.PixelWidth;
                    int ph = pFmt.PixelHeight;
                    int pStride = pw * 4;
                    byte[] pBytes = new byte[pStride * ph];
                    pFmt.CopyPixels(pBytes, pStride, 0);

                    int bStride = baseW * 4;
                    byte[] composed = new byte[idleBgra.Length];
                    Buffer.BlockCopy(idleBgra, 0, composed, 0, idleBgra.Length);

                    int copyW = Math.Min(pw, baseW - entry.X);
                    int copyH = Math.Min(ph, baseH - entry.Y);
                    if (copyW > 0 && copyH > 0 && entry.X >= 0 && entry.Y >= 0)
                    {
                        int rowBytes = copyW * 4;
                        for (int row = 0; row < copyH; row++)
                        {
                            Buffer.BlockCopy(pBytes, row * pStride, composed, (entry.Y + row) * bStride + entry.X * 4, rowBytes);
                        }
                    }

                    var wb = BitmapSource.Create(baseW, baseH, 96, 96, PixelFormats.Bgra32, null, composed, bStride);
                    wb.Freeze();
                    outSprites[entry.Name] = wb;
                    if (outMasks != null) outMasks[entry.Name] = BuildAlphaMaskFromBgra(composed, baseW, baseH);
                }
                else
                {
                    var fullBmp = LoadBitmapFromResource(asm, entry.Res);
                    if (fullBmp != null)
                    {
                        outSprites[entry.Name] = fullBmp;
                        if (outMasks != null) outMasks[entry.Name] = BuildAlphaMaskFromBitmapSource(fullBmp);
                    }
                }
            }
        }

        private static BitmapImage LoadBitmapFromResource(Assembly asm, string resName)
        {
            try
            {
                using (var s = asm.GetManifestResourceStream(resName))
                {
                    if (s == null) return null;
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.StreamSource = s;
                    bmp.EndInit();
                    bmp.Freeze();
                    return bmp;
                }
            }
            catch
            {
                return null;
            }
        }

        private static AlphaMask BuildAlphaMaskFromBitmapSource(BitmapSource src)
        {
            if (src == null) return null;
            try
            {
                var fmt = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
                int w = fmt.PixelWidth;
                int h = fmt.PixelHeight;
                byte[] pixels = new byte[w * 4 * h];
                fmt.CopyPixels(pixels, w * 4, 0);
                return BuildAlphaMaskFromBgra(pixels, w, h);
            }
            catch
            {
                return null;
            }
        }

        private static AlphaMask BuildAlphaMaskFromBgra(byte[] pixels, int w, int h)
        {
            if (pixels == null || w <= 0 || h <= 0) return null;
            // Downsample alpha mask cleanly to ~192px height for ultra-fast hit-testing
            int targetH = Math.Min(192, h);
            int targetW = Math.Max(1, (int)Math.Round(w * (targetH / (double)h)));
            byte[] alpha = new byte[targetW * targetH];
            for (int ty = 0; ty < targetH; ty++)
            {
                int sy = Math.Min(h - 1, (int)(ty * (h / (double)targetH)));
                int rowOff = sy * w * 4;
                int outRow = ty * targetW;
                for (int tx = 0; tx < targetW; tx++)
                {
                    int sx = Math.Min(w - 1, (int)(tx * (w / (double)targetW)));
                    alpha[outRow + tx] = pixels[rowOff + sx * 4 + 3];
                }
            }
            return new AlphaMask { Alpha = alpha, Width = targetW, Height = targetH };
        }

        private void DiscoverCharacterPacks()
        {
            _packs = ScanCharacterPacks(_charactersRoot);
        }

        private void SelectInitialCharacterPack()
        {
            CharacterConfig chosen = null;
            if (!string.IsNullOrWhiteSpace(_state.ActiveCharacterId))
            {
                foreach (var p in _packs)
                {
                    if (string.Equals(p.Id, _state.ActiveCharacterId, StringComparison.OrdinalIgnoreCase))
                    {
                        chosen = p;
                        break;
                    }
                }
            }
            if (chosen == null && _packs.Count > 0) chosen = _packs[0];
            if (chosen != null)
            {
                LoadCharacterPack(chosen, false);
            }
        }

        private void LoadCharacterPack(CharacterConfig pack, bool save)
        {
            StopMusic();
            _activePack = pack;
            _state.ActiveCharacterId = pack.Id;
            Title = pack.Name + " · Quiet DeskPet";

            _sprites.Clear();
            _bodyNoWingSprites.Clear();
            _masks.Clear();

            if (pack.IsEmbedded)
            {
                LoadEmbeddedSprites(_sprites, _masks, pack.Id);
            }
            else
            {
                foreach (var name in AllFrameNames)
                {
                    string path = ResolvePackSpritePath(pack, name);
                    if (!string.IsNullOrEmpty(path))
                    {
                        BitmapImage bmp = LoadBitmapReadOnly(path, 640);
                        if (bmp != null) _sprites[name] = bmp;

                        AlphaMask mask = BuildAlphaMask(path);
                        if (mask != null) _masks[name] = mask;
                    }
                }
            }

            LoadWingRigForPack(pack);

            _timeline.SetCompanionLabel(pack.CompanionLabel);
            _timeline.SetReadingLabel(pack.ReadingLabel);
            _timeline.SetFrameLabels(pack.FrameLabels);
            _timeline.Reset(NowMs());
            _timeline.PlayIfAvailable(new[] { "wave" }, NowMs());
            _renderedState = "";
            _lastLineIndex = -1;

            ApplyBubbleTheme(pack);
            RefreshTrayIcon();

            if (IsLoaded)
            {
                ApplyViewportForState("idle", true);
                RenderIfChanged();
            }
            if (save) SaveUserState();
        }

        private static string ResolvePackSpritePath(CharacterConfig pack, string name)
        {
            string p = Path.Combine(pack.SpriteDir, name + ".png");
            if (File.Exists(p)) return p;
            // Support tea.png as alias for companion.png
            if (name == "companion")
            {
                string teaPath = Path.Combine(pack.SpriteDir, "tea.png");
                if (File.Exists(teaPath)) return teaPath;
            }
            return null;
        }

        private void ApplyBubbleTheme(CharacterConfig pack)
        {
            try
            {
                _bubbleBorder.Background = new SolidColorBrush(ParseColor(pack.BubbleBgHex, 232, 248, 246, 242));
                _bubbleBorder.BorderBrush = new SolidColorBrush(ParseColor(pack.BubbleBorderHex, 170, 212, 200, 188));
                _bubbleText.Foreground = new SolidColorBrush(ParseColor(pack.BubbleTextHex, 255, 58, 50, 46));
            }
            catch { }
        }

        private static System.Windows.Media.Color ParseColor(string hex, byte alpha, byte fbR, byte fbG, byte fbB)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(hex))
                {
                    var obj = System.Windows.Media.ColorConverter.ConvertFromString(hex.Trim());
                    if (obj is System.Windows.Media.Color)
                    {
                        var c = (System.Windows.Media.Color)obj;
                        return System.Windows.Media.Color.FromArgb(alpha, c.R, c.G, c.B);
                    }
                }
            }
            catch { }
            return System.Windows.Media.Color.FromArgb(alpha, fbR, fbG, fbB);
        }

        private bool HasFrame(string name)
        {
            return _sprites.ContainsKey(name);
        }

        private static BitmapImage LoadBitmapReadOnly(string path, int decodeHeight)
        {
            if (!File.Exists(path)) return null;
            try
            {
                var bmp = new BitmapImage();
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.DecodePixelHeight = decodeHeight;
                    bmp.StreamSource = fs;
                    bmp.EndInit();
                }
                bmp.Freeze();
                return bmp;
            }
            catch
            {
                return null;
            }
        }

        private static AlphaMask BuildAlphaMask(string path)
        {
            try
            {
                var small = LoadBitmapReadOnly(path, 192);
                if (small == null) return null;

                var formatted = new FormatConvertedBitmap(small, PixelFormats.Bgra32, null, 0);
                int w = formatted.PixelWidth;
                int h = formatted.PixelHeight;
                int stride = w * 4;
                byte[] pixels = new byte[stride * h];
                formatted.CopyPixels(pixels, stride, 0);

                byte[] alpha = new byte[w * h];
                for (int i = 0; i < alpha.Length; i++)
                {
                    alpha[i] = pixels[i * 4 + 3];
                }
                return new AlphaMask { Alpha = alpha, Width = w, Height = h };
            }
            catch
            {
                return null;
            }
        }

        public static WingRigConfig LoadWingRigConfig(CharacterConfig pack)
        {
            if (pack == null) return null;
            var ser = new JavaScriptSerializer();
            try
            {
                if (pack.IsEmbedded)
                {
                    var asm = Assembly.GetExecutingAssembly();
                    Stream s = asm.GetManifestResourceStream(EmbRes(pack.Id, "wings.json"));
                    if (s == null) s = asm.GetManifestResourceStream("emb_wings.json");
                    using (s)
                    {
                        if (s == null) return null;
                        using (var sr = new StreamReader(s, Encoding.UTF8))
                        {
                            return ser.Deserialize<WingRigConfig>(sr.ReadToEnd());
                        }
                    }
                }
                if (string.IsNullOrWhiteSpace(pack.PackDir)) return null;
                string cfgPath = Path.Combine(Path.Combine(pack.PackDir, "wings"), "wings.json");
                if (!File.Exists(cfgPath)) return null;
                return ser.Deserialize<WingRigConfig>(File.ReadAllText(cfgPath, Encoding.UTF8));
            }
            catch
            {
                return null;
            }
        }

        private static BitmapSource LoadWingImage(CharacterConfig pack, string relFile, string embResName)
        {
            if (pack == null) return null;
            if (pack.IsEmbedded)
            {
                var asm = Assembly.GetExecutingAssembly();
                var pref = EmbRes(pack.Id, embResName.StartsWith("emb_") ? embResName.Substring(4) : embResName);
                var bmpPref = LoadBitmapFromResource(asm, pref);
                if (bmpPref != null) return bmpPref;
                return LoadBitmapFromResource(asm, embResName);
            }
            if (string.IsNullOrWhiteSpace(pack.PackDir) || string.IsNullOrWhiteSpace(relFile)) return null;
            string full = Path.Combine(Path.Combine(pack.PackDir, "wings"), relFile);
            if (!File.Exists(full)) return null;
            try
            {
                var bmp = new BitmapImage();
                using (var fs = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.StreamSource = fs;
                    bmp.EndInit();
                }
                bmp.Freeze();
                return bmp;
            }
            catch
            {
                return null;
            }
        }

        private static byte[] ExtractLumaMaskBytes(BitmapSource bmp, out int w, out int h)
        {
            w = 0;
            h = 0;
            if (bmp == null) return null;
            try
            {
                var fmt = new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0);
                w = fmt.PixelWidth;
                h = fmt.PixelHeight;
                byte[] px = new byte[w * 4 * h];
                fmt.CopyPixels(px, w * 4, 0);
                byte[] mask = new byte[w * h];
                for (int i = 0; i < mask.Length; i++)
                {
                    // Cutout mask PNG is grayscale L -> R/G/B carry 255 where static wings should be erased
                    mask[i] = px[i * 4 + 2];
                }
                return mask;
            }
            catch
            {
                return null;
            }
        }

        private static BitmapSource ApplyCutoutToSprite(BitmapSource src, byte[] cutMask, int mw, int mh)
        {
            if (src == null || cutMask == null) return null;
            try
            {
                var fmt = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
                int w = fmt.PixelWidth;
                int h = fmt.PixelHeight;
                if (w != mw || h != mh) return null;
                int stride = w * 4;
                byte[] px = new byte[stride * h];
                fmt.CopyPixels(px, stride, 0);
                for (int i = 0; i < cutMask.Length; i++)
                {
                    if (cutMask[i] >= 128)
                    {
                        int off = i * 4;
                        px[off] = 0;
                        px[off + 1] = 0;
                        px[off + 2] = 0;
                        px[off + 3] = 0;
                    }
                }
                var wb = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, stride);
                wb.Freeze();
                return wb;
            }
            catch
            {
                return null;
            }
        }

        private void LoadWingRigForPack(CharacterConfig pack)
        {
            _wingRig = null;
            _activeWings.Clear();
            _bodyNoWingSprites.Clear();
            if (_wingCanvas != null) _wingCanvas.Children.Clear();
            if (_wingViewbox != null) _wingViewbox.Visibility = Visibility.Collapsed;

            var rig = LoadWingRigConfig(pack);
            if (rig == null || rig.Wings == null || rig.Wings.Length == 0) return;

            var cutBmp = LoadWingImage(pack, rig.CutoutFile, "emb_wing_cutout.png");
            int mw, mh;
            byte[] cutMask = ExtractLumaMaskBytes(cutBmp, out mw, out mh);
            if (cutMask == null || mw <= 0 || mh <= 0) return;

            var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (rig.SkipFrames != null)
            {
                foreach (var sf in rig.SkipFrames)
                {
                    if (!string.IsNullOrWhiteSpace(sf)) skip.Add(sf.Trim());
                }
            }

            if (_wingCanvas != null)
            {
                _wingCanvas.Width = rig.CanvasWidth > 0 ? rig.CanvasWidth : mw;
                _wingCanvas.Height = rig.CanvasHeight > 0 ? rig.CanvasHeight : mh;

                foreach (var ws in rig.Wings)
                {
                    if (ws == null || string.IsNullOrWhiteSpace(ws.Id)) continue;
                    var wBmp = LoadWingImage(pack, ws.File, "emb_wing_" + ws.Id + ".png");
                    if (wBmp == null) continue;

                    double localPx = ws.PivotX - ws.X;
                    double localPy = ws.PivotY - ws.Y;
                    var scl = new ScaleTransform(1.0, 1.0, localPx, localPy);
                    var rot = new RotateTransform(0.0, localPx, localPy);
                    var tgPart = new TransformGroup();
                    tgPart.Children.Add(scl);
                    tgPart.Children.Add(rot);
                    var img = new System.Windows.Controls.Image
                    {
                        Source = wBmp,
                        Width = ws.W > 0 ? ws.W : wBmp.PixelWidth,
                        Height = ws.H > 0 ? ws.H : wBmp.PixelHeight,
                        Stretch = Stretch.Fill,
                        IsHitTestVisible = false,
                        RenderTransform = tgPart
                    };
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                    Canvas.SetLeft(img, ws.X);
                    Canvas.SetTop(img, ws.Y);
                    _wingCanvas.Children.Add(img);
                    _activeWings.Add(new ActiveWingVisual
                    {
                        Spec = ws,
                        Rotate = rot,
                        Scale = scl,
                        SpinPhaseDeg = ws.Phase * 57.2958,
                        LastTickMs = NowMs()
                    });
                }
            }

            if (_activeWings.Count == 0) return;

            foreach (var kv in _sprites)
            {
                if (skip.Contains(kv.Key)) continue;
                var cutBody = ApplyCutoutToSprite(kv.Value, cutMask, mw, mh);
                if (cutBody != null) _bodyNoWingSprites[kv.Key] = cutBody;
            }

            _wingRig = rig;
        }

        private bool ShouldUseWingRig(string visualKey, bool isPeekState)
        {
            return _wingRig != null &&
                   _activeWings.Count > 0 &&
                   _state.WingAnimation &&
                   !_state.ReducedMotion &&
                   !isPeekState &&
                   !string.IsNullOrEmpty(visualKey) &&
                   _bodyNoWingSprites.ContainsKey(visualKey);
        }

        private void TriggerWingBurst(double ampDeg, double durationMs)
        {
            if (_activeWings.Count == 0 || !_state.WingAnimation || _state.ReducedMotion) return;
            _wingBurstStartMs = NowMs();
            _wingBurstAmp = ampDeg;
            _wingBurstDurationMs = durationMs;
        }

        private void UpdateWingAnimation()
        {
            if (_wingViewbox == null || _activeWings.Count == 0) return;
            if (!_usingWingRigOnScreen || _state.HiddenToTray || !IsVisible || _state.ReducedMotion || !_state.WingAnimation)
            {
                return;
            }

            long now = NowMs();
            double burstElapsed = now - _wingBurstStartMs;
            bool inBurst = (burstElapsed >= 0 && burstElapsed < _wingBurstDurationMs && _wingBurstDurationMs > 1.0);
            double u = inBurst ? (burstElapsed / _wingBurstDurationMs) : 1.0;

            for (int i = 0; i < _activeWings.Count; i++)
            {
                var aw = _activeWings[i];
                string mode = (aw.Spec != null && !string.IsNullOrWhiteSpace(aw.Spec.AnimMode))
                    ? aw.Spec.AnimMode.Trim().ToLowerInvariant()
                    : "shiver";

                if (mode == "spin3d" || mode == "spin2d")
                {
                    double dt = Math.Max(0.0, Math.Min(0.1, (now - aw.LastTickMs) / 1000.0));
                    aw.LastTickMs = now;
                    double idleSpd = aw.Spec.IdleSpeedDegPerSec > 0 ? aw.Spec.IdleSpeedDegPerSec : 50.0;
                    double burstSpd = aw.Spec.BurstSpeedDegPerSec > 0 ? aw.Spec.BurstSpeedDegPerSec : 480.0;
                    double curSpd = idleSpd + (inBurst ? burstSpd * Math.Exp(-2.2 * u) : 0.0);
                    aw.SpinPhaseDeg = (aw.SpinPhaseDeg + curSpd * dt) % 360.0;
                    if (mode == "spin2d")
                    {
                        aw.Rotate.Angle = aw.SpinPhaseDeg * aw.Spec.Side;
                        if (aw.Scale != null) aw.Scale.ScaleY = 1.0;
                    }
                    else
                    {
                        // 3D shaft-axis wind-up key foreshortening turn (smooth continuous perspective turn)
                        double rad = aw.SpinPhaseDeg * Math.PI / 180.0;
                        double sy = 0.16 + 0.84 * Math.Abs(Math.Cos(rad));
                        if (aw.Scale != null) aw.Scale.ScaleY = sy;
                        aw.Rotate.Angle = Math.Sin(rad) * 3.8 * aw.Spec.Side;
                    }
                }
                else
                {
                    // Calm and still at rest; elastic feather shiver/flutter when clicked or interacted!
                    if (!inBurst)
                    {
                        if (Math.Abs(aw.Rotate.Angle) > 0.01) aw.Rotate.Angle = 0.0;
                        if (aw.Scale != null && Math.Abs(aw.Scale.ScaleY - 1.0) > 0.01) aw.Scale.ScaleY = 1.0;
                        continue;
                    }
                    double env = Math.Exp(-3.8 * u);
                    double shiver = _wingBurstAmp * env * Math.Sin(u * Math.PI * 6.5 + aw.Spec.Phase * 0.75);
                    if (shiver > 11.0) shiver = 11.0;
                    if (shiver < -9.5) shiver = -9.5;
                    aw.Rotate.Angle = -aw.Spec.Side * shiver * aw.Spec.Amp;
                }
            }
        }

        private void BuildVisualTree()
        {
            _rootGrid = new Grid { Background = null };

            _bubbleBorder = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(6, 0, 6, _spriteHeight + 6),
                Padding = new Thickness(11, 5, 11, 5),
                MaxWidth = 224,
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(1),
                Opacity = 0.0,
                IsHitTestVisible = false,
                Effect = new DropShadowEffect
                {
                    Color = System.Windows.Media.Color.FromRgb(42, 36, 48),
                    BlurRadius = 10,
                    ShadowDepth = 2,
                    Opacity = 0.16,
                    Direction = 270
                }
            };
            _bubbleText = new TextBlock
            {
                FontSize = 11.5,
                LineHeight = 16,
                TextWrapping = TextWrapping.Wrap,
                FontFamily = new System.Windows.Media.FontFamily("Microsoft YaHei UI"),
                TextAlignment = TextAlignment.Center
            };
            _bubbleBorder.Child = _bubbleText;
            _rootGrid.Children.Add(_bubbleBorder);

            _spriteScale = new ScaleTransform(1.0, 1.0);
            _spriteTilt = new RotateTransform(0);
            _spriteTranslate = new TranslateTransform(0, 0);
            var tg = new TransformGroup();
            tg.Children.Add(_spriteScale);
            tg.Children.Add(_spriteTilt);
            tg.Children.Add(_spriteTranslate);

            _spriteContainer = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, BubbleHeadroom, 0, 0),
                ClipToBounds = false,
                RenderTransformOrigin = new System.Windows.Point(0.5, 0.74),
                RenderTransform = tg
            };

            _wingCanvas = new Canvas
            {
                Width = 554,
                Height = 640,
                ClipToBounds = false,
                IsHitTestVisible = false
            };
            _wingViewbox = new Viewbox
            {
                Stretch = Stretch.Uniform,
                IsHitTestVisible = false,
                ClipToBounds = false,
                Visibility = Visibility.Collapsed,
                Child = _wingCanvas
            };

            _spritePrevImage = new System.Windows.Controls.Image
            {
                Stretch = Stretch.Uniform,
                IsHitTestVisible = false,
                SnapsToDevicePixels = true,
                Opacity = 0.0
            };
            RenderOptions.SetBitmapScalingMode(_spritePrevImage, BitmapScalingMode.HighQuality);

            _spriteImage = new System.Windows.Controls.Image
            {
                Stretch = Stretch.Uniform,
                Cursor = Cursors.Hand,
                SnapsToDevicePixels = true
            };
            RenderOptions.SetBitmapScalingMode(_spriteImage, BitmapScalingMode.HighQuality);

            _spriteImage.MouseLeftButtonDown += OnSpriteMouseLeftButtonDown;
            _spriteImage.MouseMove += OnSpriteMouseMove;
            _spriteImage.MouseLeftButtonUp += OnSpriteMouseLeftButtonUp;
            _spriteImage.MouseRightButtonUp += OnSpriteMouseRightButtonUp;
            _spriteImage.LostMouseCapture += OnSpriteLostMouseCapture;

            _spriteContainer.Children.Add(_wingViewbox);
            _spriteContainer.Children.Add(_spritePrevImage);
            _spriteContainer.Children.Add(_spriteImage);
            _rootGrid.Children.Add(_spriteContainer);
            Content = _rootGrid;
        }

        private void SetupTimers()
        {
            _tickTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
            _tickTimer.Tick += (s, e) =>
            {
                RenderIfChanged();
                UpdateIdleBreath();
                UpdateWingAnimation();
            };
            _tickTimer.Start();

            _bubbleTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(3600) };
            _bubbleTimer.Tick += (s, e) =>
            {
                _bubbleTimer.Stop();
                FadeBubble(0.0, 260);
            };

            _activityTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(3000) };
            _activityTimer.Tick += (s, e) => PollForegroundActivity();
            _activityTimer.Start();
        }

        private void UpdateIdleBreath()
        {
            if (!IsLoaded || _isClosingForExit || _state.HiddenToTray || !IsVisible || _isDragging || _state.ReducedMotion)
            {
                if (NowMs() >= _transitionEndMs)
                {
                    _spriteScale.ScaleX = 1.0;
                    _spriteScale.ScaleY = 1.0;
                    _spriteTranslate.X = 0.0;
                    _spriteTranslate.Y = 0.0;
                    if (!_isDragging) _spriteTilt.Angle = 0.0;
                }
                return;
            }
            long now = NowMs();
            if (now < _transitionEndMs) return;

            if (_isCurrentlyPeeking)
            {
                double pkPhase = (now % 4200) / 4200.0 * Math.PI * 2.0;
                double pkWave = Math.Sin(pkPhase);
                double dir = (_renderedState == "peek_left") ? 1.0 : -1.0;
                _spriteScale.ScaleX = 1.0;
                _spriteScale.ScaleY = 1.0 + 0.005 * pkWave;
                _spriteTranslate.X = dir * 1.4 * pkWave;
                _spriteTranslate.Y = -0.4 * pkWave;
                _spriteTilt.Angle = 0.0;
                return;
            }

            string st = _renderedState ?? "idle";
            if (st == "bread" || st == "feast")
            {
                // Cute rhythmic happy munching bob
                double ph = (now % 1450) / 1450.0 * Math.PI * 2.0;
                double wv = Math.Sin(ph);
                _spriteScale.ScaleX = 1.0 - 0.009 * wv;
                _spriteScale.ScaleY = 1.0 + 0.014 * wv;
                _spriteTranslate.X = 0.0;
                _spriteTranslate.Y = -1.2 * wv;
                _spriteTilt.Angle = 0.75 * Math.Sin(ph * 0.5);
            }
            else if (st == "sing")
            {
                // Gentle musical lullaby sway
                double ph = (now % 3400) / 3400.0 * Math.PI * 2.0;
                double wv = Math.Sin(ph);
                _spriteScale.ScaleX = 1.0 - 0.004 * Math.Sin(ph * 2.0);
                _spriteScale.ScaleY = 1.0 + 0.008 * Math.Sin(ph * 2.0);
                _spriteTranslate.X = 0.0;
                _spriteTranslate.Y = -1.0 * Math.Abs(wv);
                _spriteTilt.Angle = 1.65 * wv;
            }
            else if (st == "moonlight")
            {
                // Ethereal celestial floating breath
                double ph = (now % 3800) / 3800.0 * Math.PI * 2.0;
                double wv = Math.Sin(ph);
                _spriteScale.ScaleX = 1.0 + 0.005 * wv;
                _spriteScale.ScaleY = 1.0 + 0.008 * wv;
                _spriteTranslate.X = 0.0;
                _spriteTranslate.Y = -2.6 * wv - 1.2;
                _spriteTilt.Angle = 0.65 * Math.Cos(ph);
            }
            else if (st == "doze")
            {
                // Slow, deep peaceful sleeping breath with subtle drowsy lean
                double ph = (now % 5600) / 5600.0 * Math.PI * 2.0;
                double wv = Math.Sin(ph);
                _spriteScale.ScaleX = 1.0 - 0.006 * wv;
                _spriteScale.ScaleY = 1.0 + 0.012 * wv;
                _spriteTranslate.X = 0.0;
                _spriteTranslate.Y = -0.7 * wv + 0.8;
                _spriteTilt.Angle = -1.15 + 0.45 * wv;
            }
            else if (st == "pray" || st == "companion" || st == "poke")
            {
                // Subtle shy fidget sway
                double ph = (now % 2900) / 2900.0 * Math.PI * 2.0;
                double wv = Math.Sin(ph);
                _spriteScale.ScaleX = 1.0 - 0.004 * wv;
                _spriteScale.ScaleY = 1.0 + 0.008 * wv;
                _spriteTranslate.X = 0.0;
                _spriteTranslate.Y = -0.8 * wv;
                _spriteTilt.Angle = 0.95 * wv;
            }
            else
            {
                double phase = (now % 4400) / 4400.0 * Math.PI * 2.0;
                double wave = Math.Sin(phase);
                _spriteScale.ScaleX = 1.0 - 0.004 * wave;
                _spriteScale.ScaleY = 1.0 + 0.008 * wave;
                _spriteTranslate.X = 0.0;
                _spriteTranslate.Y = -0.8 * wave;
                _spriteTilt.Angle = 0.0;
            }
        }

        private string ResolveVisualFrameKey(string active)
        {
            if (active == "reading" && _state.UnveiledOpenEyes && HasFrame("reading_unveiled"))
            {
                return "reading_unveiled";
            }
            return active;
        }

        private void RenderIfChanged()
        {
            if (_state.HiddenToTray || !IsVisible) return;

            string active = _timeline.Active(NowMs());
            string visualKey = ResolveVisualFrameKey(active);
            if (visualKey == _renderedState) return;

            string prev = _renderedState;
            BitmapSource prevBmp = _spriteImage.Source as BitmapSource;
            bool prevUsedWings = _usingWingRigOnScreen;
            _renderedState = visualKey;

            bool enteringPeek = (active == "peek_left" || active == "peek_right");
            bool leavingPeek = (prev == "peek_left" || prev == "peek_right");
            bool isBlink = (active == "blink" || prev == "blink");

            bool useWings = ShouldUseWingRig(visualKey, enteringPeek);
            _usingWingRigOnScreen = useWings;
            if (_wingViewbox != null)
            {
                _wingViewbox.Visibility = useWings ? Visibility.Visible : Visibility.Collapsed;
            }

            BitmapSource bmp = null;
            if (useWings) _bodyNoWingSprites.TryGetValue(visualKey, out bmp);
            if (bmp == null && !_sprites.TryGetValue(visualKey, out bmp)) _sprites.TryGetValue("idle", out bmp);

            AlphaMask mask;
            if (!_masks.TryGetValue(visualKey, out mask)) _masks.TryGetValue("idle", out mask);
            _currentMask = mask;

            if (bmp != null) _spriteImage.Source = bmp;

            // Static sitting pose switches (e.g. pulling out Dalieba / tea / smile / returning to idle)
            // randomly (~55%) trigger a cute light feather shiver without overriding a fresh click-shiver!
            if (useWings && !isBlink && !enteringPeek && !_isDragging && !string.IsNullOrEmpty(prev))
            {
                long nowW = NowMs();
                if (nowW - _wingBurstStartMs > 280 && _rng.Next(0, 100) < 55)
                {
                    TriggerWingBurst(7.8 + _rng.NextDouble() * 2.8, 480.0);
                }
            }

            // Mutual plushie-hugging sync: when one girl hugs the other's plushie, the partner automatically hugs hers too!
            string myPlushState = GetPlushieHugStateForPack(_activePack != null ? _activePack.Id : "");
            if (!string.IsNullOrEmpty(myPlushState) &&
                string.Equals(active, myPlushState, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(prev, myPlushState, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(prev, "reading_unveiled", StringComparison.OrdinalIgnoreCase) &&
                !enteringPeek && !_isDragging)
            {
                if (_suppressNextPlushieSync)
                {
                    _suppressNextPlushieSync = false;
                }
                else
                {
                    var partner = GetPartnerWindow();
                    if (partner != null && partner.IsVisible && !partner._state.HiddenToTray)
                    {
                        bool pinTogether = string.Equals(_timeline.Pin, active, StringComparison.OrdinalIgnoreCase);
                        partner.SyncPlushieHugFromPartner(pinTogether);
                    }
                }
            }

            // Dual-Halo Sync Easter Egg: double-clicking / pinning Moonlight Goddess or Clockwork Aureole blooms partner's halo too!
            if (string.Equals(active, "moonlight", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(prev, "moonlight", StringComparison.OrdinalIgnoreCase) &&
                !enteringPeek && !_isDragging)
            {
                if (_suppressNextMoonlightSync)
                {
                    _suppressNextMoonlightSync = false;
                }
                else
                {
                    var partner = GetPartnerWindow();
                    if (partner != null && partner.IsVisible && !partner._state.HiddenToTray)
                    {
                        bool pinTogether = string.Equals(_timeline.Pin, "moonlight", StringComparison.OrdinalIgnoreCase);
                        partner.SyncMoonlightFromPartner(pinTogether);
                    }
                }
            }

            // Gentle optional whisper when she spontaneously pulls out Dalieba or tea while idling!
            if (_timeline.LastSpontaneousStartMs > 0 &&
                _timeline.LastSpontaneousStartMs != _lastHandledSpontaneousMs &&
                _timeline.LastSpontaneousFrame == active &&
                !_isFullscreenDimmed && !_isCurrentlyPeeking)
            {
                _lastHandledSpontaneousMs = _timeline.LastSpontaneousStartMs;
                if (active == "bread" || active == "feast")
                {
                    string sLine = PickActivityLine("idle_" + active);
                    if (!string.IsNullOrEmpty(sLine)) ShowQuietBubble(sLine);
                }
                else if (active == "tea")
                {
                    ShowTeaLine();
                }
            }

            try
            {
            if (enteringPeek || leavingPeek)
            {
                _spritePrevImage.BeginAnimation(UIElement.OpacityProperty, null);
                _spritePrevImage.Opacity = 0.0;
                _spriteImage.BeginAnimation(UIElement.OpacityProperty, null);
                _spriteImage.Opacity = 1.0;
                ApplyViewportForState(active, true);

                if (!_state.ReducedMotion && IsLoaded)
                {
                    _transitionEndMs = NowMs() + 260;
                    if (enteringPeek)
                    {
                        double fromX = (active == "peek_left") ? -42.0 : 42.0;
                        _spriteTranslate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(fromX, 0.0, TimeSpan.FromMilliseconds(240))
                        {
                            EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.28 },
                            FillBehavior = FillBehavior.Stop
                        });
                        _spriteImage.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.25, 1.0, TimeSpan.FromMilliseconds(180)));
                    }
                    else
                    {
                        _spriteScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.90, 1.0, TimeSpan.FromMilliseconds(220))
                        {
                            EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.25 },
                            FillBehavior = FillBehavior.Stop
                        });
                        _spriteScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.90, 1.0, TimeSpan.FromMilliseconds(220))
                        {
                            EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.25 },
                            FillBehavior = FillBehavior.Stop
                        });
                        _spriteTranslate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8.0, 0.0, TimeSpan.FromMilliseconds(220))
                        {
                            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                            FillBehavior = FillBehavior.Stop
                        });
                    }
                }
            }
            else if (!_state.ReducedMotion && IsLoaded && !_isDragging && prevBmp != null && bmp != null && !isBlink && !string.IsNullOrEmpty(prev))
            {
                // Per-action expressive transition choreography (smooth dissolve + tailored spring/tilt!)
                bool isMoon = (active == "moonlight" || prev == "moonlight");
                bool isCalm = (active == "doze" || active == "sing" || active == "reading");
                bool isFlustered = (active == "pray" || active == "poke" || active == "drag");
                bool isPlayful = (active == "curious" || active == "wave" || active == "smile");

                int fadeMs = isCalm ? 290 : (isMoon ? 250 : (isFlustered ? 130 : 170));
                int bodyMs = isCalm ? 290 : (isMoon ? 280 : (isFlustered ? 240 : 210));

                if (prevUsedWings == useWings)
                {
                    _spritePrevImage.Source = prevBmp;
                    _spritePrevImage.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.92, 0.0, TimeSpan.FromMilliseconds(fadeMs))
                    {
                        EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
                    });
                    _spriteImage.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.28, 1.0, TimeSpan.FromMilliseconds(fadeMs))
                    {
                        EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
                    });
                }
                else
                {
                    _spritePrevImage.BeginAnimation(UIElement.OpacityProperty, null);
                    _spritePrevImage.Opacity = 0.0;
                    _spriteImage.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.42, 1.0, TimeSpan.FromMilliseconds(fadeMs))
                    {
                        EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
                    });
                }

                _transitionEndMs = NowMs() + bodyMs + 15;
                if (isMoon)
                {
                    _spriteScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.94, 1.0, TimeSpan.FromMilliseconds(bodyMs))
                    {
                        EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.30 },
                        FillBehavior = FillBehavior.Stop
                    });
                    _spriteScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.94, 1.0, TimeSpan.FromMilliseconds(bodyMs))
                    {
                        EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.30 },
                        FillBehavior = FillBehavior.Stop
                    });
                    _spriteTranslate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(5.0, 0.0, TimeSpan.FromMilliseconds(bodyMs))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                        FillBehavior = FillBehavior.Stop
                    });
                }
                else if (isFlustered)
                {
                    _spriteScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.045, 1.0, TimeSpan.FromMilliseconds(bodyMs))
                    {
                        EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 },
                        FillBehavior = FillBehavior.Stop
                    });
                    _spriteScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.965, 1.0, TimeSpan.FromMilliseconds(bodyMs))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                        FillBehavior = FillBehavior.Stop
                    });
                    _spriteTranslate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-5.5, 0.0, TimeSpan.FromMilliseconds(bodyMs))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                        FillBehavior = FillBehavior.Stop
                    });
                    _spriteTilt.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(2.6, 0.0, TimeSpan.FromMilliseconds(bodyMs))
                    {
                        EasingFunction = new ElasticEase { EasingMode = EasingMode.EaseOut, Oscillations = 2, Springiness = 4.5 },
                        FillBehavior = FillBehavior.Stop
                    });
                }
                else if (isPlayful)
                {
                    double tiltStart = (active == "curious") ? -3.4 : 2.4;
                    _spriteScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.968, 1.0, TimeSpan.FromMilliseconds(bodyMs))
                    {
                        EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.25 },
                        FillBehavior = FillBehavior.Stop
                    });
                    _spriteTilt.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(tiltStart, 0.0, TimeSpan.FromMilliseconds(bodyMs))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                        FillBehavior = FillBehavior.Stop
                    });
                    _spriteTranslate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-2.2, 0.0, TimeSpan.FromMilliseconds(bodyMs))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                        FillBehavior = FillBehavior.Stop
                    });
                }
                else
                {
                    double syFrom = isCalm ? 1.018 : 0.958;
                    double sxFrom = isCalm ? 0.990 : 1.026;
                    double tyFrom = isCalm ? -1.8 : 2.2;
                    _spriteScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(syFrom, 1.0, TimeSpan.FromMilliseconds(bodyMs))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                        FillBehavior = FillBehavior.Stop
                    });
                    _spriteScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(sxFrom, 1.0, TimeSpan.FromMilliseconds(bodyMs))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                        FillBehavior = FillBehavior.Stop
                    });
                    _spriteTranslate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(tyFrom, 0.0, TimeSpan.FromMilliseconds(bodyMs))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                        FillBehavior = FillBehavior.Stop
                    });
                }
            }
            else
            {
                _spritePrevImage.BeginAnimation(UIElement.OpacityProperty, null);
                _spritePrevImage.Opacity = 0.0;
                _spriteImage.BeginAnimation(UIElement.OpacityProperty, null);
                _spriteImage.Opacity = 1.0;
            }
            }
            catch
            {
                _spritePrevImage.Opacity = 0.0;
                _spriteImage.Opacity = 1.0;
            }
        }

        private void ApplyViewportForState(string stateName, bool adjustPosition)
        {
            bool isPeek = (stateName == "peek_left" || stateName == "peek_right");
            double basePeekH = (_activePack != null) ? _activePack.PeekHeight : 112.0;
            double baseSitH = (_activePack != null) ? _activePack.DefaultHeight : 192.0;

            double targetSpriteH = isPeek
                ? Math.Round(basePeekH * (_state.SpriteHeight / baseSitH))
                : _state.SpriteHeight;
            double targetSpriteW = Math.Round(targetSpriteH * AspectRatio());

            double oldSeatX = Left + _spriteOffsetX + _spriteWidth * SeatXRatio();
            double oldSeatY = Top + BubbleHeadroom + _spriteHeight * SeatYRatio();
            bool wasPeeking = _isCurrentlyPeeking;

            _isCurrentlyPeeking = isPeek;
            _spriteHeight = targetSpriteH;
            _spriteWidth = targetSpriteW;

            Height = _spriteHeight + BubbleHeadroom;
            Width = Math.Max(MinWindowWidth, _spriteWidth + 16);
            _spriteOffsetX = Math.Round((Width - _spriteWidth) / 2.0);

            _spriteContainer.Width = _spriteWidth;
            _spriteContainer.Height = _spriteHeight;
            _spriteContainer.RenderTransformOrigin = new System.Windows.Point(0.5, isPeek ? 0.5 : SeatYRatio());
            if (_wingViewbox != null)
            {
                _wingViewbox.Width = _spriteWidth;
                _wingViewbox.Height = _spriteHeight;
            }
            _spritePrevImage.Width = _spriteWidth;
            _spritePrevImage.Height = _spriteHeight;
            _spriteImage.Width = _spriteWidth;
            _spriteImage.Height = _spriteHeight;
            _bubbleBorder.Margin = new Thickness(6, 0, 6, _spriteHeight + 4);

            if (!adjustPosition || !IsLoaded) return;

            WinForms.Screen targetScreen = (isPeek && _dockTargetScreen != null) ? _dockTargetScreen : GetCurrentMonitorScreen();
            Rect wa = ScreenRectToDip(targetScreen.WorkingArea);
            if (stateName == "peek_left")
            {
                BeginAnimation(Window.TopProperty, null);
                Left = wa.Left - _spriteOffsetX;
                Top = wa.Bottom - Height;
                _dockTargetScreen = null;
                HideQuietBubbleImmediate();
            }
            else if (stateName == "peek_right")
            {
                BeginAnimation(Window.TopProperty, null);
                Left = wa.Right - _spriteWidth - _spriteOffsetX;
                Top = wa.Bottom - Height;
                _dockTargetScreen = null;
                HideQuietBubbleImmediate();
            }
            else if (wasPeeking && !isPeek)
            {
                if (!_isDragging && _hasPreDockPos)
                {
                    Left = _preDockLeft;
                    Top = _preDockTop;
                    ClampToScreenBounds();
                }
            }
            else
            {
                Left = oldSeatX - (_spriteOffsetX + _spriteWidth * SeatXRatio());
                if (_state.SeatMode == "taskbar-sit" && Math.Abs(oldSeatY - wa.Bottom) <= 8.0)
                {
                    Top = GetTaskbarSeatTop();
                }
                else if (_state.SeatMode == "above-taskbar" && Math.Abs((Top + Height) - wa.Bottom) <= 8.0)
                {
                    Top = GetTaskbarSeatTop();
                }
                else
                {
                    Top = oldSeatY - (BubbleHeadroom + _spriteHeight * SeatYRatio());
                }
                ClampToScreenBounds();
            }
        }

        private string _lastSpokenBubble = "";

        private void ShowQuietBubble(string explicitLine)
        {
            if (!_state.ShowClickBubble || _isCurrentlyPeeking) return;
            string line = explicitLine ?? PickNextQuietLine();
            _lastSpokenBubble = line ?? "";
            if (string.IsNullOrWhiteSpace(line)) return;
            _bubbleText.Text = line;
            FadeBubble(1.0, 140);
            _bubbleTimer.Stop();
            _bubbleTimer.Start();
        }

        private void HideQuietBubbleImmediate()
        {
            _bubbleTimer.Stop();
            _bubbleBorder.BeginAnimation(UIElement.OpacityProperty, null);
            _bubbleBorder.Opacity = 0.0;
        }

        private void FadeBubble(double toOpacity, int durationMs)
        {
            var anim = new DoubleAnimation(toOpacity, TimeSpan.FromMilliseconds(durationMs))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            _bubbleBorder.BeginAnimation(UIElement.OpacityProperty, anim);
        }

        private string PickNextQuietLine()
        {
            var lines = (_activePack != null && _activePack.QuietLines != null && _activePack.QuietLines.Length > 0)
                ? _activePack.QuietLines
                : new[] { "嗯，我在。" };
            if (lines.Length <= 1) return lines[0];
            int idx = _lastLineIndex;
            while (idx == _lastLineIndex) idx = _rng.Next(0, lines.Length);
            _lastLineIndex = idx;
            return lines[idx];
        }

        private void SetupContextMenu()
        {
            if (_trayMenu == null)
            {
                _trayMenu = new WinForms.ContextMenuStrip();
                _trayMenu.Opening += (s, e) => RebuildContextMenuItems(_trayMenu);
            }
        }

        private void SetupTrayIcon()
        {
            SetupContextMenu();
            _trayDrawingIcon = CreateTrayIcon();

            _trayIcon = new WinForms.NotifyIcon
            {
                Icon = _trayDrawingIcon ?? SystemIcons.Application,
                Text = GetTrayTooltip(),
                Visible = true,
                ContextMenuStrip = _trayMenu
            };

            _trayIcon.MouseClick += (s, e) =>
            {
                if (e.Button == WinForms.MouseButtons.Left)
                {
                    Dispatcher.BeginInvoke(new Action(ToggleTrayVisibility));
                }
            };
        }

        private string GetTrayTooltip()
        {
            string name = (_activePack != null) ? _activePack.Name : "Quiet DeskPet";
            string tip = name + "（左键显示/收起 · Ctrl+Alt+H）";
            return tip.Length > 63 ? tip.Substring(0, 63) : tip;
        }

        private void RefreshTrayIcon()
        {
            if (_trayIcon == null) return;
            _trayIcon.Text = GetTrayTooltip();
            var nextIcon = CreateTrayIcon();
            if (nextIcon != null)
            {
                var old = _trayDrawingIcon;
                _trayDrawingIcon = nextIcon;
                _trayIcon.Icon = nextIcon;
                if (old != null) old.Dispose();
            }
        }

        private void TryApplyWindowIcon()
        {
            try
            {
                string exePath = Assembly.GetExecutingAssembly().Location;
                if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath))
                {
                    using (var ico = System.Drawing.Icon.ExtractAssociatedIcon(exePath))
                    {
                        if (ico != null)
                        {
                            this.Icon = Imaging.CreateBitmapSourceFromHIcon(
                                ico.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                        }
                    }
                }
            }
            catch { }
        }

        private System.Drawing.Icon CreateTrayIcon()
        {
            if (_activePack == null) return null;
            try
            {
                if (!string.IsNullOrWhiteSpace(_activePack.PackDir))
                {
                    string icoPath = Path.Combine(_activePack.PackDir, "icon.ico");
                    if (File.Exists(icoPath))
                    {
                        return new System.Drawing.Icon(icoPath, 32, 32);
                    }
                }
                if (_activePack.IsEmbedded)
                {
                    string exePath = Assembly.GetExecutingAssembly().Location;
                    if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath))
                    {
                        var assoc = System.Drawing.Icon.ExtractAssociatedIcon(exePath);
                        if (assoc != null) return assoc;
                    }
                    return null;
                }

                string avatarPath = Path.Combine(_activePack.SpriteDir, "avatar.png");
                string idlePath = Path.Combine(_activePack.SpriteDir, "idle.png");
                bool useAvatar = File.Exists(avatarPath);
                string srcPath = useAvatar ? avatarPath : idlePath;
                if (!File.Exists(srcPath)) return null;

                using (var src = System.Drawing.Image.FromFile(srcPath))
                using (var bmp = new Bitmap(64, 64))
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.Clear(System.Drawing.Color.Transparent);

                    using (var gp = new GraphicsPath())
                    {
                        gp.AddEllipse(2, 2, 60, 60);
                        g.SetClip(gp);
                        g.FillEllipse(new SolidBrush(System.Drawing.Color.FromArgb(245, 240, 244, 250)), 2, 2, 60, 60);
                        if (useAvatar)
                        {
                            g.DrawImage(src, 2, 2, 60, 60);
                        }
                        else
                        {
                            int side = (int)(src.Width * 0.70);
                            int ox = (src.Width - side) / 2;
                            g.DrawImage(src, new Rectangle(2, 2, 60, 60), new Rectangle(ox, 16, side, side), GraphicsUnit.Pixel);
                        }
                    }

                    IntPtr hIcon = bmp.GetHicon();
                    try
                    {
                        using (var tmp = System.Drawing.Icon.FromHandle(hIcon))
                        {
                            return (System.Drawing.Icon)tmp.Clone();
                        }
                    }
                    finally
                    {
                        NativeMethods.DestroyIcon(hIcon);
                    }
                }
            }
            catch
            {
                return null;
            }
        }

        private void RebuildContextMenuItems(WinForms.ContextMenuStrip menu)
        {
            menu.Items.Clear();
            DiscoverCharacterPacks();

            if (_activePack != null)
            {
                string header = _activePack.Name + (string.IsNullOrWhiteSpace(_activePack.Subtitle) ? "" : (" · " + _activePack.Subtitle));
                var itemTitle = new WinForms.ToolStripMenuItem(header) { Enabled = false };
                itemTitle.Font = new System.Drawing.Font(itemTitle.Font, System.Drawing.FontStyle.Bold);
                menu.Items.Add(itemTitle);
            }

            if (_activePack != null && !string.IsNullOrWhiteSpace(_activePack.ActionUrl))
            {
                string actLabel = string.IsNullOrWhiteSpace(_activePack.ActionLabel) ? "打开关联窗口 (Ctrl+左键)" : _activePack.ActionLabel;
                var itemAct = new WinForms.ToolStripMenuItem(actLabel);
                itemAct.Click += (s, e) => Dispatcher.BeginInvoke(new Action(OpenConfiguredAction));
                menu.Items.Add(itemAct);
            }

            if (HasSingAudio())
            {
                string songTitle = GetSingAudioTitle();
                string musicLabel = _isMusicPlaying
                    ? ("♪ 停止唱歌《" + songTitle + "》")
                    : ("♪ 唱一首歌《" + songTitle + "》");
                var itemSing = new WinForms.ToolStripMenuItem(musicLabel);
                itemSing.Click += (s, e) => Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_isMusicPlaying)
                    {
                        StopMusic();
                        if (_timeline.Pin == "sing")
                        {
                            _timeline.HandleEvent("show", NowMs(), "idle");
                            RenderIfChanged();
                        }
                        ShowQuietBubble("♪ 歌声先停在这里啦。");
                    }
                    else
                    {
                        if (_state.HiddenToTray) ShowFromTray();
                        StartSingWithMusic(true);
                    }
                }));
                menu.Items.Add(itemSing);

                var audioMenu = new WinForms.ToolStripMenuItem("歌声设置");
                var itemMusicEnable = new WinForms.ToolStripMenuItem("唱歌动作时播放音乐") { Checked = _state.MusicEnabled };
                itemMusicEnable.Click += (s, e) => Dispatcher.BeginInvoke(new Action(() =>
                {
                    _state.MusicEnabled = !_state.MusicEnabled;
                    if (!_state.MusicEnabled) StopMusic();
                    SaveUserState();
                }));
                audioMenu.DropDownItems.Add(itemMusicEnable);

                var itemMusicLoop = new WinForms.ToolStripMenuItem("单曲循环") { Checked = _state.MusicLoop };
                itemMusicLoop.Click += (s, e) => Dispatcher.BeginInvoke(new Action(() =>
                {
                    _state.MusicLoop = !_state.MusicLoop;
                    SaveUserState();
                }));
                audioMenu.DropDownItems.Add(itemMusicLoop);
                audioMenu.DropDownItems.Add(new WinForms.ToolStripSeparator());

                foreach (double vol in new[] { 0.25, 0.45, 0.70, 1.0 })
                {
                    double v = vol;
                    int pct = (int)Math.Round(v * 100);
                    var subV = new WinForms.ToolStripMenuItem("音量 " + pct + "%" + (pct == 45 ? "（柔和）" : ""))
                    {
                        Checked = Math.Abs(_state.MusicVolume - v) < 0.04
                    };
                    subV.Click += (s, e) => Dispatcher.BeginInvoke(new Action(() =>
                    {
                        _state.MusicVolume = v;
                        if (_musicPlayer != null) _musicPlayer.Volume = ClampVolume(v);
                        SaveUserState();
                    }));
                    audioMenu.DropDownItems.Add(subV);
                }
                menu.Items.Add(audioMenu);
            }

            // Character pack switcher & Dual-Pet Tea Party Mode
            if (_packs.Count > 0)
            {
                if (_isCompanionWindow)
                {
                    var itemCloseCompanion = new WinForms.ToolStripMenuItem("☕ 结束双人茶会（收起" + (_activePack != null ? _activePack.Name : "同伴") + "）");
                    itemCloseCompanion.Click += (s, e) => Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (_primaryOwner != null) _primaryOwner.CloseTeaPartyPartner(true);
                    }));
                    menu.Items.Add(itemCloseCompanion);
                }
                else if (_packs.Count >= 2)
                {
                    if (_companionWindow != null)
                    {
                        string pName = (_companionWindow._activePack != null) ? _companionWindow._activePack.Name : "同伴";
                        var itemStopTea = new WinForms.ToolStripMenuItem("☕ 结束双人茶会（收起 " + pName + "）");
                        itemStopTea.Click += (s, e) => Dispatcher.BeginInvoke(new Action(() => CloseTeaPartyPartner(true)));
                        menu.Items.Add(itemStopTea);
                    }
                    else
                    {
                        var teaPartnerMenu = new WinForms.ToolStripMenuItem("☕ 开启双人茶会（同屏请出）");
                        foreach (var p in _packs)
                        {
                            if (_activePack != null && p.Id == _activePack.Id) continue;
                            CharacterConfig partnerPack = p;
                            var subP = new WinForms.ToolStripMenuItem("请出 " + partnerPack.Name + (string.IsNullOrWhiteSpace(partnerPack.Subtitle) ? "" : (" · " + partnerPack.Subtitle)));
                            subP.Click += (s, e) => Dispatcher.BeginInvoke(new Action(() => OpenTeaPartyPartner(partnerPack.Id, true)));
                            teaPartnerMenu.DropDownItems.Add(subP);
                        }
                        if (teaPartnerMenu.DropDownItems.Count > 0) menu.Items.Add(teaPartnerMenu);
                    }
                }

                var charMenu = new WinForms.ToolStripMenuItem("切换角色（characters/）");
                foreach (var p in _packs)
                {
                    CharacterConfig pack = p;
                    var sub = new WinForms.ToolStripMenuItem(pack.Name + (string.IsNullOrWhiteSpace(pack.Subtitle) ? "" : (" · " + pack.Subtitle)))
                    {
                        Checked = (_activePack != null && pack.Id == _activePack.Id)
                    };
                    sub.Click += (s, e) => Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (_state.HiddenToTray) ShowFromTray();
                        if (!_isCompanionWindow && _companionWindow != null &&
                            _companionWindow._activePack != null &&
                            string.Equals(_companionWindow._activePack.Id, pack.Id, StringComparison.OrdinalIgnoreCase))
                        {
                            CloseTeaPartyPartner(true);
                        }
                        LoadCharacterPack(pack, true);
                    }));
                    charMenu.DropDownItems.Add(sub);
                }
                menu.Items.Add(charMenu);
            }

            menu.Items.Add(new WinForms.ToolStripSeparator());

            // Permanent state pinning
            var pinMenu = new WinForms.ToolStripMenuItem("切换常驻状态");
            Action<string, string> addPin = (label, stateKey) =>
            {
                bool isChecked = (stateKey == "idle")
                    ? (string.IsNullOrEmpty(_timeline.Pin) && string.IsNullOrEmpty(_timeline.Edge))
                    : (_timeline.Pin == stateKey);
                var sub = new WinForms.ToolStripMenuItem(label) { Checked = isChecked };
                sub.Click += (s, e) => Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_state.HiddenToTray) ShowFromTray();
                    if (stateKey == "sing")
                    {
                        StartSingWithMusic(true);
                        return;
                    }
                    StopMusic();
                    if (stateKey == "idle") _timeline.HandleEvent("show", NowMs(), "idle");
                    else _timeline.HandleEvent("pin", NowMs(), stateKey);
                    RenderIfChanged();
                    if (stateKey == "reading") ShowReadingLine();
                    else if (stateKey == "tea") ShowTeaLine();
                    else if (stateKey == "moonlight") ShowActivityBubbleIfAny("moonlight");
                    else HideQuietBubbleImmediate();
                }));
                pinMenu.DropDownItems.Add(sub);
            };
            addPin("静坐（恢复自动陪伴）", "idle");
            foreach (var pKey in new[] { "companion", "reading", "moonlight", "bread", "feast", "poke", "tea", "sing", "pray", "doze" })
            {
                if (HasFrame(pKey)) addPin("固定" + _timeline.Specs[pKey].Label, pKey);
            }
            menu.Items.Add(pinMenu);

            // Edge peek
            var dockMenu = new WinForms.ToolStripMenuItem("贴边探头");
            if (HasFrame("peek_left"))
            {
                var subL = new WinForms.ToolStripMenuItem("收至左下角探头") { Checked = _timeline.Edge == "left" };
                subL.Click += (s, e) => Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_state.HiddenToTray) ShowFromTray();
                    SavePreDockIfSitting();
                    _timeline.HandleEvent("dock", NowMs(), "left");
                    RenderIfChanged();
                }));
                dockMenu.DropDownItems.Add(subL);
            }
            if (HasFrame("peek_right"))
            {
                var subR = new WinForms.ToolStripMenuItem("收至右下角探头") { Checked = _timeline.Edge == "right" };
                subR.Click += (s, e) => Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_state.HiddenToTray) ShowFromTray();
                    SavePreDockIfSitting();
                    _timeline.HandleEvent("dock", NowMs(), "right");
                    RenderIfChanged();
                }));
                dockMenu.DropDownItems.Add(subR);
            }
            if (!string.IsNullOrEmpty(_timeline.Edge))
            {
                var subRestore = new WinForms.ToolStripMenuItem("从贴边恢复原位");
                subRestore.Click += (s, e) => Dispatcher.BeginInvoke(new Action(() =>
                {
                    _timeline.HandleEvent("tap", NowMs(), null);
                    RenderIfChanged();
                }));
                dockMenu.DropDownItems.Add(subRestore);
            }
            if (dockMenu.DropDownItems.Count > 0) menu.Items.Add(dockMenu);

            // Action preview
            var previewMenu = new WinForms.ToolStripMenuItem("动作试看（当前角色已装帧）");
            foreach (var name in AllFrameNames)
            {
                if (!HasFrame(name)) continue;
                string frameKey = name;
                StateSpec spec = _timeline.Specs[frameKey];
                var sub = new WinForms.ToolStripMenuItem(spec.Label + " (" + frameKey + ")");
                sub.Click += (s, e) => Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_state.HiddenToTray) ShowFromTray();
                    if (frameKey == "sing")
                    {
                        StartSingWithMusic(true);
                        return;
                    }
                    StopMusic();
                    if (frameKey.StartsWith("peek_")) SavePreDockIfSitting();
                    _timeline.HandleEvent("show", NowMs(), frameKey);
                    RenderIfChanged();
                    if (frameKey == "reading" || frameKey == "reading_unveiled") ShowReadingLine();
                    else if (frameKey == "tea") ShowTeaLine();
                    else if (frameKey == "moonlight") ShowActivityBubbleIfAny("moonlight");
                }));
                previewMenu.DropDownItems.Add(sub);
            }
            menu.Items.Add(previewMenu);

            if (HasFrame("reading") && HasFrame("reading_unveiled"))
            {
                var eyeStyleMenu = new WinForms.ToolStripMenuItem("抱木偶睁眼样式");
                var subVeiled = new WinForms.ToolStripMenuItem("戴眼罩睁眼") { Checked = !_state.UnveiledOpenEyes };
                subVeiled.Click += (s, e) => Dispatcher.BeginInvoke(new Action(() =>
                {
                    _state.UnveiledOpenEyes = false;
                    SaveUserState();
                    if (_state.HiddenToTray) ShowFromTray();
                    StopMusic();
                    _timeline.HandleEvent("pin", NowMs(), "reading");
                    RenderIfChanged();
                    ShowReadingLine();
                }));
                eyeStyleMenu.DropDownItems.Add(subVeiled);

                var subUnveiled = new WinForms.ToolStripMenuItem("摘眼罩偷偷睁眼") { Checked = _state.UnveiledOpenEyes };
                subUnveiled.Click += (s, e) => Dispatcher.BeginInvoke(new Action(() =>
                {
                    _state.UnveiledOpenEyes = true;
                    SaveUserState();
                    if (_state.HiddenToTray) ShowFromTray();
                    StopMusic();
                    _timeline.HandleEvent("pin", NowMs(), "reading");
                    RenderIfChanged();
                    ShowReadingLine();
                }));
                eyeStyleMenu.DropDownItems.Add(subUnveiled);
                menu.Items.Add(eyeStyleMenu);
            }

            var actMenu = new WinForms.ToolStripMenuItem("活动感知（纯本地）");
            var actStatus = new WinForms.ToolStripMenuItem("当前识别：" + _currentActivityLabel) { Enabled = false };
            actMenu.DropDownItems.Add(actStatus);
            actMenu.DropDownItems.Add(new WinForms.ToolStripSeparator());

            var itemActEnable = new WinForms.ToolStripMenuItem("根据游戏/文档/视频自动回应（不联网不截屏）") { Checked = _state.ActivityAware };
            itemActEnable.Click += (s, e) => Dispatcher.BeginInvoke(new Action(() =>
            {
                _state.ActivityAware = !_state.ActivityAware;
                SaveUserState();
            }));
            actMenu.DropDownItems.Add(itemActEnable);

            var itemFsDim = new WinForms.ToolStripMenuItem("全屏游戏/视频时自动半透明回避") { Checked = _state.FullscreenAutoDim };
            itemFsDim.Click += (s, e) => Dispatcher.BeginInvoke(new Action(() =>
            {
                _state.FullscreenAutoDim = !_state.FullscreenAutoDim;
                if (!_state.FullscreenAutoDim && _isFullscreenDimmed)
                {
                    _isFullscreenDimmed = false;
                    Opacity = ClampOpacity(_state.Opacity);
                }
                SaveUserState();
            }));
            actMenu.DropDownItems.Add(itemFsDim);
            menu.Items.Add(actMenu);

            menu.Items.Add(new WinForms.ToolStripSeparator());

            var itemReduced = new WinForms.ToolStripMenuItem("减少动态效果") { Checked = _state.ReducedMotion };
            itemReduced.Click += (s, e) => Dispatcher.BeginInvoke(new Action(() =>
            {
                _state.ReducedMotion = !_state.ReducedMotion;
                SyncTimelineFlags();
                if (_state.ReducedMotion) _spriteTilt.Angle = 0;
                SaveUserState();
                _renderedState = "";
                RenderIfChanged();
            }));
            menu.Items.Add(itemReduced);

            if (_activeWings.Count > 0)
            {
                var itemWings = new WinForms.ToolStripMenuItem("羽翼抖动效果（点击 / 切动作随机）")
                {
                    Checked = _state.WingAnimation,
                    Enabled = !_state.ReducedMotion
                };
                itemWings.Click += (s, e) => Dispatcher.BeginInvoke(new Action(() =>
                {
                    _state.WingAnimation = !_state.WingAnimation;
                    SaveUserState();
                    _renderedState = "";
                    RenderIfChanged();
                    if (_state.WingAnimation && !_state.ReducedMotion) TriggerWingBurst(10.5, 560.0);
                }));
                menu.Items.Add(itemWings);
            }

            var itemBubble = new WinForms.ToolStripMenuItem("点击轻语气泡（仅点击时出现）") { Checked = _state.ShowClickBubble };
            itemBubble.Click += (s, e) => Dispatcher.BeginInvoke(new Action(() =>
            {
                _state.ShowClickBubble = !_state.ShowClickBubble;
                if (!_state.ShowClickBubble) HideQuietBubbleImmediate();
                SaveUserState();
            }));
            menu.Items.Add(itemBubble);

            var itemAutoBlink = new WinForms.ToolStripMenuItem("自动眨眼（随机 6–11 秒）")
            {
                Checked = _state.AutoBlink,
                Enabled = !_state.ReducedMotion && HasFrame("blink")
            };
            itemAutoBlink.Click += (s, e) => Dispatcher.BeginInvoke(new Action(() =>
            {
                _state.AutoBlink = !_state.AutoBlink;
                SyncTimelineFlags();
                SaveUserState();
            }));
            menu.Items.Add(itemAutoBlink);

            var itemAutoIdle = new WinForms.ToolStripMenuItem("闲置自动陪伴时间线") { Checked = _state.AutoIdleCompanionship };
            itemAutoIdle.Click += (s, e) => Dispatcher.BeginInvoke(new Action(() =>
            {
                _state.AutoIdleCompanionship = !_state.AutoIdleCompanionship;
                SyncTimelineFlags();
                SaveUserState();
                RenderIfChanged();
            }));
            menu.Items.Add(itemAutoIdle);

            var itemDragTilt = new WinForms.ToolStripMenuItem("拖拽微倾手感")
            {
                Checked = _state.DragTilt,
                Enabled = !_state.ReducedMotion
            };
            itemDragTilt.Click += (s, e) => Dispatcher.BeginInvoke(new Action(() =>
            {
                _state.DragTilt = !_state.DragTilt;
                if (!_state.DragTilt) _spriteTilt.Angle = 0;
                SaveUserState();
            }));
            menu.Items.Add(itemDragTilt);

            menu.Items.Add(new WinForms.ToolStripSeparator());

            var sizeMenu = new WinForms.ToolStripMenuItem("显示高度");
            foreach (int h in HeightPresets)
            {
                int val = h;
                var sub = new WinForms.ToolStripMenuItem(val + " px" + (val == (_activePack != null ? _activePack.DefaultHeight : 192) ? "（推荐）" : ""))
                {
                    Checked = _state.SpriteHeight == val
                };
                sub.Click += (s, e) => Dispatcher.BeginInvoke(new Action(() =>
                {
                    _state.SpriteHeight = val;
                    ApplyViewportForState(_renderedState, true);
                    if (!_isCurrentlyPeeking)
                    {
                        _state.Left = Left;
                        _state.Top = Top;
                    }
                    SaveUserState();
                }));
                sizeMenu.DropDownItems.Add(sub);
            }
            menu.Items.Add(sizeMenu);

            var opacityMenu = new WinForms.ToolStripMenuItem(_isFullscreenDimmed ? "透明度（当前全屏回避 30%）" : "透明度");
            if (_isFullscreenDimmed)
            {
                var itemRestoreOp = new WinForms.ToolStripMenuItem("立即恢复不透明并关闭自动半透明");
                itemRestoreOp.Click += (s, e) => Dispatcher.BeginInvoke(new Action(() =>
                {
                    _state.FullscreenAutoDim = false;
                    _isFullscreenDimmed = false;
                    Opacity = ClampOpacity(_state.Opacity);
                    SaveUserState();
                }));
                opacityMenu.DropDownItems.Add(itemRestoreOp);
                opacityMenu.DropDownItems.Add(new WinForms.ToolStripSeparator());
            }
            foreach (double op in new[] { 1.0, 0.9, 0.8 })
            {
                double val = op;
                int pct = (int)Math.Round(val * 100);
                var sub = new WinForms.ToolStripMenuItem(pct + "%" + (pct == 100 ? "（不透明）" : ""))
                {
                    Checked = Math.Abs(_state.Opacity - val) < 0.02
                };
                sub.Click += (s, e) => Dispatcher.BeginInvoke(new Action(() =>
                {
                    _state.Opacity = val;
                    _isFullscreenDimmed = false;
                    Opacity = val;
                    SaveUserState();
                }));
                opacityMenu.DropDownItems.Add(sub);
            }
            opacityMenu.DropDownItems.Add(new WinForms.ToolStripSeparator());
            var itemOpAutoDim = new WinForms.ToolStripMenuItem("全屏游戏/视频时自动半透明回避") { Checked = _state.FullscreenAutoDim };
            itemOpAutoDim.Click += (s, e) => Dispatcher.BeginInvoke(new Action(() =>
            {
                _state.FullscreenAutoDim = !_state.FullscreenAutoDim;
                if (!_state.FullscreenAutoDim && _isFullscreenDimmed)
                {
                    _isFullscreenDimmed = false;
                    Opacity = ClampOpacity(_state.Opacity);
                }
                SaveUserState();
            }));
            opacityMenu.DropDownItems.Add(itemOpAutoDim);
            menu.Items.Add(opacityMenu);

            var seatMenu = new WinForms.ToolStripMenuItem("任务栏落位方式");
            var seatSit = new WinForms.ToolStripMenuItem("坐任务栏上沿（脚自然垂下）") { Checked = _state.SeatMode == "taskbar-sit" };
            seatSit.Click += (s, e) => Dispatcher.BeginInvoke(new Action(() =>
            {
                _state.SeatMode = "taskbar-sit";
                if (!string.IsNullOrEmpty(_timeline.Edge)) { _timeline.HandleEvent("tap", NowMs(), null); RenderIfChanged(); }
                SnapToTaskbarSeat(true, true);
            }));
            seatMenu.DropDownItems.Add(seatSit);

            var seatAbove = new WinForms.ToolStripMenuItem("脚尖贴任务栏上沿（不遮任务栏）") { Checked = _state.SeatMode == "above-taskbar" };
            seatAbove.Click += (s, e) => Dispatcher.BeginInvoke(new Action(() =>
            {
                _state.SeatMode = "above-taskbar";
                if (!string.IsNullOrEmpty(_timeline.Edge)) { _timeline.HandleEvent("tap", NowMs(), null); RenderIfChanged(); }
                SnapToTaskbarSeat(true, true);
            }));
            seatMenu.DropDownItems.Add(seatAbove);
            menu.Items.Add(seatMenu);

            var itemReset = new WinForms.ToolStripMenuItem("回到主屏右下默认坐位");
            itemReset.Click += (s, e) => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_state.HiddenToTray) ShowFromTray();
                _timeline.Reset(NowMs());
                RenderIfChanged();
                PositionToDefaultTaskbarSeat();
                SaveUserState();
            }));
            menu.Items.Add(itemReset);

            if (WinForms.Screen.AllScreens.Length > 1)
            {
                var itemNextScreen = new WinForms.ToolStripMenuItem("移动到下一块屏幕");
                itemNextScreen.Click += (s, e) => Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_state.HiddenToTray) ShowFromTray();
                    MoveToNextMonitor();
                }));
                menu.Items.Add(itemNextScreen);
            }

            var itemTopmost = new WinForms.ToolStripMenuItem("始终置顶") { Checked = _state.Topmost };
            itemTopmost.Click += (s, e) => Dispatcher.BeginInvoke(new Action(() =>
            {
                _state.Topmost = !_state.Topmost;
                Topmost = _state.Topmost;
                SaveUserState();
            }));
            menu.Items.Add(itemTopmost);

            menu.Items.Add(new WinForms.ToolStripSeparator());

            var itemShowHide = new WinForms.ToolStripMenuItem(_state.HiddenToTray ? "回到桌面 (Ctrl+Alt+H)" : "收起到托盘 (Ctrl+Alt+H)");
            itemShowHide.Click += (s, e) => Dispatcher.BeginInvoke(new Action(ToggleTrayVisibility));
            menu.Items.Add(itemShowHide);

            var itemExit = new WinForms.ToolStripMenuItem("退出桌宠");
            itemExit.Click += (s, e) => Dispatcher.BeginInvoke(new Action(ExitApplication));
            menu.Items.Add(itemExit);
        }

        private void OpenConfiguredAction()
        {
            if (_activePack == null || string.IsNullOrWhiteSpace(_activePack.ActionUrl)) return;
            try
            {
                Process.Start(new ProcessStartInfo(_activePack.ActionUrl.Trim()) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show("无法打开链接：" + ex.Message, "Quiet DeskPet", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            var helper = new WindowInteropHelper(this);
            IntPtr hwnd = helper.Handle;

            int exStyle = NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE);
            NativeMethods.SetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE, exStyle | NativeMethods.WS_EX_TOOLWINDOW);

            _hwndSource = HwndSource.FromHwnd(hwnd);
            if (_hwndSource != null)
            {
                _hwndSource.AddHook(WndProc);
                if (!_isCompanionWindow)
                {
                    _hotkeyRegistered = NativeMethods.RegisterHotKey(
                        hwnd,
                        NativeMethods.HOTKEY_ID_TOGGLE,
                        NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT,
                        (uint)WinForms.Keys.H);
                }
            }
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (_state.Left <= -9000 || _state.Top <= -9000)
            {
                PositionToDefaultTaskbarSeat();
                SaveUserState();
            }
            else
            {
                Left = _state.Left;
                Top = _state.Top;
                ClampToScreenBounds();
            }

            if (_state.HiddenToTray) Hide();
            else RenderIfChanged();

            // Auto-restore saved Tea Party partner on primary window startup
            if (!_isCompanionWindow && !string.IsNullOrWhiteSpace(_state.TeaPartyPartnerId))
            {
                string pid = _state.TeaPartyPartnerId;
                Dispatcher.BeginInvoke(new Action(() => OpenTeaPartyPartner(pid, false)));
            }
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == NativeMethods.WM_HOTKEY && wParam.ToInt32() == NativeMethods.HOTKEY_ID_TOGGLE)
            {
                ToggleTrayVisibility();
                handled = true;
                return IntPtr.Zero;
            }

            if (msg == NativeMethods.WM_NCHITTEST)
            {
                if (_isDragging)
                {
                    handled = true;
                    return (IntPtr)NativeMethods.HTCLIENT;
                }

                AlphaMask mask = _currentMask;
                if (mask != null && mask.Width > 0 && mask.Height > 0 && _spriteWidth > 0 && _spriteHeight > 0)
                {
                    try
                    {
                        int sx = (short)(lParam.ToInt64() & 0xFFFF);
                        int sy = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
                        System.Windows.Point pt = PointFromScreen(new System.Windows.Point(sx, sy));

                        double localX = pt.X - _spriteOffsetX;
                        double localY = pt.Y - BubbleHeadroom;
                        if (localX < 0 || localX >= _spriteWidth || localY < 0 || localY >= _spriteHeight)
                        {
                            handled = true;
                            return (IntPtr)NativeMethods.HTTRANSPARENT;
                        }

                        int mx = (int)Math.Floor((localX / _spriteWidth) * mask.Width);
                        int my = (int)Math.Floor((localY / _spriteHeight) * mask.Height);
                        if (mx < 0 || mx >= mask.Width || my < 0 || my >= mask.Height)
                        {
                            handled = true;
                            return (IntPtr)NativeMethods.HTTRANSPARENT;
                        }

                        byte alpha = mask.Alpha[my * mask.Width + mx];
                        handled = true;
                        return (IntPtr)(alpha >= AlphaHitThreshold ? NativeMethods.HTCLIENT : NativeMethods.HTTRANSPARENT);
                    }
                    catch { }
                }
            }

            return IntPtr.Zero;
        }

        private void SavePreDockIfSitting()
        {
            if (!_isCurrentlyPeeking)
            {
                _preDockLeft = Left;
                _preDockTop = Top;
                _hasPreDockPos = true;
            }
        }

        private System.Windows.Point GetCursorScreenPhysical()
        {
            NativeMethods.POINT pt;
            if (NativeMethods.GetCursorPos(out pt)) return new System.Windows.Point(pt.X, pt.Y);
            var wf = WinForms.Cursor.Position;
            return new System.Windows.Point(wf.X, wf.Y);
        }

        private void OnSpriteMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control &&
                _activePack != null && !string.IsNullOrWhiteSpace(_activePack.ActionUrl))
            {
                OpenConfiguredAction();
                e.Handled = true;
                return;
            }

            BeginAnimation(Window.TopProperty, null);

            _isPointerDown = true;
            _isDragging = false;
            _dragStartedFromPeek = _isCurrentlyPeeking;
            _dragStartScreen = GetCursorScreenPhysical();
            _windowStartLeft = Left;
            _windowStartTop = Top;
            _lastDragDipX = 0;
            _currentTiltAngle = 0;
            _spriteImage.CaptureMouse();
            e.Handled = true;
        }

        private void OnSpriteMouseMove(object sender, MouseEventArgs e)
        {
            if (!_isPointerDown) return;

            System.Windows.Point currentScreen = GetCursorScreenPhysical();
            double dx = currentScreen.X - _dragStartScreen.X;
            double dy = currentScreen.Y - _dragStartScreen.Y;

            double scaleX, scaleY;
            GetDpiScale(out scaleX, out scaleY);
            double dipDx = dx / scaleX;
            double dipDy = dy / scaleY;

            if (!_isDragging && Math.Sqrt(dipDx * dipDx + dipDy * dipDy) >= DragThreshold)
            {
                _isDragging = true;
                if (!_dragStartedFromPeek)
                {
                    _preDockLeft = _windowStartLeft;
                    _preDockTop = _windowStartTop;
                    _hasPreDockPos = true;
                }
                HideQuietBubbleImmediate();
                _timeline.HandleEvent("drag", NowMs(), null);
                _timeline.Edge = null;
                TriggerWingBurst(8.0, 420.0);
                RenderIfChanged();
            }

            if (_isDragging)
            {
                Left = _windowStartLeft + dipDx;
                Top = _windowStartTop + dipDy;

                WinForms.Screen hintScreen;
                string hintSide = DetectDragDockSide(currentScreen, out hintScreen);
                if (hintSide != _dragDockHintSide)
                {
                    _dragDockHintSide = hintSide;
                    if (hintSide != null)
                    {
                        ShowQuietBubble(hintSide == "left" ? "松手收至左侧探头" : "松手收至右侧探头");
                    }
                    else
                    {
                        HideQuietBubbleImmediate();
                    }
                }

                if (_state.DragTilt && !_state.ReducedMotion)
                {
                    double vx = dipDx - _lastDragDipX;
                    _lastDragDipX = dipDx;
                    double targetAngle = Math.Max(-4.2, Math.Min(4.2, -vx * 0.28));
                    _currentTiltAngle = _currentTiltAngle * 0.72 + targetAngle * 0.28;
                    _spriteTilt.BeginAnimation(RotateTransform.AngleProperty, null);
                    _spriteTilt.Angle = _currentTiltAngle;
                }
            }
        }

        private void OnSpriteMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_spriteImage.IsMouseCaptured) _spriteImage.ReleaseMouseCapture();

            bool wasDragging = _isDragging;
            _isPointerDown = false;
            _isDragging = false;

            if (wasDragging)
            {
                FinishDrag(false);
            }
            else
            {
                if (_isMusicPlaying)
                {
                    StopMusic();
                    _timeline.Reset(NowMs());
                    _timeline.PlayIfAvailable(new[] { "smile" }, NowMs());
                    TriggerWingBurst(10.5, 560.0);
                    RenderIfChanged();
                    ShowQuietBubble("♪ 歌声先停在这里啦。");
                    e.Handled = true;
                    return;
                }

                string beforeTap = _timeline.Active(NowMs());
                string afterTap = _timeline.HandleEvent("tap", NowMs(), null);
                TriggerWingBurst(10.5, 560.0);
                if (afterTap == "sing" && _state.MusicEnabled && HasSingAudio())
                {
                    StartSingWithMusic(true);
                    e.Handled = true;
                    return;
                }
                RenderIfChanged();

                if (beforeTap == "peek_left" || beforeTap == "peek_right")
                {
                    _state.Left = Left;
                    _state.Top = Top;
                    SaveUserState();
                }
                else if (beforeTap == "doze" || beforeTap == "sleepy")
                {
                    string wakeLine = (_activePack != null && !string.IsNullOrWhiteSpace(_activePack.WakeLine))
                        ? _activePack.WakeLine : "嗯，我在。";
                    ShowQuietBubble(wakeLine);
                }
                else if (afterTap == "reading")
                {
                    ShowReadingLine();
                    NotifyPartnerEvent("reading");
                }
                else if (afterTap == "tea")
                {
                    ShowTeaLine();
                    NotifyPartnerEvent("tea");
                }
                else if (afterTap == "moonlight")
                {
                    ShowActivityBubbleIfAny("moonlight");
                    NotifyPartnerEvent("praise");
                }
                else if (afterTap == "bread")
                {
                    ShowActivityBubbleIfAny("idle_bread");
                    NotifyPartnerEvent("tea");
                }
                else if (afterTap != "sip")
                {
                    ShowQuietBubble(null);
                    NotifyPartnerEvent("tap");
                }
            }
            e.Handled = true;
        }

        private void OnSpriteLostMouseCapture(object sender, MouseEventArgs e)
        {
            if (_isDragging)
            {
                _isPointerDown = false;
                _isDragging = false;
                FinishDrag(true);
            }
            else
            {
                _isPointerDown = false;
            }
        }

        private string DetectDragDockSide(System.Windows.Point cursorPhysical, out WinForms.Screen curScreen)
        {
            curScreen = WinForms.Screen.FromPoint(new System.Drawing.Point(
                (int)Math.Round(cursorPhysical.X),
                (int)Math.Round(cursorPhysical.Y)));
            Rect wa = ScreenRectToDip(curScreen.WorkingArea);
            double spriteLeftScreen = Left + _spriteOffsetX;
            double spriteRightScreen = spriteLeftScreen + _spriteWidth;

            bool nearLeft = (spriteLeftScreen <= wa.Left + DockEdgeThreshold) ||
                            (cursorPhysical.X <= curScreen.WorkingArea.Left + CursorEdgePhysicalThreshold);
            bool nearRight = (spriteRightScreen >= wa.Right - DockEdgeThreshold) ||
                             (cursorPhysical.X >= curScreen.WorkingArea.Right - CursorEdgePhysicalThreshold);

            if (nearLeft && HasFrame("peek_left") && !HasAdjacentMonitorOnSide(curScreen, true))
            {
                return "left";
            }
            if (nearRight && HasFrame("peek_right") && !HasAdjacentMonitorOnSide(curScreen, false))
            {
                return "right";
            }
            return null;
        }

        private void FinishDrag(bool cancelled)
        {
            _dragDockHintSide = null;
            if (Math.Abs(_spriteTilt.Angle) > 0.05)
            {
                var resetTilt = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(160))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                _spriteTilt.BeginAnimation(RotateTransform.AngleProperty, resetTilt);
            }
            _currentTiltAngle = 0;

            if (cancelled)
            {
                _timeline.HandleEvent("cancel", NowMs(), null);
                RenderIfChanged();
                ClampToScreenBounds();
                return;
            }

            System.Windows.Point cursorPhysical = GetCursorScreenPhysical();
            WinForms.Screen curScreen;
            string dockSide = DetectDragDockSide(cursorPhysical, out curScreen);

            if (dockSide != null)
            {
                StopMusic();
                _dockTargetScreen = curScreen;
                _timeline.HandleEvent("drop", NowMs(), dockSide);
                RenderIfChanged();
                return;
            }

            bool keepSinging = _isMusicPlaying && HasFrame("sing");
            _timeline.HandleEvent("drop", NowMs(), null);
            if (keepSinging) _timeline.HandleEvent("pin", NowMs(), "sing");
            RenderIfChanged();

            double targetTop = GetTaskbarSeatTop();
            if (Math.Abs(Top - targetTop) <= TaskbarSnapThreshold)
            {
                AnimateWindowTop(targetTop);
                _state.Top = targetTop;
            }
            else
            {
                ClampToScreenBounds();
                _state.Top = Top;
            }

            ClampHorizontal();
            _state.Left = Left;
            SaveUserState();
            CheckProximitySnuggleAfterDrop();
        }

        private void AnimateWindowTop(double targetTop)
        {
            if (_state.ReducedMotion)
            {
                Top = targetTop;
                return;
            }
            var anim = new DoubleAnimation(Top, targetTop, TimeSpan.FromMilliseconds(140))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            };
            anim.Completed += (s, e) => { Top = targetTop; };
            BeginAnimation(Window.TopProperty, anim);
        }

        private void OnSpriteMouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            SetupContextMenu();
            var pos = WinForms.Cursor.Position;
            if (_trayMenu != null) _trayMenu.Show(pos);
            e.Handled = true;
        }

        private void GetDpiScale(out double scaleX, out double scaleY)
        {
            try
            {
                PresentationSource src = PresentationSource.FromVisual(this);
                if (src != null && src.CompositionTarget != null)
                {
                    System.Windows.Media.Matrix toDev = src.CompositionTarget.TransformToDevice;
                    scaleX = toDev.M11;
                    scaleY = toDev.M22;
                    if (scaleX > 0.1 && scaleY > 0.1) return;
                }
            }
            catch { }

            try
            {
                using (var g = Graphics.FromHwnd(IntPtr.Zero))
                {
                    scaleX = g.DpiX / 96.0;
                    scaleY = g.DpiY / 96.0;
                    if (scaleX > 0.1 && scaleY > 0.1) return;
                }
            }
            catch { }

            scaleX = 1.0;
            scaleY = 1.0;
        }

        private Rect ScreenRectToDip(System.Drawing.Rectangle r)
        {
            double sx, sy;
            GetDpiScale(out sx, out sy);
            return new Rect(r.Left / sx, r.Top / sy, r.Width / sx, r.Height / sy);
        }

        private WinForms.Screen GetCurrentMonitorScreen()
        {
            try
            {
                double sx, sy;
                GetDpiScale(out sx, out sy);
                double cx = (Left + _spriteOffsetX + _spriteWidth / 2.0) * sx;
                double cy = (Top + BubbleHeadroom + _spriteHeight / 2.0) * sy;
                return WinForms.Screen.FromPoint(new System.Drawing.Point((int)Math.Round(cx), (int)Math.Round(cy)));
            }
            catch
            {
                return WinForms.Screen.PrimaryScreen;
            }
        }

        private static bool HasAdjacentMonitorOnSide(WinForms.Screen current, bool checkLeft)
        {
            var cur = current.Bounds;
            foreach (var other in WinForms.Screen.AllScreens)
            {
                if (other.DeviceName == current.DeviceName) continue;
                var b = other.Bounds;
                bool verticalOverlap = (b.Top < cur.Bottom && b.Bottom > cur.Top);
                if (!verticalOverlap) continue;
                if (checkLeft && b.Right <= cur.Left + 8 && b.Right >= cur.Left - 80) return true;
                if (!checkLeft && b.Left >= cur.Right - 8 && b.Left <= cur.Right + 80) return true;
            }
            return false;
        }

        private Rect GetCurrentMonitorWorkAreaDip()
        {
            return ScreenRectToDip(GetCurrentMonitorScreen().WorkingArea);
        }

        private Rect GetCurrentMonitorBoundsDip()
        {
            return ScreenRectToDip(GetCurrentMonitorScreen().Bounds);
        }

        private void MoveToNextMonitor()
        {
            var screens = WinForms.Screen.AllScreens;
            if (screens == null || screens.Length <= 1) return;

            var current = GetCurrentMonitorScreen();
            int idx = 0;
            for (int i = 0; i < screens.Length; i++)
            {
                if (screens[i].DeviceName == current.DeviceName)
                {
                    idx = (i + 1) % screens.Length;
                    break;
                }
            }

            _timeline.Reset(NowMs());
            RenderIfChanged();

            Rect wa = ScreenRectToDip(screens[idx].WorkingArea);
            BeginAnimation(Window.TopProperty, null);
            Left = wa.Right - _spriteWidth - _spriteOffsetX - 36;
            Top = (_state.SeatMode == "above-taskbar")
                ? (wa.Bottom - Height)
                : (wa.Bottom - BubbleHeadroom - Math.Round(_spriteHeight * SeatYRatio()));
            _state.Left = Left;
            _state.Top = Top;
            SaveUserState();
        }

        private double GetTaskbarSeatTop()
        {
            Rect wa = GetCurrentMonitorWorkAreaDip();
            if (_state.SeatMode == "above-taskbar") return wa.Bottom - Height;
            return wa.Bottom - BubbleHeadroom - Math.Round(_spriteHeight * SeatYRatio());
        }

        private void SnapToTaskbarSeat(bool save, bool animate)
        {
            double targetTop = GetTaskbarSeatTop();
            if (animate && IsLoaded)
            {
                AnimateWindowTop(targetTop);
                _state.Top = targetTop;
            }
            else
            {
                Top = targetTop;
                _state.Top = Top;
            }
            ClampHorizontal();
            _state.Left = Left;
            if (save) SaveUserState();
        }

        private void PositionToDefaultTaskbarSeat()
        {
            Rect wa = SystemParameters.WorkArea;
            Left = wa.Right - _spriteWidth - _spriteOffsetX - 36;
            Top = (_state.SeatMode == "above-taskbar")
                ? (wa.Bottom - Height)
                : (wa.Bottom - BubbleHeadroom - Math.Round(_spriteHeight * SeatYRatio()));
            ClampToScreenBounds();
            _state.Left = Left;
            _state.Top = Top;
        }

        private void ClampHorizontal()
        {
            Rect wa = GetCurrentMonitorWorkAreaDip();
            double minLeft = wa.Left - _spriteOffsetX;
            double maxLeft = Math.Max(minLeft, wa.Right - _spriteWidth - _spriteOffsetX);
            if (Left < minLeft) Left = minLeft;
            if (Left > maxLeft) Left = maxLeft;
        }

        private void ClampToScreenBounds()
        {
            ClampHorizontal();
            Rect wa = GetCurrentMonitorWorkAreaDip();
            Rect bounds = GetCurrentMonitorBoundsDip();
            double screenBottom = Math.Max(wa.Bottom, bounds.Bottom);
            double minTop = wa.Top - BubbleHeadroom;
            double maxTop = (_state.SeatMode == "above-taskbar" || _isCurrentlyPeeking)
                ? Math.Max(minTop, wa.Bottom - Height)
                : Math.Max(minTop, screenBottom - Height + 8);

            if (Top < minTop) Top = minTop;
            if (Top > maxTop) Top = maxTop;
        }

        public void ToggleTrayVisibility()
        {
            if (_state.HiddenToTray || !IsVisible) ShowFromTray();
            else HideToTray(false);
        }

        public void ShowFromTray()
        {
            _state.HiddenToTray = false;
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            _timeline.Reset(NowMs());
            _timeline.PlayIfAvailable(new[] { "wave" }, NowMs());
            RenderIfChanged();
            ClampToScreenBounds();
            Topmost = _state.Topmost;
            Activate();
            SaveUserState();
            if (!_isCompanionWindow && _companionWindow != null)
            {
                _companionWindow.ShowFromTray();
            }
        }

        private void HideToTray(bool showBalloonHint)
        {
            StopMusic();
            _state.HiddenToTray = true;
            HideQuietBubbleImmediate();
            Hide();
            SaveUserState();
            if (!_isCompanionWindow && _companionWindow != null)
            {
                _companionWindow.HideToTray(false);
            }

            if (showBalloonHint && _trayIcon != null)
            {
                string name = (_activePack != null) ? _activePack.Name : "桌宠";
                _trayIcon.BalloonTipTitle = name + "已收起到托盘";
                _trayIcon.BalloonTipText = "按 Ctrl+Alt+H 或点击右下角托盘图标即可找回。";
                _trayIcon.ShowBalloonTip(2000);
            }
        }

        private PetWindow GetPartnerWindow()
        {
            return _isCompanionWindow ? _primaryOwner : _companionWindow;
        }

        private void OpenTeaPartyPartner(string partnerId, bool saveState)
        {
            if (_isCompanionWindow || string.IsNullOrWhiteSpace(partnerId)) return;
            DiscoverCharacterPacks();
            CharacterConfig found = null;
            foreach (var p in _packs)
            {
                if (string.Equals(p.Id, partnerId, StringComparison.OrdinalIgnoreCase))
                {
                    found = p;
                    break;
                }
            }
            if (found == null) return;
            if (_activePack != null && string.Equals(_activePack.Id, found.Id, StringComparison.OrdinalIgnoreCase)) return;

            CloseTeaPartyPartner(false);
            try
            {
                var partner = new PetWindow(_appDir, found.Id, this);
                partner._state.SpriteHeight = _state.SpriteHeight;
                partner._state.Opacity = _state.Opacity;
                partner._state.Topmost = _state.Topmost;
                partner.ApplyViewportForState("idle", false);

                // Place Sandrone/partner face-to-face neatly beside primary pet on the same taskbar!
                Rect wa = GetCurrentMonitorWorkAreaDip();
                double seatTop = partner.GetTaskbarSeatTop();
                double gap = Math.Max(12.0, _spriteWidth * 0.14);
                double rightCandidate = Left + _spriteWidth + gap;
                double leftCandidate = Left - partner._spriteWidth - gap;
                if (rightCandidate + partner._spriteWidth <= wa.Right - 8)
                {
                    partner._state.Left = rightCandidate;
                }
                else
                {
                    partner._state.Left = Math.Max(wa.Left + 8, leftCandidate);
                }
                partner._state.Top = seatTop;
                partner.Left = partner._state.Left;
                partner.Top = partner._state.Top;

                _companionWindow = partner;
                if (saveState)
                {
                    _state.TeaPartyPartnerId = found.Id;
                    SaveUserState();
                }

                if (!_state.HiddenToTray)
                {
                    partner.Show();
                    partner.TriggerWingBurst(12.0, 2000.0);
                    string greet = !string.IsNullOrWhiteSpace(found.WakeLine) ? found.WakeLine : (found.Name + "来陪你开茶会啦。");
                    partner.ShowQuietBubble(greet);
                }
            }
            catch { }
        }

        public void CloseTeaPartyPartner(bool saveState)
        {
            if (_companionWindow != null)
            {
                var c = _companionWindow;
                _companionWindow = null;
                try
                {
                    c._isClosingForExit = true;
                    c.Close();
                }
                catch { }
            }
            if (saveState)
            {
                _state.TeaPartyPartnerId = "";
                SaveUserState();
            }
        }

        private static string GetPlushieHugStateForPack(string packId)
        {
            if (string.Equals(packId, "columbina", StringComparison.OrdinalIgnoreCase)) return "reading";
            if (string.Equals(packId, "sandrone", StringComparison.OrdinalIgnoreCase)) return "companion";
            return null;
        }

        private void SyncMoonlightFromPartner(bool pinMode)
        {
            try
            {
                if (!HasFrame("moonlight")) return;
                if (_partnerReactTimer != null) _partnerReactTimer.Stop();
                _partnerReactTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(520) };
                _partnerReactTimer.Tick += (s, e) =>
                {
                    _partnerReactTimer.Stop();
                    if (_isClosingForExit || !IsVisible || _state.HiddenToTray || _isCurrentlyPeeking) return;

                    StopMusic();
                    _suppressNextMoonlightSync = true;
                    if (pinMode) _timeline.HandleEvent("pin", NowMs(), "moonlight");
                    else _timeline.PlayFor("moonlight", 3600, NowMs());
                    TriggerWingBurst(14.0, 2200.0);
                    RenderIfChanged();

                    string line = PickActivityLine("partner_moonlight");
                    if (string.IsNullOrEmpty(line)) line = PickActivityLine("moonlight");
                    if (!string.IsNullOrEmpty(line)) ShowQuietBubble(line);
                };
                _partnerReactTimer.Start();
            }
            catch { }
        }

        private void CheckProximitySnuggleAfterDrop()
        {
            try
            {
                var partner = GetPartnerWindow();
                if (partner == null || !partner.IsVisible || partner._state.HiddenToTray || _isCurrentlyPeeking || partner._isCurrentlyPeeking) return;

                long now = NowMs();
                if (now - _lastProximitySnuggleMs < 6000 || now - partner._lastProximitySnuggleMs < 6000) return;

                double myCx = Left + _spriteOffsetX + _spriteWidth * 0.5;
                double pCx = partner.Left + partner._spriteOffsetX + partner._spriteWidth * 0.5;
                double mySeatY = Top + BubbleHeadroom + _spriteHeight * SeatYRatio();
                double pSeatY = partner.Top + BubbleHeadroom + partner._spriteHeight * partner.SeatYRatio();

                double dx = Math.Abs(myCx - pCx);
                double dy = Math.Abs(mySeatY - pSeatY);
                double closeThresholdX = (_spriteWidth + partner._spriteWidth) * 0.54;
                double closeThresholdY = Math.Max(_spriteHeight, partner._spriteHeight) * 0.45;

                if (dx <= closeThresholdX && dy <= closeThresholdY)
                {
                    _lastProximitySnuggleMs = now;
                    partner._lastProximitySnuggleMs = now;

                    bool partnerIsSandrone = partner._activePack != null && string.Equals(partner._activePack.Id, "sandrone", StringComparison.OrdinalIgnoreCase);
                    bool selfIsSandrone = _activePack != null && string.Equals(_activePack.Id, "sandrone", StringComparison.OrdinalIgnoreCase);

                    if (selfIsSandrone)
                    {
                        TriggerWingBurst(15.0, 2600.0);
                        if (HasFrame("pray")) { _timeline.PlayFor("pray", 3400, now); RenderIfChanged(); }
                        ShowActivityBubbleIfAny("partner_close");
                        partner.ScheduleCloseReply();
                    }
                    else if (partnerIsSandrone)
                    {
                        TriggerWingBurst(10.0, 560.0);
                        if (HasFrame("smile")) { _timeline.PlayFor("smile", 3000, now); RenderIfChanged(); }
                        ShowActivityBubbleIfAny("partner_close");
                        partner.ScheduleCloseReply();
                    }
                    else
                    {
                        TriggerWingBurst(10.0, 560.0);
                        partner.ScheduleCloseReply();
                    }
                }
            }
            catch { }
        }

        private void ScheduleCloseReply()
        {
            try
            {
                if (_partnerReactTimer != null) _partnerReactTimer.Stop();
                _partnerReactTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(580) };
                _partnerReactTimer.Tick += (s, e) =>
                {
                    _partnerReactTimer.Stop();
                    if (_isClosingForExit || !IsVisible || _state.HiddenToTray || _isCurrentlyPeeking) return;

                    bool isSandrone = _activePack != null && string.Equals(_activePack.Id, "sandrone", StringComparison.OrdinalIgnoreCase);
                    TriggerWingBurst(isSandrone ? 15.0 : 10.5, isSandrone ? 2600.0 : 580.0);
                    string f = isSandrone ? (HasFrame("pray") ? "pray" : "poke") : (HasFrame("smile") ? "smile" : null);
                    if (!string.IsNullOrEmpty(f) && HasFrame(f))
                    {
                        _timeline.PlayFor(f, 3400, NowMs());
                        RenderIfChanged();
                    }
                    string line = PickActivityLine("partner_close");
                    if (string.IsNullOrEmpty(line)) line = PickActivityLine("partner_praise");
                    if (!string.IsNullOrEmpty(line)) ShowQuietBubble(line);
                };
                _partnerReactTimer.Start();
            }
            catch { }
        }

        private void SyncPlushieHugFromPartner(bool pinMode)
        {
            try
            {
                string targetState = GetPlushieHugStateForPack(_activePack != null ? _activePack.Id : "");
                if (string.IsNullOrEmpty(targetState) || !HasFrame(targetState)) return;

                if (_partnerReactTimer != null) _partnerReactTimer.Stop();
                _partnerReactTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(650) };
                _partnerReactTimer.Tick += (s, e) =>
                {
                    _partnerReactTimer.Stop();
                    if (_isClosingForExit || !IsVisible || _state.HiddenToTray || _isCurrentlyPeeking) return;

                    StopMusic();
                    _suppressNextPlushieSync = true;
                    if (pinMode)
                    {
                        _timeline.HandleEvent("pin", NowMs(), targetState);
                    }
                    else
                    {
                        _timeline.PlayFor(targetState, 9000, NowMs());
                    }
                    TriggerWingBurst(13.5, 2200.0);
                    RenderIfChanged();

                    if (string.Equals(targetState, "reading", StringComparison.OrdinalIgnoreCase))
                    {
                        ShowReadingLine();
                    }
                    else
                    {
                        string line = PickActivityLine("partner_doll");
                        if (string.IsNullOrEmpty(line)) line = PickActivityLine("partner_praise");
                        ShowQuietBubble(line);
                    }
                };
                _partnerReactTimer.Start();
            }
            catch { }
        }

        private void NotifyPartnerEvent(string eventKind)
        {
            var partner = GetPartnerWindow();
            if (partner == null || !partner.IsVisible || partner._state.HiddenToTray) return;
            if (eventKind == "tap" && _rng.NextDouble() > 0.55) return;

            partner.SchedulePartnerReaction(eventKind, _activePack != null ? _activePack.Id : "", _lastSpokenBubble ?? "");
        }

        private void SchedulePartnerReaction(string eventKind, string fromCharId, string triggerLine)
        {
            try
            {
                if (_partnerReactTimer != null) _partnerReactTimer.Stop();
                int delay = (eventKind == "sing") ? 1200 : 950;
                _partnerReactTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(delay) };
                _partnerReactTimer.Tick += (s, e) =>
                {
                    _partnerReactTimer.Stop();
                    if (_isClosingForExit || !IsVisible || _state.HiddenToTray || _isCurrentlyPeeking) return;

                    // Hyper-spin clockwork key or flutter wings in reaction!
                    TriggerWingBurst(13.5, 2400.0);
                    string lineKey = null;
                    string preferFrame = null;
                    string tl = triggerLine ?? "";

                    string myPlush = GetPlushieHugStateForPack(_activePack != null ? _activePack.Id : "");
                    if (eventKind == "reading")
                    {
                        // Columbina is hugging Sandrone plushie -> keep Sandrone hugging Columbina plushie too!
                        lineKey = (tl.Contains("发条") || tl.Contains("喜欢")) && HasActivityKey("partner_clockwork")
                            ? "partner_clockwork"
                            : "partner_doll";
                        preferFrame = (!string.IsNullOrEmpty(myPlush) && HasFrame(myPlush))
                            ? myPlush
                            : (HasFrame("pray") ? "pray" : null);
                    }
                    else if (tl.Contains("阿蕾奇诺") && HasActivityKey("partner_arlecchino"))
                    {
                        lineKey = "partner_arlecchino";
                        preferFrame = HasFrame("tea") ? "tea" : (HasFrame("smile") ? "smile" : null);
                    }
                    else if ((tl.Contains("发条") || tl.Contains("喜欢")) && HasActivityKey("partner_clockwork"))
                    {
                        lineKey = "partner_clockwork";
                        preferFrame = HasFrame("pray") ? "pray" : (HasFrame("poke") ? "poke" : null);
                    }
                    else if ((tl.Contains("茶会") || tl.Contains("喝茶") || tl.Contains("红茶")) && HasActivityKey("partner_tea"))
                    {
                        lineKey = "partner_tea";
                        preferFrame = HasFrame("tea") ? "tea" : null;
                    }
                    else if (eventKind == "tea")
                    {
                        lineKey = "partner_tea";
                        preferFrame = HasFrame("tea") ? "tea" : null;
                    }
                    else if (eventKind == "sing")
                    {
                        lineKey = "partner_sing";
                        preferFrame = HasFrame("sing") ? "sing" : (HasFrame("tea") ? "tea" : null);
                    }
                    else if (eventKind == "praise")
                    {
                        lineKey = "partner_praise";
                        preferFrame = HasFrame("pray") ? "pray" : null;
                    }
                    else
                    {
                        lineKey = HasActivityKey("partner_praise") ? "partner_praise" : "tea";
                        preferFrame = HasFrame("smile") ? "smile" : null;
                    }

                    if (!string.IsNullOrEmpty(preferFrame))
                    {
                        if (!string.IsNullOrEmpty(myPlush) && string.Equals(preferFrame, myPlush, StringComparison.OrdinalIgnoreCase))
                        {
                            _suppressNextPlushieSync = true;
                            if (string.Equals(_timeline.Pin, myPlush, StringComparison.OrdinalIgnoreCase))
                                _timeline.HandleEvent("pin", NowMs(), myPlush);
                            else
                                _timeline.PlayFor(myPlush, 9000, NowMs());
                        }
                        else
                        {
                            _timeline.PlayIfAvailable(new[] { preferFrame }, NowMs());
                        }
                        RenderIfChanged();
                    }

                    string reply = !string.IsNullOrEmpty(lineKey) ? PickActivityLine(lineKey) : null;
                    if (string.IsNullOrEmpty(reply)) reply = PickActivityLine("partner_praise");
                    if (string.IsNullOrEmpty(reply)) reply = PickActivityLine("tea");
                    if (string.IsNullOrEmpty(reply)) reply = PickNextQuietLine();
                    ShowQuietBubble(reply);
                };
                _partnerReactTimer.Start();
            }
            catch { }
        }

        private bool HasActivityKey(string key)
        {
            return _activePack != null &&
                   _activePack.ActivityLines != null &&
                   _activePack.ActivityLines.ContainsKey(key) &&
                   _activePack.ActivityLines[key] != null &&
                   _activePack.ActivityLines[key].Length > 0;
        }

        private static double ClampVolume(double value)
        {
            if (value < 0.0) return 0.0;
            if (value > 1.0) return 1.0;
            return value;
        }

        public static string ExtractEmbeddedAudio(string packId)
        {
            try
            {
                var asm = Assembly.GetExecutingAssembly();
                Stream s = !string.IsNullOrWhiteSpace(packId)
                    ? asm.GetManifestResourceStream(EmbRes(packId, "audio_sing.mp3"))
                    : null;
                if (s == null && string.Equals(packId, "columbina", StringComparison.OrdinalIgnoreCase))
                    s = asm.GetManifestResourceStream("emb_audio_sing.mp3");
                using (s)
                {
                    if (s == null) return null;
                    string tempDir = Path.Combine(Path.GetTempPath(), "QuietDeskPet");
                    Directory.CreateDirectory(tempDir);
                    string safeId = string.IsNullOrWhiteSpace(packId) ? "default" : packId;
                    string outPath = Path.Combine(tempDir, safeId + "_sing.mp3");
                    if (!File.Exists(outPath) || new FileInfo(outPath).Length != s.Length)
                    {
                        using (var fs = new FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.Read))
                        {
                            s.CopyTo(fs);
                        }
                    }
                    return outPath;
                }
            }
            catch
            {
                return null;
            }
        }

        private string ResolveSingAudioPath()
        {
            if (_activePack == null) return null;
            if (_activePack.IsEmbedded)
            {
                return ExtractEmbeddedAudio(_activePack.Id);
            }
            if (string.IsNullOrWhiteSpace(_activePack.SingAudioFile) || string.IsNullOrWhiteSpace(_activePack.PackDir))
            {
                return null;
            }
            string rel = _activePack.SingAudioFile.Replace('/', Path.DirectorySeparatorChar);
            string full = Path.IsPathRooted(rel) ? rel : Path.Combine(_activePack.PackDir, rel);
            return File.Exists(full) ? full : null;
        }

        private bool HasSingAudio()
        {
            return !string.IsNullOrEmpty(ResolveSingAudioPath());
        }

        private string GetSingAudioTitle()
        {
            if (_activePack != null && !string.IsNullOrWhiteSpace(_activePack.SingAudioTitle))
            {
                return _activePack.SingAudioTitle.Trim();
            }
            string p = ResolveSingAudioPath();
            return string.IsNullOrEmpty(p) ? "歌曲" : Path.GetFileNameWithoutExtension(p);
        }

        private void StartSingWithMusic(bool showNotice)
        {
            if (HasFrame("sing"))
            {
                _timeline.HandleEvent("pin", NowMs(), "sing");
            }
            RenderIfChanged();

            string audioPath = ResolveSingAudioPath();
            if (!_state.MusicEnabled || string.IsNullOrEmpty(audioPath))
            {
                if (showNotice) ShowQuietBubble("♪ 正在轻声哼歌…");
                return;
            }

            try
            {
                if (_musicPlayer == null)
                {
                    _musicPlayer = new MediaPlayer();
                    _musicPlayer.MediaEnded += (s, e) => Dispatcher.BeginInvoke(new Action(OnMusicEnded));
                    _musicPlayer.MediaFailed += (s, e) => Dispatcher.BeginInvoke(new Action(() =>
                    {
                        _isMusicPlaying = false;
                    }));
                }
                else
                {
                    _musicPlayer.Stop();
                    _musicPlayer.Close();
                }

                _musicPlayer.Open(new Uri(audioPath, UriKind.Absolute));
                _musicPlayer.Volume = ClampVolume(_state.MusicVolume);
                _musicPlayer.Play();
                _isMusicPlaying = true;

                if (showNotice)
                {
                    ShowQuietBubble("♪ 正在轻唱《" + GetSingAudioTitle() + "》…（再点一下可停）");
                }
                NotifyPartnerEvent("sing");
            }
            catch
            {
                _isMusicPlaying = false;
            }
        }

        private void OnMusicEnded()
        {
            if (_isMusicPlaying && _state.MusicLoop && _musicPlayer != null)
            {
                try
                {
                    _musicPlayer.Position = TimeSpan.Zero;
                    _musicPlayer.Play();
                    return;
                }
                catch { }
            }

            StopMusic();
            if (_timeline != null && _timeline.Pin == "sing")
            {
                _timeline.HandleEvent("show", NowMs(), "idle");
                RenderIfChanged();
            }
        }

        private void StopMusic()
        {
            _isMusicPlaying = false;
            if (_musicPlayer != null)
            {
                try
                {
                    _musicPlayer.Stop();
                    _musicPlayer.Close();
                }
                catch { }
            }
        }

        private static readonly string[] GameProcessNames = new[]
        {
            "yuanshen", "genshinimpact", "starrail", "zenlesszonezero", "client-win64-shipping",
            "league of legends", "leagueclientux", "valorant", "valorant-win64-shipping",
            "cs2", "csgo", "dota2", "eldenring", "b1-win64-shipping", "cyberpunk2077",
            "terraria", "stardew valley", "hollow_knight", "minecraft", "naraka", "pubg",
            "tslgame", "apex", "r5apex", "overwatch", "palworld", "monsterhunter", "honkai",
            "bh3", "pgr", "arknights", "bluearchive", "nikke", "wuthering", "snowbreak",
            "gfl2", "endfield"
        };

        private static readonly string[] WorkProcessNames = new[]
        {
            "winword", "excel", "powerpnt", "wps", "et", "wpp", "obsidian", "notion", "typora",
            "code", "devenv", "idea64", "pycharm64", "webstorm64", "rider64", "cursor",
            "antigravity", "notepad++", "sublime_text", "acrord32", "acrobat", "foxitpdfreader",
            "xmind", "figma", "photoshop", "blender", "unity", "unrealeditor", "windowsterminal"
        };

        private static readonly string[] VideoProcessNames = new[]
        {
            "potplayermini64", "potplayermini", "vlc", "mpv", "bilibili", "iqiyi", "qqlive", "youku"
        };

        private static readonly string[] MusicProcessNames = new[]
        {
            "cloudmusic", "qqmusic", "spotify", "kugou", "kwmusic", "foobar2000", "applemusic", "musicbee"
        };

        private static readonly string[] BrowserProcessNames = new[]
        {
            "msedge", "chrome", "firefox", "brave", "opera", "vivaldi", "360chrome", "qqbrowser", "quark"
        };

        private static readonly string[] VideoTitleKeywords = new[]
        {
            "哔哩哔哩", "bilibili", "youtube", "爱奇艺", "腾讯视频", "优酷", "芒果tv", "netflix",
            "twitch", "抖音", "虎牙", "斗鱼", "樱花动漫", "番剧", "电影", "直播"
        };

        private static readonly string[] WorkTitleKeywords = new[]
        {
            "飞书文档", "腾讯文档", "语雀", "石墨文档", "google docs", "google sheets", "overleaf",
            "github", "gitlab", "notion", "obsidian", "wps", "文档", "表格", "ppt", "简历", "论文"
        };

        private static readonly string[] MusicTitleKeywords = new[]
        {
            "网易云音乐", "qq音乐", "spotify", "酷狗", "apple music"
        };

        private static bool ContainsAnyExact(string value, string[] list)
        {
            for (int i = 0; i < list.Length; i++)
            {
                if (value == list[i]) return true;
            }
            return false;
        }

        private static bool ContainsAnySub(string value, string[] keywords)
        {
            for (int i = 0; i < keywords.Length; i++)
            {
                if (value.IndexOf(keywords[i], StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        private static string ClassifyActivity(string procLower, string titleLower)
        {
            if (string.IsNullOrEmpty(procLower)) return "other";
            if (procLower == "explorer" || procLower == "shellexperiencehost" || procLower == "searchhost" || procLower == "taskmgr")
            {
                return "other";
            }
            if (ContainsAnyExact(procLower, GameProcessNames) ||
                (procLower == "javaw" && titleLower.IndexOf("minecraft", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                return "game";
            }
            if (ContainsAnyExact(procLower, MusicProcessNames)) return "music";
            if (ContainsAnyExact(procLower, VideoProcessNames)) return "video";
            if (ContainsAnyExact(procLower, WorkProcessNames)) return "work";

            if (ContainsAnyExact(procLower, BrowserProcessNames))
            {
                if (ContainsAnySub(titleLower, VideoTitleKeywords)) return "video";
                if (ContainsAnySub(titleLower, MusicTitleKeywords)) return "music";
                if (ContainsAnySub(titleLower, WorkTitleKeywords)) return "work";
            }
            return "other";
        }

        private static string GetActivityDisplayName(string category)
        {
            switch (category)
            {
                case "game": return "玩游戏中";
                case "video": return "看视频 / 追番";
                case "work": return "写文档 / 工作学习";
                case "music": return "听歌中";
                default: return "桌面日常";
            }
        }

        private bool IsForegroundFullscreenOnPetScreen(IntPtr fgHwnd, string procLower)
        {
            if (procLower == "explorer" || procLower == "progman" || procLower == "workerw" || procLower == "shellexperiencehost")
            {
                return false;
            }
            NativeMethods.RECT r;
            if (!NativeMethods.GetWindowRect(fgHwnd, out r)) return false;
            int w = r.Right - r.Left;
            int h = r.Bottom - r.Top;
            if (w <= 0 || h <= 0) return false;
            var scr = WinForms.Screen.FromRectangle(new System.Drawing.Rectangle(r.Left, r.Top, w, h));
            var petScr = GetCurrentMonitorScreen();
            if (petScr != null && scr.DeviceName != petScr.DeviceName)
            {
                return false;
            }
            var b = scr.Bounds;
            return r.Left <= b.Left + 2 && r.Top <= b.Top + 2 && r.Right >= b.Right - 2 && r.Bottom >= b.Bottom - 2;
        }

        private void PollForegroundActivity()
        {
            if (_state.HiddenToTray || !IsVisible) return;

            try
            {
                IntPtr fg = NativeMethods.GetForegroundWindow();
                if (fg == IntPtr.Zero) return;
                if (_hwndSource != null && fg == _hwndSource.Handle) return;

                uint pid = 0;
                NativeMethods.GetWindowThreadProcessId(fg, out pid);
                string procLower = "";
                if (pid != 0)
                {
                    try
                    {
                        using (var p = Process.GetProcessById((int)pid))
                        {
                            procLower = (p.ProcessName ?? "").ToLowerInvariant();
                        }
                    }
                    catch { }
                }

                var sb = new StringBuilder(256);
                NativeMethods.GetWindowText(fg, sb, sb.Capacity);
                string titleLower = sb.ToString().ToLowerInvariant();

                string cat = ClassifyActivity(procLower, titleLower);
                _currentActivityLabel = GetActivityDisplayName(cat);

                // Only auto-dim when an actual fullscreen GAME or VIDEO covers the SAME monitor as the pet!
                bool isFs = _state.FullscreenAutoDim &&
                            (cat == "game" || cat == "video") &&
                            IsForegroundFullscreenOnPetScreen(fg, procLower);
                if (isFs && !_isFullscreenDimmed && !_isDragging)
                {
                    _isFullscreenDimmed = true;
                    Opacity = Math.Min(ClampOpacity(_state.Opacity), 0.30);
                }
                else if (!isFs && _isFullscreenDimmed)
                {
                    _isFullscreenDimmed = false;
                    Opacity = ClampOpacity(_state.Opacity);
                }

                if (!_state.ActivityAware || _isDragging || _isCurrentlyPeeking || _isMusicPlaying) return;
                if (!string.IsNullOrEmpty(_timeline.Pin)) return;

                long now = NowMs();

                // Track continuous focused work for gentle 40-minute break reminder
                if (cat == "work")
                {
                    if (_workContinuousStartMs < 0)
                    {
                        _workContinuousStartMs = now;
                        _workBreakReminded = false;
                    }
                    else if (!_workBreakReminded && now - _workContinuousStartMs >= 2400000) // 40 min
                    {
                        _workBreakReminded = true;
                        _lastActivityReactMs = now;
                        TriggerActivityReaction("work_long", new[] { "tea", "companion", "smile" }, now);
                        return;
                    }
                }
                else
                {
                    _workContinuousStartMs = -1;
                    _workBreakReminded = false;
                }

                // Late-night gentle sleep reminder (00:30 - 05:00, at most once every 45 min)
                DateTime localNow = DateTime.Now;
                bool isLateNight = (localNow.Hour >= 0 && localNow.Hour < 5) && !(localNow.Hour == 0 && localNow.Minute < 30);
                if (isLateNight && now - _lastLateNightReactMs >= 2700000 && now - _lastActivityReactMs >= 180000)
                {
                    _lastLateNightReactMs = now;
                    _lastActivityReactMs = now;
                    TriggerActivityReaction("late_night", new[] { "doze", "tea", "smile" }, now);
                    return;
                }

                // Debounce: require 2 consecutive polls (~6 seconds) in the same new category
                if (cat == _pendingCategory)
                {
                    _pendingCategoryTicks++;
                }
                else
                {
                    _pendingCategory = cat;
                    _pendingCategoryTicks = 1;
                }

                if (_pendingCategoryTicks < 2 || cat == _lastDetectedCategory) return;
                _lastDetectedCategory = cat;
                if (cat == "other") return;

                // Respect polite 60-second cooldown between scene-change reactions
                if (now - _lastActivityReactMs < 60000) return;
                _lastActivityReactMs = now;

                if (cat == "game")
                {
                    TriggerActivityReaction("game", new[] { "curious", "bread", "feast", "smile" }, now);
                }
                else if (cat == "video")
                {
                    bool pickBread = HasFrame("bread") && (_rng.Next(0, 2) == 0);
                    TriggerActivityReaction("video", pickBread ? new[] { "bread", "feast", "tea" } : new[] { "feast", "bread", "tea" }, now);
                }
                else if (cat == "work")
                {
                    TriggerActivityReaction("work", new[] { "tea", "companion", "pray" }, now);
                }
                else if (cat == "music")
                {
                    // Silent sing pose only — never competes with user's music player!
                    TriggerActivityReaction("music", new[] { "sing", "smile" }, now);
                }
            }
            catch { }
        }

        private void TriggerActivityReaction(string key, string[] preferredFrames, long nowMs)
        {
            if (preferredFrames != null)
            {
                for (int i = 0; i < preferredFrames.Length; i++)
                {
                    if (HasFrame(preferredFrames[i]))
                    {
                        _timeline.PlayIfAvailable(new[] { preferredFrames[i] }, nowMs);
                        RenderIfChanged();
                        break;
                    }
                }
            }

            string line = PickActivityLine(key);
            if (!string.IsNullOrEmpty(line))
            {
                ShowQuietBubble(line);
            }
        }

        private void ShowReadingLine()
        {
            ShowSequentialActivityLine("reading", ref _lastReadingLineIndex);
        }

        private void ShowTeaLine()
        {
            ShowSequentialActivityLine("tea", ref _lastTeaLineIndex);
        }

        private void ShowSequentialActivityLine(string key, ref int lastIndex)
        {
            if (_activePack != null && _activePack.ActivityLines != null)
            {
                string[] lines;
                if (_activePack.ActivityLines.TryGetValue(key, out lines) && lines != null && lines.Length > 0)
                {
                    int idx = (lines.Length == 1) ? 0 : ((lastIndex + 1) % lines.Length);
                    lastIndex = idx;
                    ShowQuietBubble(lines[idx]);
                    return;
                }
            }
            ShowQuietBubble(null);
        }

        private void ShowActivityBubbleIfAny(string key)
        {
            string line = PickActivityLine(key);
            ShowQuietBubble(string.IsNullOrEmpty(line) ? null : line);
        }

        private string PickActivityLine(string key)
        {
            if (_activePack != null && _activePack.ActivityLines != null)
            {
                string[] custom;
                if (_activePack.ActivityLines.TryGetValue(key, out custom) && custom != null && custom.Length > 0)
                {
                    return custom[_rng.Next(0, custom.Length)];
                }
            }
            switch (key)
            {
                case "game": return "在玩游戏呀，我在旁边安静陪你看。";
                case "video": return "在看视频吗？我也拿块小点心一起看。";
                case "work": return "在忙正事呀，我安静坐着不打扰你。";
                case "work_long": return "忙了这么久，先喝口热茶歇一会儿吧。";
                case "music": return "这首歌听起来很安宁呢…";
                case "late_night": return "夜深啦，记得早点休息哦。";
                case "idle_bread": return "唔…有点饿了，偷偷啃一口大列巴。";
                case "idle_feast": return "唔姆…先吃块小曲奇歇一会儿。";
                default: return null;
            }
        }

        private static double ClampOpacity(double value)
        {
            if (value < 0.4) return 0.4;
            if (value > 1.0) return 1.0;
            return value;
        }

        private PetUserState LoadUserState()
        {
            var def = new PetUserState();
            try
            {
                if (!File.Exists(_statePath)) return def;
                string json = File.ReadAllText(_statePath, Encoding.UTF8);
                var ser = new JavaScriptSerializer();
                var loaded = ser.Deserialize<PetUserState>(json);
                if (loaded == null) return def;

                if (loaded.SpriteHeight < 96 || loaded.SpriteHeight > 420) loaded.SpriteHeight = def.SpriteHeight;
                if (loaded.SeatMode != "taskbar-sit" && loaded.SeatMode != "above-taskbar") loaded.SeatMode = def.SeatMode;
                loaded.Opacity = ClampOpacity(loaded.Opacity);
                loaded.MusicVolume = ClampVolume(loaded.MusicVolume <= 0.001 ? def.MusicVolume : loaded.MusicVolume);
                return loaded;
            }
            catch
            {
                return def;
            }
        }

        private void SaveUserState()
        {
            try
            {
                string dir = Path.GetDirectoryName(_statePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                var ser = new JavaScriptSerializer();
                string json = FormatJson(ser.Serialize(_state));
                File.WriteAllText(_statePath, json, new UTF8Encoding(false));
            }
            catch { }
        }

        private static string FormatJson(string raw)
        {
            var sb = new StringBuilder();
            bool inQuotes = false;
            int indent = 0;
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (c == '"' && (i == 0 || raw[i - 1] != '\\')) inQuotes = !inQuotes;
                if (!inQuotes)
                {
                    if (c == '{' || c == '[') { sb.Append(c).Append("\r\n").Append(new string(' ', ++indent * 2)); continue; }
                    if (c == '}' || c == ']') { sb.Append("\r\n").Append(new string(' ', --indent * 2)).Append(c); continue; }
                    if (c == ',') { sb.Append(c).Append("\r\n").Append(new string(' ', indent * 2)); continue; }
                    if (c == ':') { sb.Append(": "); continue; }
                }
                sb.Append(c);
            }
            return sb.ToString();
        }

        private void ExitApplication()
        {
            if (_isCompanionWindow && _primaryOwner != null)
            {
                _primaryOwner.ExitApplication();
                return;
            }
            CloseTeaPartyPartner(false);
            _isClosingForExit = true;
            if (!_isCurrentlyPeeking)
            {
                _state.Left = Left;
                _state.Top = Top;
            }
            SaveUserState();
            Close();
        }

        private void OnWindowClosing(object sender, CancelEventArgs e)
        {
            if (!_isClosingForExit)
            {
                e.Cancel = true;
                HideToTray(true);
                return;
            }

            StopMusic();
            _tickTimer.Stop();
            _bubbleTimer.Stop();
            if (_activityTimer != null) _activityTimer.Stop();
            if (_partnerReactTimer != null) _partnerReactTimer.Stop();

            if (_hotkeyRegistered && _hwndSource != null)
            {
                NativeMethods.UnregisterHotKey(_hwndSource.Handle, NativeMethods.HOTKEY_ID_TOGGLE);
                _hotkeyRegistered = false;
            }
            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _trayIcon = null;
            }
            if (_trayMenu != null)
            {
                _trayMenu.Dispose();
                _trayMenu = null;
            }
            if (_trayDrawingIcon != null)
            {
                _trayDrawingIcon.Dispose();
                _trayDrawingIcon = null;
            }
        }
    }

    public static class Program
    {
        private const string MutexName = "Global\\QuietDeskPet_SingleInstance_v1";
        private const string WakeEventName = "Global\\QuietDeskPet_WakeEvent_v1";

        [STAThread]
        public static void Main(string[] args)
        {
            try
            {
                try { NativeMethods.SetProcessDpiAwareness(2); }
                catch { NativeMethods.SetProcessDPIAware(); }
            }
            catch { }

            if (args != null && args.Length > 0 && args[0] == "--self-test")
            {
                RunSelfTest();
                return;
            }

            bool createdNew;
            using (var mutex = new Mutex(true, MutexName, out createdNew))
            {
                if (!createdNew)
                {
                    try
                    {
                        using (var wake = EventWaitHandle.OpenExisting(WakeEventName)) wake.Set();
                    }
                    catch { }
                    return;
                }

                using (var wakeEvent = new EventWaitHandle(false, EventResetMode.AutoReset, WakeEventName))
                {
                    var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
                    app.DispatcherUnhandledException += (s, exArgs) =>
                    {
                        try
                        {
                            string logPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "deskpet_crash.log");
                            File.AppendAllText(logPath, "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + exArgs.Exception + "\r\n\r\n");
                        }
                        catch { }
                        exArgs.Handled = true;
                    };
                    string appDir = AppDomain.CurrentDomain.BaseDirectory;
                    var win = new PetWindow(appDir);
                    app.MainWindow = win;

                    var wakeThread = new Thread(() =>
                    {
                        while (true)
                        {
                            try
                            {
                                wakeEvent.WaitOne();
                                win.Dispatcher.BeginInvoke(new Action(() => win.ShowFromTray()));
                            }
                            catch { break; }
                        }
                    });
                    wakeThread.IsBackground = true;
                    wakeThread.Start();

                    win.Show();
                    app.Run();
                }
            }
        }

        private static void RunSelfTest()
        {
            string root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "characters");
            var packs = PetWindow.ScanCharacterPacks(root);
            var lines = new List<string>();
            bool allOk = packs.Count > 0;
            lines.Add("PACKS | count=" + packs.Count);

            foreach (var p in packs)
            {
                int loaded = 0;
                if (p.IsEmbedded)
                {
                    var embSprites = new Dictionary<string, BitmapSource>();
                    var embMasks = new Dictionary<string, AlphaMask>();
                    PetWindow.LoadEmbeddedSprites(embSprites, embMasks, p.Id);
                    foreach (var kv in embSprites)
                    {
                        lines.Add("EMB   | " + p.Id + "/" + kv.Key + " -> " + kv.Value.PixelWidth + "x" + kv.Value.PixelHeight);
                        loaded++;
                    }
                    string audioPath = PetWindow.ExtractEmbeddedAudio(p.Id);
                    if (!string.IsNullOrEmpty(audioPath) && File.Exists(audioPath))
                    {
                        lines.Add("AUDIO | " + p.Id + "/embedded_sing.mp3 -> " + new FileInfo(audioPath).Length + " bytes");
                    }
                    var wRig = PetWindow.LoadWingRigConfig(p);
                    if (wRig != null && wRig.Wings != null && wRig.Wings.Length > 0)
                    {
                        lines.Add("WINGS | " + p.Id + " -> " + wRig.Wings.Length + " animated parts");
                    }
                }
                else
                {
                    foreach (var png in Directory.GetFiles(p.SpriteDir, "*.png"))
                    {
                        using (var fs = new FileStream(png, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                        {
                            var bmp = new BitmapImage();
                            bmp.BeginInit();
                            bmp.CacheOption = BitmapCacheOption.OnLoad;
                            bmp.DecodePixelHeight = 256;
                            bmp.StreamSource = fs;
                            bmp.EndInit();
                            bmp.Freeze();
                            lines.Add("OK    | " + p.Id + "/" + Path.GetFileName(png) + " -> " + bmp.PixelWidth + "x" + bmp.PixelHeight);
                            loaded++;
                        }
                    }
                    if (!string.IsNullOrWhiteSpace(p.SingAudioFile))
                    {
                        string rel = p.SingAudioFile.Replace('/', Path.DirectorySeparatorChar);
                        string audioFull = Path.IsPathRooted(rel) ? rel : Path.Combine(p.PackDir, rel);
                        if (File.Exists(audioFull))
                        {
                            lines.Add("AUDIO | " + p.Id + "/" + p.SingAudioFile + " -> " + new FileInfo(audioFull).Length + " bytes");
                        }
                        else
                        {
                            lines.Add("MISS  | " + p.Id + "/" + p.SingAudioFile);
                            allOk = false;
                        }
                    }
                }
                if (loaded == 0) allOk = false;
            }

            string reportPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "selftest_report.txt");
            File.WriteAllLines(reportPath, lines.ToArray(), new UTF8Encoding(false));
            Environment.Exit(allOk ? 0 : 1);
        }
    }
}
