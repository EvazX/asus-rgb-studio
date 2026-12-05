using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;

using var singleInstanceMutex = new Mutex(true, @"Global\AsusKeyboardFx.SingleInstance", out var isFirstInstance);
if (!isFirstInstance)
{
    return;
}

ApplicationConfiguration.Initialize();
Application.Run(new FxDeckForm());

internal sealed class FxDeckForm : Form
{
    private const int WmNclButtonDown = 0xA1;
    private const int HtCaption = 0x2;

    private static readonly string BaseDir = ResolveBaseDir();
    private static readonly string StateFile = Path.Combine(BaseDir, "rgb_intensity.txt");
    private static readonly string ProcessStateFile = Path.Combine(BaseDir, "rgb_effect_pids.txt");
    private static readonly string[] FavoriteEffects = ["Daily Mirror", "K2000", "Police"];
    private const string FavoritesFilter = "★";

    private readonly List<EffectDef> _effects = EffectCatalog.Build();
    private readonly List<GameProfile> _gameProfiles = GameProfileCatalog.Build();
    private readonly EffectGridView _effectList;
    private readonly NowPlayingCard _hero;
    private readonly NotifyIcon _trayIcon;
    private readonly GlassLabel _selectedDetail;
    private readonly List<Control> _animated = [];
    private readonly System.Windows.Forms.Timer _animationTimer;
    private readonly Stopwatch _animationClock = Stopwatch.StartNew();
    private readonly GlassLabel _statusLabel;
    private readonly GlassLabel _intensityValue;
    private readonly IntensitySlider _intensityTrack;
    private readonly PillButton _startupButton;
    private readonly System.Windows.Forms.Timer _watchdog;
    private readonly System.Windows.Forms.Timer _realPreviewTimer;
    private readonly ChipBar _categorySelect;

    private Process? _currentProcess;
    private EffectDef? _currentEffect;
    private EffectDef? _previewRestoreEffect;
    private EffectDef? _effectBeforeGameProfile;
    private EffectDef? _effectBeforeScreenAction;
    private GameProfile? _activeGameProfile;
    private string? _activeScreenAction;
    private string _activeFilter = "Tous";
    private bool _keepEffectAlive;
    private bool _allowExit;
    private bool _autoGameProfiles = true;
    private int _gtaWantedHits;
    private int _gtaWantedMisses;
    private DateTime _lastRestartUtc = DateTime.MinValue;
    private int _intensityPercent = 100;
    private bool _glass;

    public FxDeckForm()
    {
        var workingArea = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1600, 900);
        const int width = 400;
        const int height = 640;

        Text = "ASUS Keyboard FX";
        StartPosition = FormStartPosition.Manual;
        Location = new Point(workingArea.Right - width - 12, workingArea.Bottom - height - 12);
        Size = new Size(width, height);
        MinimumSize = new Size(380, 560);
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        KeyPreview = true;
        FormBorderStyle = FormBorderStyle.None;
        BackColor = Backdrop.IsSupported ? Color.Black : Theme.Void;
        ForeColor = Theme.Text;
        Font = new Font("Segoe UI", 9.5f);
        DoubleBuffered = true;

        _intensityPercent = ReadIntensityPercent();

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(16, 10, 16, 10),
            RowCount = 8,
            ColumnCount = 1,
            BackColor = Color.Transparent
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));  // header
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 132)); // now playing
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));  // categories
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));  // effect grid
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));  // description
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));  // intensity
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));  // actions
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 20));  // status
        Controls.Add(root);

        // Header: app name + discreet subtitle, draggable.
        var header = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Color.Transparent };
        header.MouseDown += (_, e) => DragPanel(e);
        var title = new GlassLabel
        {
            Text = "Keyboard FX",
            Dock = DockStyle.Left,
            Width = 150,
            Font = new Font("Segoe UI Variable Display", 15f, FontStyle.Bold),
            ForeColor = Theme.Text,
            Alignment = ContentAlignment.MiddleLeft
        };
        title.MouseDown += (_, e) => DragPanel(e);
        var subtitle = new GlassLabel
        {
            Text = "ASUS AURA · STUDIO",
            Dock = DockStyle.Fill,
            Font = new Font("Segoe UI Semibold", 7.5f),
            ForeColor = Theme.Muted,
            Alignment = ContentAlignment.MiddleLeft,
            Padding = new Padding(0, 5, 0, 0)
        };
        subtitle.MouseDown += (_, e) => DragPanel(e);
        var hideButton = MakeButton("✕", Theme.Muted, (_, _) => HidePanel());
        hideButton.Ghost = true;
        hideButton.Dock = DockStyle.Right;
        hideButton.Width = 32;
        hideButton.Font = new Font("Segoe UI", 10f);
        header.Controls.Add(subtitle);
        header.Controls.Add(title);
        header.Controls.Add(hideButton);
        root.Controls.Add(header, 0, 0);

        // Now playing: what runs on the keyboard right now (or the selection, as a preview).
        _hero = new NowPlayingCard
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 2, 0, 8),
            Running = () => _currentEffect,
            Selected = () => SelectedEffect,
            Intensity = () => _intensityPercent / 100.0
        };
        _hero.PlayClicked += (_, _) => ToggleSelectedEffect();
        _animated.Add(_hero);
        root.Controls.Add(_hero, 0, 1);

        _categorySelect = new ChipBar { Dock = DockStyle.Fill, Margin = new Padding(0, 2, 0, 8) };
        _categorySelect.SelectedIndexChanged += (_, _) =>
        {
            _activeFilter = _categorySelect.SelectedItem ?? "Tous";
            PopulateEffects();
            _effectList?.Focus();
        };
        root.Controls.Add(_categorySelect, 0, 2);

        _effectList = new EffectGridView
        {
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            IsActive = effect => _currentEffect?.Name == effect.Name,
            IsFavorite = effect => FavoriteEffects.Contains(effect.Name)
        };
        _effectList.SelectedIndexChanged += (_, _) => UpdateSelectedDetail();
        _effectList.ItemActivated += (_, _) => ApplySelectedEffect();
        _effectList.KeyDown += EffectListKeyDown;
        _animated.Add(_effectList);
        root.Controls.Add(_effectList, 0, 3);

        _selectedDetail = new GlassLabel
        {
            Dock = DockStyle.Fill,
            Font = new Font("Segoe UI", 8.75f),
            ForeColor = Theme.Muted,
            WordWrap = true,
            Text = "Fleches : naviguer · Entree : lancer · T : tester · Echap : masquer",
            Alignment = ContentAlignment.MiddleLeft,
            Padding = new Padding(4, 4, 4, 0)
        };
        root.Controls.Add(_selectedDetail, 0, 4);

        // Intensity: icon, slider, value on one line inside a glass card.
        _intensityTrack = new IntensitySlider
        {
            Dock = DockStyle.Fill,
            Minimum = 0,
            Maximum = 100,
            Value = _intensityPercent,
        };
        _intensityTrack.ValueChanged += (_, value) => SetIntensity(value);
        _intensityValue = new GlassLabel
        {
            Text = $"{_intensityPercent}%",
            Dock = DockStyle.Right,
            Width = 46,
            Font = new Font("Segoe UI Semibold", 10f, FontStyle.Bold),
            ForeColor = Theme.Text,
            Alignment = ContentAlignment.MiddleRight
        };
        var intensityIcon = new GlassLabel
        {
            Text = "☀",
            Dock = DockStyle.Left,
            Width = 24,
            Font = new Font("Segoe UI Symbol", 11f),
            ForeColor = Theme.Muted,
            Alignment = ContentAlignment.MiddleCenter
        };
        var controls = BuildControlsPanel();
        controls.Controls.Add(_intensityTrack);
        controls.Controls.Add(intensityIcon);
        controls.Controls.Add(_intensityValue);
        root.Controls.Add(controls, 0, 5);

        _startupButton = MakeButton("Demarrage auto", Theme.Grape, (_, _) => ToggleStartup());
        root.Controls.Add(BuildFooter(_startupButton), 0, 6);

        _statusLabel = new GlassLabel
        {
            Text = "Pret",
            Dock = DockStyle.Fill,
            Font = new Font("Segoe UI", 8.25f),
            ForeColor = Theme.Muted,
            Alignment = ContentAlignment.MiddleLeft,
            Padding = new Padding(4, 0, 0, 0)
        };
        root.Controls.Add(_statusLabel, 0, 7);

        _animationTimer = new System.Windows.Forms.Timer { Interval = 50 };
        _animationTimer.Tick += (_, _) =>
        {
            if (!Visible)
            {
                return;
            }

            Ui.AnimationTime = _animationClock.Elapsed.TotalSeconds;
            foreach (var control in _animated)
            {
                control.Invalidate();
            }
        };
        _animationTimer.Start();

        BuildFilters();
        PopulateEffects();
        CleanupTrackedProcesses();
        WriteIntensityState();
        RefreshStartupButton();
        SetStatus("Nouvelle interface chargee");

        _watchdog = new System.Windows.Forms.Timer { Interval = 1400 };
        _watchdog.Tick += (_, _) => WatchdogTick();
        _watchdog.Start();
        _realPreviewTimer = new System.Windows.Forms.Timer { Interval = 5000 };
        _realPreviewTimer.Tick += (_, _) => EndRealPreview();
        _trayIcon = BuildTrayIcon();

        Shown += (_, _) => _effectList.Focus();
        Deactivate += (_, _) => HidePanel();
        MouseWheel += (_, e) => AdjustIntensityByWheel(e.Delta);
        _effectList.MouseWheel += (_, e) => AdjustIntensityByWheel(e.Delta, controlOnly: true);
        KeyDown += FormKeyDown;
        Resize += (_, _) => ApplyFlyoutShape();
        Resize += (_, _) =>
        {
            if (WindowState == FormWindowState.Minimized)
            {
                HidePanel();
            }
        };
        FormClosing += (_, e) =>
        {
            if (!_allowExit && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                HidePanel();
                return;
            }

            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _keepEffectAlive = false;
            StopCurrentEffect();
        };

        ApplyFlyoutShape();
    }

    private Panel BuildControlsPanel()
    {
        return new GlowPanel
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, 6),
            Padding = new Padding(10, 4, 12, 4)
        };
    }

    private Panel BuildFooter(PillButton startupButton)
    {
        var footer = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty,
            Padding = new Padding(0, 2, 0, 4),
            BackColor = Color.Transparent
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));

        var patternsButton = MakeButton("Mire de test", Theme.Cyan, (_, _) => OpenPatterns());
        startupButton.Dock = DockStyle.Fill;
        startupButton.Margin = new Padding(0, 0, 8, 0);
        patternsButton.Dock = DockStyle.Fill;
        patternsButton.Margin = Padding.Empty;

        footer.Controls.Add(startupButton, 0, 0);
        footer.Controls.Add(patternsButton, 1, 0);
        return footer;
    }

    private void BuildFilters()
    {
        var filters = new[] { FavoritesFilter, "Tous" }
            .Concat(_effects.Select(e => e.Group).Distinct())
            .ToArray();

        _categorySelect.SetItems(filters, _activeFilter);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (_glass)
        {
            return;
        }

        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Ui.RoundRect(new RectangleF(0, 0, Width - 1, Height - 1), 22);
        using var border = new Pen(Color.FromArgb(95, Theme.Cyan), 1.4f);
        using var glow = new Pen(Color.FromArgb(42, Theme.Mint), 3.5f);
        e.Graphics.DrawPath(glow, path);
        e.Graphics.DrawPath(border, path);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        base.OnPaintBackground(e);
        if (_glass)
        {
            // Dark tint over the acrylic so text stays readable on light wallpapers/windows.
            using var tint = new SolidBrush(Theme.GlassTint);
            e.Graphics.FillRectangle(tint, ClientRectangle);
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        _glass = Backdrop.TryApply(Handle, Theme.Border);
        if (!_glass)
        {
            BackColor = Theme.Void;
        }
    }

    private void ApplyFlyoutShape()
    {
        if (_glass)
        {
            return;
        }

        using var path = Ui.RoundRect(new RectangleF(0, 0, Width, Height), 22);
        Region?.Dispose();
        Region = new Region(path);
        Invalidate();
    }

    private void DragPanel(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left)
        {
            return;
        }

        ReleaseCapture();
        SendMessage(Handle, WmNclButtonDown, HtCaption, 0);
    }

    private void PopulateEffects()
    {
        var previous = SelectedEffect?.Name ?? _currentEffect?.Name;

        var selected = _activeFilter switch
        {
            "Tous" => _effects,
            FavoritesFilter => _effects.Where(effect => FavoriteEffects.Contains(effect.Name)),
            _ => _effects.Where(effect => effect.Group == _activeFilter)
        };

        _effectList.SetItems(selected);

        var index = 0;
        if (!string.IsNullOrWhiteSpace(previous))
        {
            for (var i = 0; i < _effectList.Items.Count; i++)
            {
                if (_effectList.Items[i] is EffectDef effect && effect.Name == previous)
                {
                    index = i;
                    break;
                }
            }
        }

        if (_effectList.Items.Count > 0)
        {
            _effectList.SelectedIndex = Math.Clamp(index, 0, _effectList.Items.Count - 1);
        }
        else
        {
            _effectList.Invalidate();
        }

        UpdateSelectedDetail();
    }

    private EffectDef? SelectedEffect => _effectList.SelectedItem as EffectDef;

    private void ApplySelectedEffect()
    {
        if (SelectedEffect is { } effect)
        {
            ApplyEffect(effect);
        }
    }

    private void ToggleSelectedEffect()
    {
        var selected = SelectedEffect;
        if (_currentEffect is not null && (selected is null || selected.Name == _currentEffect.Name))
        {
            StopCurrentEffect();
        }
        else if (selected is not null)
        {
            ApplyEffect(selected);
        }
    }

    private void PreviewSelectedEffect()
    {
        if (SelectedEffect is { } effect)
        {
            PreviewEffect(effect);
        }
    }

    private void UpdateSelectedDetail()
    {
        if (SelectedEffect is not { } effect)
        {
            _selectedDetail.Text = "Aucun effet disponible.";
            return;
        }

        var active = _currentEffect?.Name == effect.Name ? "Actif - " : "";
        _selectedDetail.Text = $"{active}{effect.Description}";
    }

    private void EffectListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Enter)
        {
            ApplySelectedEffect();
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.T)
        {
            PreviewSelectedEffect();
            e.Handled = true;
        }
    }

    private void FormKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape)
        {
            HidePanel();
            e.Handled = true;
        }
    }

    private NotifyIcon BuildTrayIcon()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("Ouvrir", null, (_, _) => ShowPanel());
        menu.Items.Add(new ToolStripSeparator());
        foreach (var favorite in FavoriteEffects)
        {
            var effect = FindEffect(favorite);
            if (effect is null)
            {
                continue;
            }

            menu.Items.Add($"Lancer {ShortEffectName(effect.Name)}", null, (_, _) => ApplyEffect(effect));
        }
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Intensite +10%", null, (_, _) => SetIntensity(_intensityPercent + 10));
        menu.Items.Add("Intensite -10%", null, (_, _) => SetIntensity(_intensityPercent - 10));
        menu.Items.Add(new ToolStripSeparator());
        var gameProfilesItem = new ToolStripMenuItem("Profils jeux auto")
        {
            Checked = _autoGameProfiles,
            CheckOnClick = true
        };
        gameProfilesItem.CheckedChanged += (_, _) =>
        {
            _autoGameProfiles = gameProfilesItem.Checked;
            if (!_autoGameProfiles)
            {
                _activeGameProfile = null;
                _effectBeforeGameProfile = null;
                _activeScreenAction = null;
                _effectBeforeScreenAction = null;
                _gtaWantedHits = 0;
                _gtaWantedMisses = 0;
            }
            SetStatus(_autoGameProfiles ? "Actions jeux auto actives" : "Actions jeux auto desactives");
        };
        menu.Items.Add(gameProfilesItem);
        menu.Items.Add("Stop + blanc", null, (_, _) => StopCurrentEffect());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Quitter", null, (_, _) => ExitApplication());

        var iconPath = Path.Combine(AppContext.BaseDirectory, "app.ico");
        var icon = File.Exists(iconPath) ? new Icon(iconPath) : Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;
        var tray = new NotifyIcon
        {
            Icon = icon,
            Text = "ASUS Keyboard FX",
            ContextMenuStrip = menu,
            Visible = true
        };
        tray.DoubleClick += (_, _) => ShowPanel();
        return tray;
    }

    private void ShowPanel()
    {
        var workingArea = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1600, 900);
        Location = new Point(workingArea.Right - Width - 10, workingArea.Bottom - Height - 8);
        WindowState = FormWindowState.Normal;
        Show();
        Activate();
        _effectList.Focus();
    }

    private void HidePanel()
    {
        Hide();
        SetStatus("Masque dans la zone de notification");
    }

    private void ExitApplication()
    {
        _allowExit = true;
        Close();
    }

    private void AdjustIntensityByWheel(int delta, bool controlOnly = false)
    {
        if (controlOnly && (ModifierKeys & Keys.Control) != Keys.Control)
        {
            return;
        }

        var step = (ModifierKeys & Keys.Shift) == Keys.Shift ? 10 : 5;
        SetIntensity(_intensityPercent + (delta > 0 ? step : -step));
    }

    private static string ShortEffectName(string name) => name switch
    {
        "Daily Mirror" => "Daily",
        _ => name
    };

    private void ApplyEffect(EffectDef effect, bool automatic = false)
    {
        _realPreviewTimer.Stop();
        _previewRestoreEffect = null;
        if (!automatic)
        {
            _activeGameProfile = null;
            _effectBeforeGameProfile = null;
            _activeScreenAction = null;
            _effectBeforeScreenAction = null;
            _gtaWantedHits = 0;
            _gtaWantedMisses = 0;
        }
        StopCurrentEffect(false);
        CleanupTrackedProcesses();
        _currentEffect = effect;
        _keepEffectAlive = true;
        StartEffect(effect);
        UpdateActiveEffect(effect);
    }

    private void PreviewEffect(EffectDef effect)
    {
        _realPreviewTimer.Stop();
        _previewRestoreEffect = _currentEffect;
        StopCurrentEffect(false);
        CleanupTrackedProcesses();
        _currentEffect = effect;
        _keepEffectAlive = false;
        StartEffect(effect);
        UpdateActiveEffect(effect);
        SetStatus($"Test reel 5s: {effect.Name}");
        _realPreviewTimer.Start();
    }

    private void EndRealPreview()
    {
        _realPreviewTimer.Stop();
        var restore = _previewRestoreEffect;
        _previewRestoreEffect = null;
        StopCurrentEffect(false);

        if (restore is not null)
        {
            ApplyEffect(restore);
            SetStatus($"Retour: {restore.Name}");
            return;
        }

        RestoreWhite();
        SetStatus("Test termine - blanc applique");
    }

    private void UpdateActiveEffect(EffectDef effect)
    {
        HighlightCurrentEffect();
        UpdateSelectedDetail();
    }

    private void HighlightCurrentEffect()
    {
        _effectList.Invalidate();
    }

    private void StartEffect(EffectDef effect)
    {
        var fileName = effect.FileName;
        var arguments = effect.Arguments;
        if (string.Equals(fileName, "dotnet", StringComparison.OrdinalIgnoreCase) &&
            TryUsePublishedEngine(arguments, out var engineExe, out var engineArguments))
        {
            fileName = engineExe;
            arguments = engineArguments;
        }

        if (string.Equals(fileName, "python", StringComparison.OrdinalIgnoreCase) && !PythonAvailable.Value)
        {
            _currentProcess = null;
            SetStatus(PythonMissingMessage);
            return;
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            WorkingDirectory = BaseDir,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        var intensity = (_intensityPercent / 100.0).ToString(CultureInfo.InvariantCulture);
        startInfo.Environment["RGB_STATE_FILE"] = StateFile;
        if (string.Equals(fileName, "python", StringComparison.OrdinalIgnoreCase))
        {
            startInfo.Environment["RGB_INTENSITY"] = intensity;
        }
        else if (!arguments.Contains("--benchmark", StringComparison.OrdinalIgnoreCase))
        {
            startInfo.Arguments = $"{arguments} --intensity-boost {intensity}";
        }

        try
        {
            _currentProcess = Process.Start(startInfo);
            TrackCurrentProcess();
            SetStatus(_currentProcess is null ? $"Echec: {effect.Name}" : $"En cours: {effect.Name}");
        }
        catch (Exception ex)
        {
            _currentProcess = null;
            SetStatus($"Impossible de lancer {effect.Name}: {ex.Message}");
        }
    }

    private static bool TryUsePublishedEngine(string arguments, out string engineExe, out string engineArguments)
    {
        engineExe = "";
        engineArguments = arguments;

        var trimmed = arguments.TrimStart();
        if (!trimmed.StartsWith(@".\", StringComparison.Ordinal) && !trimmed.StartsWith("./", StringComparison.Ordinal))
        {
            return false;
        }

        var split = trimmed.IndexOf(' ');
        var dllPart = split >= 0 ? trimmed[..split] : trimmed;
        if (!dllPart.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var candidate = Path.Combine(BaseDir, Path.ChangeExtension(dllPart, ".exe"));
        if (!File.Exists(candidate))
        {
            return false;
        }

        engineExe = candidate;
        engineArguments = split >= 0 ? trimmed[(split + 1)..] : "";
        return true;
    }

    private void WatchdogTick()
    {
        UpdateScreenActionProfile();
        UpdateGameProfile();

        if (!_keepEffectAlive || _currentEffect is null)
        {
            return;
        }

        if (_currentProcess is { HasExited: false })
        {
            return;
        }

        if ((DateTime.UtcNow - _lastRestartUtc).TotalSeconds < 2)
        {
            return;
        }

        _lastRestartUtc = DateTime.UtcNow;
        StartEffect(_currentEffect);
    }

    private void UpdateGameProfile()
    {
        if (!_autoGameProfiles || _activeScreenAction is not null)
        {
            return;
        }

        var detected = _gameProfiles.FirstOrDefault(IsGameRunning);
        if (detected?.Name == _activeGameProfile?.Name)
        {
            return;
        }

        if (detected is not null)
        {
            if (_activeGameProfile is null)
            {
                _effectBeforeGameProfile = _currentEffect;
            }

            _activeGameProfile = detected;
            var effect = FindEffect(detected.EffectName);
            if (effect is null)
            {
                SetStatus($"Profil jeu introuvable: {detected.EffectName}");
                return;
            }

            ApplyEffect(effect, automatic: true);
            SetStatus($"Profil jeu: {detected.Name} -> {effect.Name}");
            return;
        }

        if (_activeGameProfile is null)
        {
            return;
        }

        var restore = _effectBeforeGameProfile;
        var previousGame = _activeGameProfile.Name;
        _activeGameProfile = null;
        _effectBeforeGameProfile = null;

        if (restore is not null)
        {
            ApplyEffect(restore, automatic: true);
            SetStatus($"Jeu ferme: retour {restore.Name}");
        }
        else
        {
            StopCurrentEffect();
            SetStatus($"Jeu ferme: {previousGame}");
        }
    }

    private bool IsGameRunning(GameProfile profile)
    {
        foreach (var processName in profile.ProcessNames)
        {
            try
            {
                if (Process.GetProcessesByName(processName).Length > 0)
                {
                    return true;
                }
            }
            catch
            {
                // Ignore transient process access failures.
            }
        }

        return false;
    }

    private EffectDef? FindEffect(string name) =>
        _effects.FirstOrDefault(effect => string.Equals(effect.Name, name, StringComparison.OrdinalIgnoreCase));

    private void UpdateScreenActionProfile()
    {
        if (!_autoGameProfiles)
        {
            return;
        }

        var wanted = IsGtaRunning() && DetectGtaWantedHud();
        if (wanted)
        {
            _gtaWantedHits++;
            _gtaWantedMisses = 0;
        }
        else
        {
            _gtaWantedMisses++;
            _gtaWantedHits = Math.Max(0, _gtaWantedHits - 1);
        }

        if (_activeScreenAction is null && _gtaWantedHits >= 2)
        {
            var effect = FindEffect("Police");
            if (effect is null)
            {
                return;
            }

            _effectBeforeScreenAction = _currentEffect;
            _activeScreenAction = "GTA V - recherche police";
            ApplyEffect(effect, automatic: true);
            SetStatus("Action GTA detectee: recherche police");
            return;
        }

        if (_activeScreenAction is not null && _gtaWantedMisses >= 4)
        {
            var restore = _effectBeforeScreenAction;
            var action = _activeScreenAction;
            _activeScreenAction = null;
            _effectBeforeScreenAction = null;
            _gtaWantedHits = 0;
            _gtaWantedMisses = 0;

            if (restore is not null)
            {
                ApplyEffect(restore, automatic: true);
                SetStatus($"Action terminee: retour {restore.Name}");
            }
            else
            {
                StopCurrentEffect();
                SetStatus($"Action terminee: {action}");
            }
        }
    }

    private static bool IsGtaRunning()
    {
        var names = new[] { "GTA5", "GTA5_Enhanced", "PlayGTAV" };
        foreach (var name in names)
        {
            try
            {
                if (Process.GetProcessesByName(name).Length > 0)
                {
                    return true;
                }
            }
            catch
            {
                // Ignore transient process access failures.
            }
        }

        return false;
    }

    private static bool DetectGtaWantedHud()
    {
        try
        {
            var screen = Screen.PrimaryScreen;
            if (screen is null)
            {
                return false;
            }

            var bounds = screen.Bounds;
            var width = Math.Min(360, Math.Max(160, bounds.Width / 5));
            var height = Math.Min(110, Math.Max(70, bounds.Height / 9));
            var source = new Rectangle(bounds.Right - width - 12, bounds.Top + 12, width, height);

            using var bitmap = new Bitmap(source.Width, source.Height);
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.CopyFromScreen(source.Location, Point.Empty, source.Size);
            }

            var brightNeutral = 0;
            var sampled = 0;
            for (var y = 0; y < bitmap.Height; y += 2)
            {
                for (var x = 0; x < bitmap.Width; x += 2)
                {
                    var pixel = bitmap.GetPixel(x, y);
                    var max = Math.Max(pixel.R, Math.Max(pixel.G, pixel.B));
                    var min = Math.Min(pixel.R, Math.Min(pixel.G, pixel.B));
                    if (max > 178 && max - min < 58)
                    {
                        brightNeutral++;
                    }
                    sampled++;
                }
            }

            var ratio = sampled == 0 ? 0.0 : brightNeutral / (double)sampled;
            return brightNeutral > 95 && ratio > 0.018;
        }
        catch
        {
            return false;
        }
    }

    private void StopCurrentEffect(bool restoreWhite = true)
    {
        _keepEffectAlive = false;
        if (_currentProcess is { HasExited: false })
        {
            try
            {
                _currentProcess.Kill(entireProcessTree: true);
                _currentProcess.WaitForExit(650);
            }
            catch
            {
                // Best effort: the device will be restored by set_white below.
            }
        }

        _currentProcess = null;
        _currentEffect = null;
        HighlightCurrentEffect();
        UpdateSelectedDetail();
        ClearTrackedProcesses();

        if (restoreWhite)
        {
            RestoreWhite();
            SetStatus("Effets arretes - blanc applique");
        }
    }

    private void RestoreWhite()
    {
        if (!PythonAvailable.Value)
        {
            SetStatus(PythonMissingMessage);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "python",
                Arguments = "set_white.py --red 255 --green 255 --blue 255",
                WorkingDirectory = BaseDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                Environment = { ["RGB_STATE_FILE"] = StateFile }
            })?.Dispose();
        }
        catch (Exception ex)
        {
            SetStatus($"Blanc non applique: {ex.Message}");
        }
    }

    private void SetIntensity(int percent)
    {
        _intensityPercent = Math.Clamp(percent, 0, 100);
        _intensityValue.Text = $"{_intensityPercent}%";
        WriteIntensityState();
        SetStatus($"Intensite: {_intensityPercent}%");
    }

    private int ReadIntensityPercent()
    {
        try
        {
            if (!File.Exists(StateFile))
            {
                return 100;
            }

            var raw = File.ReadAllText(StateFile).Trim();
            if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            {
                return Math.Clamp((int)Math.Round(value * 100), 0, 100);
            }
        }
        catch
        {
            // Fall back to full brightness.
        }

        return 100;
    }

    private void WriteIntensityState()
    {
        try
        {
            File.WriteAllText(StateFile, (_intensityPercent / 100.0).ToString("0.###", CultureInfo.InvariantCulture));
        }
        catch (Exception ex)
        {
            SetStatus($"Intensite non sauvegardee: {ex.Message}");
        }
    }

    private void TrackCurrentProcess()
    {
        if (_currentProcess is null)
        {
            return;
        }

        try
        {
            File.WriteAllText(ProcessStateFile, _currentProcess.Id.ToString(CultureInfo.InvariantCulture));
        }
        catch
        {
            // Tracking is only a convenience for cleanup.
        }
    }

    private void CleanupTrackedProcesses()
    {
        if (!File.Exists(ProcessStateFile))
        {
            return;
        }

        try
        {
            var ids = File.ReadAllText(ProcessStateFile)
                .Split([',', ';', '\r', '\n', ' '], StringSplitOptions.RemoveEmptyEntries)
                .Select(id => int.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : -1)
                .Where(id => id > 0);

            foreach (var id in ids)
            {
                try
                {
                    var process = Process.GetProcessById(id);
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                    }
                }
                catch
                {
                    // Already gone or not ours anymore.
                }
            }
        }
        finally
        {
            ClearTrackedProcesses();
        }
    }

    private void ClearTrackedProcesses()
    {
        try
        {
            if (File.Exists(ProcessStateFile))
            {
                File.Delete(ProcessStateFile);
            }
        }
        catch
        {
            // Not worth interrupting the UI for a stale pid file.
        }
    }

    private void OpenPatterns()
    {
        try
        {
            var patternPath = Path.Combine(BaseDir, "test_patterns.html");
            Process.Start(new ProcessStartInfo
            {
                FileName = patternPath,
                WorkingDirectory = BaseDir,
                UseShellExecute = true
            })?.Dispose();
            SetStatus("Page patterns ouverte");
        }
        catch (Exception ex)
        {
            SetStatus($"Patterns indisponibles: {ex.Message}");
        }
    }

    private void SetStatus(string text)
    {
        if (_statusLabel is not null)
        {
            _statusLabel.Text = text;
        }
    }

    private void ToggleStartup()
    {
        try
        {
            if (StartupManager.IsEnabled())
            {
                StartupManager.Disable();
                SetStatus("Startup desactive");
            }
            else
            {
                StartupManager.Enable(BaseDir);
                SetStatus("Startup active");
            }
        }
        catch (Exception ex)
        {
            SetStatus($"Demarrage Windows indisponible: {ex.Message}");
        }

        RefreshStartupButton();
    }

    private void RefreshStartupButton()
    {
        var enabled = StartupManager.IsEnabled();
        _startupButton.Text = enabled ? "Demarrage auto : oui" : "Demarrage auto : non";
        _startupButton.Accent = enabled ? Theme.Mint : Theme.Grape;
        _startupButton.Invalidate();
    }

    private static PillButton MakeButton(string text, Color accent, EventHandler click)
    {
        var button = new PillButton
        {
            Text = text,
            Width = 84,
            Height = 32,
            Accent = accent,
            BackColor = Color.Transparent,
            ForeColor = Theme.Text,
            Font = new Font("Segoe UI Semibold", 9f),
            Cursor = Cursors.Hand
        };
        button.Click += click;
        return button;
    }

    private static string ResolveBaseDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "effects_common.py")) && File.Exists(Path.Combine(dir.FullName, "set_white.py")))
            {
                return dir.FullName;
            }
        }

        return AppContext.BaseDirectory;
    }

    private const string PythonMissingMessage =
        "Python 3 introuvable : installe-le depuis python.org (cocher \"Add python.exe to PATH\"), puis relance l'app.";

    private static readonly Lazy<bool> PythonAvailable = new(() =>
    {
        try
        {
            using var probe = Process.Start(new ProcessStartInfo
            {
                FileName = "python",
                Arguments = "-c \"import sys; sys.exit(0 if sys.version_info >= (3, 9) else 1)\"",
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (probe is null || !probe.WaitForExit(5000))
            {
                return false;
            }

            // The Microsoft Store "python.exe" alias exists without a real install and exits with 9009.
            return probe.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    });

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);
}

internal sealed class GlassLabel : Control
{
    public ContentAlignment Alignment { get; set; } = ContentAlignment.MiddleLeft;

    /// <summary>Allow the text to wrap on several lines.</summary>
    public bool WordWrap { get; set; }

    public GlassLabel()
    {
        SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Color.Transparent;
        Margin = Padding.Empty;
    }

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        var area = new RectangleF(Padding.Left, Padding.Top, Width - Padding.Horizontal, Height - Padding.Vertical);
        using var brush = new SolidBrush(ForeColor);
        using var format = Ui.Format(Alignment);
        if (WordWrap)
        {
            format.FormatFlags &= ~StringFormatFlags.NoWrap;
        }

        e.Graphics.DrawString(Text, Font, brush, area, format);
    }
}

/// <summary>Horizontal category selector (replaces the native ComboBox, which renders badly on glass).</summary>
internal sealed class ChipBar : Control
{
    private readonly List<string> _items = [];
    private readonly List<RectangleF> _bounds = [];
    private int _selected = -1;
    private int _hover = -1;

    public event EventHandler? SelectedIndexChanged;

    public string? SelectedItem => _selected >= 0 && _selected < _items.Count ? _items[_selected] : null;

    public ChipBar()
    {
        SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Color.Transparent;
        Font = new Font("Segoe UI Semibold", 8.5f);
        Cursor = Cursors.Hand;
    }

    public void SetItems(IEnumerable<string> items, string? selected)
    {
        _items.Clear();
        _items.AddRange(items);
        _selected = Math.Max(0, _items.IndexOf(selected ?? ""));
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        LayoutChips(g);

        using var format = Ui.Format(ContentAlignment.MiddleCenter);
        for (var i = 0; i < _items.Count; i++)
        {
            var rect = _bounds[i];
            using var path = Ui.RoundRect(rect, rect.Height / 2f);
            var selected = i == _selected;
            var fillAlpha = selected ? 235 : i == _hover ? 40 : 18;
            using var fill = new SolidBrush(selected ? Color.FromArgb(fillAlpha, Theme.Text) : Color.FromArgb(fillAlpha, 255, 255, 255));
            g.FillPath(fill, path);
            using var text = new SolidBrush(selected ? Theme.Ink : Theme.Soft);
            g.DrawString(_items[i], Font, text, rect, format);
        }
    }

    private void LayoutChips(Graphics g)
    {
        _bounds.Clear();
        if (_items.Count == 0)
        {
            return;
        }

        const float gap = 5f;
        var widths = _items.Select(item => g.MeasureString(item, Font).Width).ToArray();
        var free = Width - widths.Sum() - gap * (_items.Count - 1);
        var pad = Math.Clamp(free / (_items.Count * 2f), 2f, 12f);
        var x = 0f;
        for (var i = 0; i < _items.Count; i++)
        {
            var w = widths[i] + pad * 2;
            _bounds.Add(new RectangleF(x, 1, w, Height - 3));
            x += w + gap;
        }
    }

    private int HitTest(Point point)
    {
        for (var i = 0; i < _bounds.Count; i++)
        {
            if (_bounds[i].Contains(point))
            {
                return i;
            }
        }

        return -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var hit = HitTest(e.Location);
        if (hit != _hover)
        {
            _hover = hit;
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = -1;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        var hit = HitTest(e.Location);
        if (hit >= 0 && hit != _selected)
        {
            _selected = hit;
            Invalidate();
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}

/// <summary>Hero card: the effect running on the keyboard (or the selected one, as a preview) with a play/stop button.</summary>
internal sealed class NowPlayingCard : Control
{
    private bool _hoverPlay;

    public event EventHandler? PlayClicked;

    public Func<EffectDef?> Running { get; set; } = () => null;
    public Func<EffectDef?> Selected { get; set; } = () => null;
    public Func<double> Intensity { get; set; } = () => 1.0;

    public NowPlayingCard()
    {
        SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Color.Transparent;
    }

    private RectangleF PlayButton => new(Width - 58, 14, 44, 44);

    /// <summary>True when the button would stop the running effect rather than start the selection.</summary>
    private bool WillStop
    {
        get
        {
            var running = Running();
            var selected = Selected();
            return running is not null && (selected is null || selected.Name == running.Name);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

        var running = Running();
        var shown = running ?? Selected();
        var zones = shown?.Frame(Ui.AnimationTime, 1.0) ?? [Theme.Muted, Theme.Muted, Theme.Muted, Theme.Muted];
        var ambient = Ui.Average(zones);

        var card = new RectangleF(0, 0, Width - 1, Height - 1);
        using var cardPath = Ui.RoundRect(card, 18);
        using (var fill = new SolidBrush(Theme.Glass))
        {
            g.FillPath(fill, cardPath);
        }

        // Ambient glow taking the effect's live color.
        g.SetClip(cardPath);
        using (var glowPath = new GraphicsPath())
        {
            glowPath.AddEllipse(Width * 0.35f, -Height * 0.9f, Width * 0.9f, Height * 1.9f);
            using var glow = new PathGradientBrush(glowPath)
            {
                CenterColor = Color.FromArgb(running is null ? 45 : 85, ambient),
                SurroundColors = [Color.FromArgb(0, ambient)]
            };
            g.FillPath(glow, glowPath);
        }

        g.ResetClip();
        using (var border = new Pen(Color.FromArgb(running is null ? 28 : 60, running is null ? Color.White : ambient)))
        {
            g.DrawPath(border, cardPath);
        }

        // State label.
        using var stateFont = new Font("Segoe UI Semibold", 7.5f);
        using var left = Ui.Format(ContentAlignment.MiddleLeft);
        var stateText = running is not null ? "●  EN COURS" : shown is not null ? "APERCU" : "AUCUN EFFET";
        using (var stateBrush = new SolidBrush(running is not null ? Theme.Mint : Theme.Muted))
        {
            g.DrawString(stateText, stateFont, stateBrush, new RectangleF(16, 12, Width - 90, 16), left);
        }

        // Effect name + group.
        using var nameFont = new Font("Segoe UI Variable Display", 16f, FontStyle.Bold);
        using var groupFont = new Font("Segoe UI", 8.5f);
        using (var nameBrush = new SolidBrush(Theme.Text))
        using (var groupBrush = new SolidBrush(Theme.Muted))
        {
            g.DrawString(shown?.Name ?? "Choisis un effet", nameFont, nameBrush, new RectangleF(14, 28, Width - 90, 30), left);
            g.DrawString(shown?.Group ?? "", groupFont, groupBrush, new RectangleF(16, 56, Width - 90, 16), left);
        }

        // Play / stop button.
        var button = PlayButton;
        var stop = WillStop;
        var accent = stop ? Theme.Rose : Theme.Text;
        using (var buttonFill = new SolidBrush(Color.FromArgb(_hoverPlay ? 70 : 40, accent)))
        using (var buttonBorder = new Pen(Color.FromArgb(_hoverPlay ? 170 : 110, accent), 1.2f))
        {
            g.FillEllipse(buttonFill, button);
            g.DrawEllipse(buttonBorder, button);
        }

        using (var glyph = new SolidBrush(Theme.Text))
        {
            var cx = button.X + button.Width / 2f;
            var cy = button.Y + button.Height / 2f;
            if (stop)
            {
                using var square = Ui.RoundRect(new RectangleF(cx - 7, cy - 7, 14, 14), 3);
                g.FillPath(glyph, square);
            }
            else
            {
                g.FillPolygon(glyph, [new PointF(cx - 5, cy - 9), new PointF(cx + 10, cy), new PointF(cx - 5, cy + 9)]);
            }
        }

        // Keyboard visualization: 4 lighting zones of keycaps, plus the light bar underneath.
        var intensity = (float)Math.Clamp(0.25 + 0.75 * Intensity(), 0.25, 1.0);
        var keyboard = new RectangleF(14, 78, Width - 28, 24);
        Ui.DrawKeyboard(g, keyboard, zones, intensity);
        Ui.DrawLightBar(g, new RectangleF(40, keyboard.Bottom + 7, Width - 80, 4), zones, 8f, intensity);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var hover = PlayButton.Contains(e.Location);
        if (hover != _hoverPlay)
        {
            _hoverPlay = hover;
            Cursor = hover ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hoverPlay = false;
        Invalidate();
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (PlayButton.Contains(e.Location))
        {
            PlayClicked?.Invoke(this, EventArgs.Empty);
        }
    }
}

/// <summary>Scrollable two-column grid of animated effect tiles.</summary>
internal sealed class EffectGridView : Control
{
    private const int Columns = 2;
    private const int TileHeight = 70;
    private const int Gap = 8;
    private readonly List<EffectDef> _items = [];
    private int _selected = -1;
    private int _hover = -1;
    private int _scroll;

    public event EventHandler? SelectedIndexChanged;
    public event EventHandler? ItemActivated;

    public Func<EffectDef, bool> IsActive { get; set; } = _ => false;
    public Func<EffectDef, bool> IsFavorite { get; set; } = _ => false;
    public IReadOnlyList<EffectDef> Items => _items;
    public EffectDef? SelectedItem => _selected >= 0 && _selected < _items.Count ? _items[_selected] : null;

    public int SelectedIndex
    {
        get => _selected;
        set
        {
            var next = _items.Count == 0 ? -1 : Math.Clamp(value, 0, _items.Count - 1);
            if (next == _selected)
            {
                return;
            }

            _selected = next;
            EnsureVisible(next);
            Invalidate();
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public EffectGridView()
    {
        SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        BackColor = Color.Transparent;
        TabStop = true;
        Font = new Font("Segoe UI Semibold", 9.75f);
    }

    public void SetItems(IEnumerable<EffectDef> items)
    {
        _items.Clear();
        _items.AddRange(items);
        _selected = -1;
        _hover = -1;
        _scroll = 0;
        Invalidate();
    }

    private float TileWidth => (Width - 8 - Gap * (Columns - 1)) / (float)Columns;
    private int Rows => (_items.Count + Columns - 1) / Columns;
    private int ContentHeight => Math.Max(0, Rows * (TileHeight + Gap) - Gap);
    private int MaxScroll => Math.Max(0, ContentHeight - Height);

    private RectangleF TileBounds(int index)
    {
        var row = index / Columns;
        var col = index % Columns;
        return new RectangleF(col * (TileWidth + Gap), row * (TileHeight + Gap) - _scroll, TileWidth, TileHeight);
    }

    private void EnsureVisible(int index)
    {
        if (index < 0)
        {
            return;
        }

        var top = index / Columns * (TileHeight + Gap);
        if (top < _scroll)
        {
            _scroll = top;
        }
        else if (top + TileHeight > _scroll + Height)
        {
            _scroll = top + TileHeight - Height;
        }

        _scroll = Math.Clamp(_scroll, 0, MaxScroll);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        using var small = new Font("Segoe UI", 8f);
        using var left = Ui.Format(ContentAlignment.MiddleLeft);

        for (var i = 0; i < _items.Count; i++)
        {
            var tile = TileBounds(i);
            if (tile.Bottom < 0)
            {
                continue;
            }

            if (tile.Top > Height)
            {
                break;
            }

            var effect = _items[i];
            var active = IsActive(effect);
            var selected = i == _selected;
            var zones = effect.Frame(Ui.AnimationTime, 1.0);
            var ambient = Ui.Average(zones);

            using var path = Ui.RoundRect(new RectangleF(tile.X + 0.5f, tile.Y + 0.5f, tile.Width - 1, tile.Height - 1), 14);
            var fillAlpha = selected ? 34 : i == _hover ? 26 : 16;
            using (var fill = new SolidBrush(Color.FromArgb(fillAlpha, 255, 255, 255)))
            {
                g.FillPath(fill, path);
            }

            if (active)
            {
                // The running effect glows with its own colors.
                g.SetClip(path);
                using var glowPath = new GraphicsPath();
                glowPath.AddEllipse(tile.X - tile.Width * 0.2f, tile.Y - tile.Height, tile.Width * 1.4f, tile.Height * 1.6f);
                using var glow = new PathGradientBrush(glowPath)
                {
                    CenterColor = Color.FromArgb(70, ambient),
                    SurroundColors = [Color.FromArgb(0, ambient)]
                };
                g.FillPath(glow, glowPath);
                g.ResetClip();
            }

            var borderColor = active ? Color.FromArgb(150, ambient)
                : selected ? Color.FromArgb(Focused ? 120 : 70, 255, 255, 255)
                : Color.FromArgb(22, 255, 255, 255);
            using (var border = new Pen(borderColor, active || selected ? 1.4f : 1f))
            {
                g.DrawPath(border, path);
            }

            Ui.DrawLightBar(g, new RectangleF(tile.X + 12, tile.Y + 12, tile.Width - 24, 8), zones, 4f, active || selected || i == _hover ? 1f : 0.75f);

            using (var name = new SolidBrush(Theme.Text))
            {
                g.DrawString(effect.Name, Font, name, new RectangleF(tile.X + 10, tile.Y + 26, tile.Width - 20, 22), left);
            }

            var meta = active ? "●  en cours" : IsFavorite(effect) ? $"★  {effect.Group}" : effect.Group;
            using (var metaBrush = new SolidBrush(active ? Theme.Mint : Theme.Muted))
            {
                g.DrawString(meta, small, metaBrush, new RectangleF(tile.X + 11, tile.Y + 46, tile.Width - 20, 16), left);
            }
        }

        if (MaxScroll > 0)
        {
            var track = Height - 8f;
            var thumbHeight = Math.Max(28f, track * Height / ContentHeight);
            var thumbTop = 4 + (track - thumbHeight) * _scroll / MaxScroll;
            using var thumbPath = Ui.RoundRect(new RectangleF(Width - 4, thumbTop, 3, thumbHeight), 1.5f);
            using var thumb = new SolidBrush(Color.FromArgb(80, 255, 255, 255));
            g.FillPath(thumb, thumbPath);
        }
    }

    private int HitTest(Point point)
    {
        for (var i = 0; i < _items.Count; i++)
        {
            if (TileBounds(i).Contains(point))
            {
                return i;
            }
        }

        return -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var hit = HitTest(e.Location);
        if (hit != _hover)
        {
            _hover = hit;
            Cursor = hit >= 0 ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = -1;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        Focus();
        var hit = HitTest(e.Location);
        if (hit >= 0)
        {
            SelectedIndex = hit;
        }
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (HitTest(e.Location) >= 0)
        {
            ItemActivated?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if ((ModifierKeys & Keys.Control) != Keys.Control)
        {
            _scroll = Math.Clamp(_scroll - Math.Sign(e.Delta) * (TileHeight + Gap) / 2, 0, MaxScroll);
            _hover = HitTest(PointToClient(MousePosition));
            Invalidate();
        }

        base.OnMouseWheel(e);
    }

    protected override bool IsInputKey(Keys keyData) =>
        keyData is Keys.Up or Keys.Down or Keys.Left or Keys.Right or Keys.PageUp or Keys.PageDown or Keys.Home or Keys.End
        || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var current = Math.Max(0, _selected);
        var page = Math.Max(1, Height / (TileHeight + Gap)) * Columns;
        int? next = e.KeyCode switch
        {
            Keys.Left => current - 1,
            Keys.Right => current + 1,
            Keys.Up => current - Columns,
            Keys.Down => current + Columns,
            Keys.PageUp => current - page,
            Keys.PageDown => current + page,
            Keys.Home => 0,
            Keys.End => _items.Count - 1,
            _ => null
        };

        if (next is { } index)
        {
            SelectedIndex = Math.Clamp(index, 0, Math.Max(0, _items.Count - 1));
            e.Handled = true;
        }

        base.OnKeyDown(e);
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        Invalidate();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        Invalidate();
    }
}

internal sealed class PillButton : Button
{
    private bool _hover;
    private bool _pressed;

    /// <summary>Draw only the text (and a faint hover fill), e.g. for the close button.</summary>
    public bool Ghost { get; set; }

    /// <summary>Show a small accent dot before the text.</summary>
    public bool ShowDot { get; set; }

    /// <summary>When set, the dot follows this effect's live colors.</summary>
    public EffectDef? PreviewEffect { get; set; }

    public PillButton()
    {
        SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        UseVisualStyleBackColor = false;
    }

    /// <summary>Accent color of the button (its background stays transparent).</summary>
    public Color Accent { get; set; } = Theme.Cyan;

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; _pressed = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { _pressed = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; Invalidate(); base.OnMouseUp(e); }

    protected override void OnPaintBackground(PaintEventArgs pevent)
    {
        // Let the parent (glass) show through.
        if (Parent is not null)
        {
            InvokePaintBackground(Parent, pevent);
        }
    }

    protected override void OnPaint(PaintEventArgs pevent)
    {
        var g = pevent.Graphics;
        OnPaintBackground(pevent);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var path = Ui.RoundRect(rect, Math.Min(10f, rect.Height / 2f));

        if (Ghost)
        {
            if (_hover)
            {
                using var hoverFill = new SolidBrush(Color.FromArgb(_pressed ? 50 : 30, 255, 255, 255));
                g.FillPath(hoverFill, path);
            }
        }
        else
        {
            var alpha = _pressed ? 90 : _hover ? 64 : 38;
            using var fill = new SolidBrush(Color.FromArgb(alpha, Accent));
            using var border = new Pen(Color.FromArgb(_hover ? 150 : 90, Accent), 1f);
            g.FillPath(fill, path);
            g.DrawPath(border, path);
        }

        using var format = Ui.Format(ContentAlignment.MiddleCenter);
        using var textBrush = new SolidBrush(Ghost ? (_hover ? Theme.Text : Theme.Muted) : Theme.Text);
        if (ShowDot)
        {
            var textWidth = g.MeasureString(Text, Font).Width;
            var start = (Width - textWidth - 12) / 2f;
            var dotColor = PreviewEffect is { } fx ? Ui.Average(fx.Frame(Ui.AnimationTime, 1.0)) : Accent;
            using var halo = new SolidBrush(Color.FromArgb(70, dotColor));
            using var dot = new SolidBrush(dotColor);
            g.FillEllipse(halo, start - 3, Height / 2f - 6.5f, 13, 13);
            g.FillEllipse(dot, start, Height / 2f - 3.5f, 7, 7);
            using var left = Ui.Format(ContentAlignment.MiddleLeft);
            g.DrawString(Text, Font, textBrush, new RectangleF(start + 12, 0, textWidth + 4, Height), left);
        }
        else
        {
            g.DrawString(Text, Font, textBrush, new RectangleF(0, 0, Width, Height - 1), format);
        }
    }
}

internal sealed class IntensitySlider : Control
{
    private int _value;
    private bool _dragging;

    public event EventHandler<int>? ValueChanged;
    public int Minimum { get; set; }
    public int Maximum { get; set; } = 100;

    public int Value
    {
        get => _value;
        set
        {
            var next = Math.Clamp(value, Minimum, Maximum);
            if (_value == next)
            {
                return;
            }

            _value = next;
            ValueChanged?.Invoke(this, _value);
            Invalidate();
        }
    }

    public IntensitySlider()
    {
        SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Color.Transparent;
        Cursor = Cursors.Hand;
        Height = 32;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var track = new RectangleF(8, Height / 2f - 3, Width - 16, 6);
        var ratio = Maximum == Minimum ? 0 : (_value - Minimum) / (float)(Maximum - Minimum);
        var fill = new RectangleF(track.X, track.Y, Math.Max(6, track.Width * ratio), track.Height);
        var knobX = track.X + track.Width * ratio;

        using var trackPath = Ui.RoundRect(track, 3);
        using var trackBrush = new SolidBrush(Color.FromArgb(40, 255, 255, 255));
        e.Graphics.FillPath(trackBrush, trackPath);

        using var fillPath = Ui.RoundRect(fill, 3);
        using var fillBrush = new LinearGradientBrush(new RectangleF(track.X, track.Y, track.Width, track.Height), Theme.Cyan, Theme.Grape, LinearGradientMode.Horizontal);
        e.Graphics.FillPath(fillBrush, fillPath);

        using var glow = new SolidBrush(Color.FromArgb(50, Theme.Cyan));
        using var knob = new SolidBrush(Color.White);
        e.Graphics.FillEllipse(glow, knobX - 11, Height / 2f - 11, 22, 22);
        e.Graphics.FillEllipse(knob, knobX - 7, Height / 2f - 7, 14, 14);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        _dragging = true;
        Capture = true;
        UpdateFromMouse(e.X);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_dragging)
        {
            UpdateFromMouse(e.X);
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        _dragging = false;
        Capture = false;
        UpdateFromMouse(e.X);
    }

    private void UpdateFromMouse(int x)
    {
        var ratio = Math.Clamp((x - 8) / (float)Math.Max(1, Width - 16), 0f, 1f);
        Value = Minimum + (int)Math.Round((Maximum - Minimum) * ratio);
    }
}

/// <summary>Translucent rounded card.</summary>
internal sealed class GlowPanel : Panel
{
    public GlowPanel()
    {
        SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Color.Transparent;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Ui.RoundRect(new RectangleF(0, 0, Width - 1, Height - 1), 14);
        using var fill = new SolidBrush(Theme.Glass);
        using var border = new Pen(Theme.GlassBorder);
        e.Graphics.FillPath(fill, path);
        e.Graphics.DrawPath(border, path);
        base.OnPaint(e);
    }
}

internal sealed record EffectDef(
    string Name,
    string Group,
    string Description,
    string FileName,
    string Arguments,
    Color Accent,
    Func<double, double, Color[]> Frame);

internal sealed record GameProfile(
    string Name,
    string[] ProcessNames,
    string EffectName);

internal static class GameProfileCatalog
{
    public static List<GameProfile> Build() =>
    [
        new("Cyberpunk 2077", ["Cyberpunk2077"], "Cyberpunk"),
        new("GTA V / GTA VI", ["GTA5", "GTA5_Enhanced", "GTA6"], "Wanted Level"),
        new("Forza Horizon", ["ForzaHorizon4", "ForzaHorizon5"], "Festival"),
        new("Watch Dogs", ["WatchDogs", "WatchDogs2", "WatchDogsLegion"], "DedSec Glitch"),
        new("Red Dead Redemption 2", ["RDR2"], "Frontier Dust"),
        new("Minecraft Bedrock", ["Minecraft.Windows"], "Overworld"),
        new("Fortnite", ["FortniteClient-Win64-Shipping"], "Storm Zone"),
        new("Valorant", ["VALORANT-Win64-Shipping"], "Spike Plant"),
        new("League of Legends", ["League of Legends"], "Hextech"),
        new("Counter-Strike 2", ["cs2"], "T vs CT"),
        new("Rocket League", ["RocketLeague"], "Kickoff"),
        new("Call of Duty", ["cod", "cod24-cod", "ModernWarfare"], "Tactical Ops"),
        new("Elden Ring", ["eldenring"], "Golden Grace"),
        new("Apex Legends", ["r5apex", "r5apex_dx12"], "Arena Red"),
        new("Overwatch 2", ["Overwatch"], "Payload"),
        new("Death Stranding", ["ds", "DeathStranding"], "Strand")
    ];
}

internal static class StartupManager
{
    private const string ShortcutName = "ASUS Keyboard FX.lnk";

    public static bool IsEnabled() => File.Exists(ShortcutPath);

    public static void Enable(string baseDir)
    {
        var target = ResolveLaunchTarget(baseDir);
        var shellType = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("WScript.Shell unavailable");
        dynamic shell = Activator.CreateInstance(shellType) ?? throw new InvalidOperationException("Unable to create shell shortcut");
        dynamic shortcut = shell.CreateShortcut(ShortcutPath);
        shortcut.TargetPath = target;
        shortcut.Arguments = "";
        shortcut.WorkingDirectory = baseDir;
        shortcut.IconLocation = target;
        shortcut.Description = "Launch ASUS Keyboard FX at Windows startup";
        shortcut.Save();
    }

    public static void Disable()
    {
        if (File.Exists(ShortcutPath))
        {
            File.Delete(ShortcutPath);
        }
    }

    private static string ShortcutPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), ShortcutName);

    private static string ResolveLaunchTarget(string baseDir)
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "AsusKeyboardFx.exe"),
            Path.Combine(baseDir, "app", "AsusKeyboardFx.exe"),
            Path.Combine(baseDir, "rgb-control-ui", "bin", "Release", "net8.0-windows", "win-x64", "publish", "AsusKeyboardFx.exe")
        };

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException("AsusKeyboardFx.exe introuvable. Publie l'application avant d'activer le demarrage Windows.");
    }
}

internal static class EffectCatalog
{
    public static readonly EffectDef Placeholder = Make(
        "Apercu",
        "Studio",
        "Preview",
        "python",
        "set_white.py",
        ["#38bdf8", "#f97316", "#22c55e", "#f43f5e"],
        Ui.SlowOrbit);

    public static List<EffectDef> Build() =>
    [
        Make("Daily Mirror", "Live", "Ambilight doux et naturel, moins sensible aux petites variations.", "dotnet", @".\csharp-ambient\bin\Release\net8.0-windows\AmbientBar.dll --profile daily", ["#38bdf8","#1d4ed8","#7c3aed","#f472b6"], Ui.SlowOrbit),
        Make("Mirror", "Live", "Reflet gauche-droite de l'ecran entier sur les 4 zones.", "dotnet", @".\csharp-ambient\bin\Release\net8.0-windows\AmbientBar.dll --mirror --screen-mode full --fps 26 --threshold 2 --samples-x 8 --samples-y 5 --saturation-boost 3.0 --value-boost 0.88 --smoothing 0.24", ["#2563eb","#06b6d4","#ec4899","#f97316"], Ui.Mirror),
        Make("Cinema Glow", "Live", "Ambilight plus doux, stable, parfait pour films et YouTube.", "dotnet", @".\csharp-ambient\bin\Release\net8.0-windows\AmbientBar.dll --screen-mode vibrant --fps 22 --threshold 4 --samples-x 8 --samples-y 5 --saturation-boost 2.7 --value-boost 0.78 --neutral-threshold 32 --color-bias 3.0 --smoothing 0.38", ["#f59e0b","#ef4444","#38bdf8","#1e293b"], Ui.Breath),
        Make("Audio Pulse", "Live", "Reagit au son du PC, plutot pour musique et videos.", "dotnet", @".\csharp-audio\bin\Release\net8.0-windows\AudioReactive.dll --style fire", ["#ff5a14","#ffb21e","#fff0b8","#b91c1c"], Ui.Breath),

        Make("K2000", "Classiques", "Scanner rouge plus lent et lisible.", "python", "k2000.py --speed 0.18 --tail 0.30", ["#ff3b30"], Ui.Scanner),
        Make("Police", "Classiques", "Gyrophare rouge et bleu, reserve aux alertes/actions.", "python", "police.py --speed 0.22 --pause 0.11", ["#ef4444","#2563eb"], Ui.Police),
        Make("Prism Flow", "Classiques", "Arc-en-ciel fluide et moins nerveux.", "python", "prism_flow.py --speed 0.16", ["#ff4646","#ffb43c","#ffe65a","#46dc78"], Ui.Prism),
        Make("Stack Fall", "Classiques", "Empilement gauche-droite facon Tetris.", "python", "stack_fall.py --speed 0.28 --low-glow 0.10", ["#22c55e","#facc15","#fb7185","#38bdf8"], Ui.StackRows),
        Make("Ice Scanner", "Classiques", "Scanner bleu glace, version froide du K2000.", "python", "ice_scanner.py --speed 0.16 --tail 0.30", ["#7dd3fc"], Ui.Scanner),

        Make("Cyberpunk", "Neon", "Cyan, magenta et violet, plus stable qu'avant.", "python", "cyberpunk.py --speed 0.16", ["#00eaff","#ff3bf4","#7c3aed","#ffffff"], Ui.Neon),
        Make("Neon Comet", "Neon", "Comete blanche avec trainee cyan magenta.", "python", "neon_comet.py --speed 0.13", ["#ffffff","#00eaff","#ff2cf0","#7c3aed"], Ui.Comet),
        Make("Matrix Rain", "Neon", "Pluie digitale laterale adaptee aux 4 zones.", "python", "matrix_rain.py --speed 0.12", ["#22ff6e","#beff5a","#003010","#001208"], Ui.Matrix),
        Make("VHS Neon", "Neon", "Cyan et magenta facon cassette 80s, avec coupures.", "python", "vhs_neon.py --speed 0.20", ["#00eaff","#ff2cf0","#ffffff","#7c3aed"], Ui.Neon),

        Make("Lava Wave", "Ambiance", "Chaud, braise et vague orange plus lente.", "python", "lava_wave.py --speed 0.18", ["#ff461e","#ffaa1e","#fff5b4","#b91c1c"], Ui.Breath),
        Make("Aurora Drift", "Ambiance", "Cyan, vert et violet, doux pour usage long.", "python", "aurora_drift.py --speed 0.22", ["#46dcff","#50ffaa","#966eff","#e0fbff"], Ui.SlowOrbit),
        Make("Deep Ocean", "Ambiance", "Bleu profond avec reflets froids.", "python", "deep_ocean.py --speed 0.22", ["#1446b4","#28b4e6","#d2f0ff","#0f172a"], Ui.Wave),
        Make("Storm Mode", "Ambiance", "Orage bleu avec flashs plus espacés.", "python", "storm_mode.py --speed 0.22", ["#1d4ed8","#93c5fd","#f8fafc","#0f172a"], Ui.Storm),
        Make("Ember Rain", "Ambiance", "Braises qui tombent doucement sur fond sombre.", "python", "ember_rain.py --speed 0.12", ["#ff5a14","#ffb21e","#3b0d05","#7f1d1d"], Ui.Wave),

        Make("Vice Beach", "Jeux", "Coucher de soleil neon facon GTA VI : rose, orange, lagon, et un flash police de temps en temps.", "python", "vice_beach.py --speed 0.06 --wanted-every 18", ["#ff2e88","#ff7832","#ffc857","#19d3c5","#6e28a0"], Ui.Vice),
        Make("Wanted Level", "Jeux", "Lit les etoiles de recherche de GTA a l'ecran et fait flasher le clavier facon police. Lecture d'ecran seulement, rien dans le jeu.", "python", "game_hud.py --profile gta5", ["#ff1428","#1446ff"], Ui.Police),
        Make("Festival", "Jeux", "Festival de course : rose, orange et cyan qui defilent (Forza Horizon).", "python", "game_theme.py --theme festival", ["#ff2d95","#ff8a00","#00d4ff","#7c3aed"], Ui.SlowOrbit),
        Make("Overworld", "Jeux", "Herbe, terre et ciel en douceur (Minecraft).", "python", "game_theme.py --theme overworld", ["#5fbf3a","#8b5a2b","#7ec8ff","#3a7d24"], Ui.SlowOrbit),
        Make("Storm Zone", "Jeux", "Violet tempete avec eclairs jaunes (Fortnite).", "python", "game_theme.py --theme storm-zone", ["#8a2be2","#2f6bff","#ffd400","#c026d3"], Ui.Breath),
        Make("Spike Plant", "Jeux", "Rouge tactique sur fond sombre, flash blanc regulier (Valorant).", "python", "game_theme.py --theme spike", ["#ff4655","#0f1923","#ece8e1","#ff4655"], Ui.Breath),
        Make("Hextech", "Jeux", "Or et bleu hextech (League of Legends).", "python", "game_theme.py --theme hextech", ["#c8aa6e","#0ac8b9","#005a82","#f0e6d2"], Ui.SlowOrbit),
        Make("T vs CT", "Jeux", "Orange terroriste a gauche, bleu CT a droite (Counter-Strike 2).", "python", "game_theme.py --theme t-vs-ct", ["#e0a526","#5d79ae"], Ui.Split),
        Make("Kickoff", "Jeux", "Equipe orange contre equipe bleue (Rocket League).", "python", "game_theme.py --theme kickoff", ["#ff8a00","#1e7bff"], Ui.Split),
        Make("Tactical Ops", "Jeux", "Vert militaire et ambre (Call of Duty).", "python", "game_theme.py --theme warzone", ["#9acd32","#3b4a2a","#ffb000","#1a1f14"], Ui.Breath),
        Make("Golden Grace", "Jeux", "Lueur doree qui vacille (Elden Ring).", "python", "game_theme.py --theme erdtree", ["#ffcc4d","#c9851a","#fff1b8","#5a3a0a"], Ui.Solar),
        Make("Arena Red", "Jeux", "Rouge et orange d'arene, flash blanc (Apex Legends).", "python", "game_theme.py --theme apex", ["#da292a","#ff7a00","#f5f5f5","#2b0707"], Ui.Breath),
        Make("Payload", "Jeux", "Orange, blanc et bleu (Overwatch 2).", "python", "game_theme.py --theme payload", ["#f99e1a","#ffffff","#218ffe","#43484c"], Ui.SlowOrbit),
        Make("Strand", "Jeux", "Bleu brume et or chiral, tres calme (Death Stranding).", "python", "game_theme.py --theme strand", ["#9fb4c7","#d4af37","#1c2a39","#6b8fb3"], Ui.SlowOrbit),
        Make("Radar Sweep", "Jeux", "Balayage tactique vert cyan ralenti.", "python", "radar_sweep.py --speed 0.12", ["#32ffa0","#00beff","#001218","#0f766e"], Ui.Radar),
        Make("Afterburner", "Jeux", "Orange reacteur, bon pour course et action.", "python", "afterburner.py --speed 0.18", ["#ff4d00","#ffb000","#fff1b8","#3b1300"], Ui.Comet),
        Make("Frontier Dust", "Jeux", "Ambiance western poussiereuse pour RDR2.", "python", "frontier_dust.py --speed 0.24", ["#d97706","#92400e","#fde68a","#451a03"], Ui.Wave),
        Make("DedSec Glitch", "Jeux", "Hacking cyan rouge, moins brutal.", "python", "dedsec_glitch.py --speed 0.16", ["#06b6d4","#ef4444","#111827","#f8fafc"], Ui.Police)
    ];

    private static EffectDef Make(string name, string group, string description, string fileName, string arguments, string[] palette, Func<Color[], double, double, Color[]> frame)
    {
        var colors = palette.Select(ColorTranslator.FromHtml).ToArray();
        return new EffectDef(name, group, description, fileName, arguments, colors[0], (t, i) => frame(colors, t, i));
    }
}

internal static class Ui
{
    public static GraphicsPath RoundRect(RectangleF rect, float radius)
    {
        var diameter = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(rect.X, rect.Y, diameter, diameter, 180, 90);
        path.AddArc(rect.Right - diameter, rect.Y, diameter, diameter, 270, 90);
        path.AddArc(rect.Right - diameter, rect.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(rect.X, rect.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    /// <summary>Shared clock (seconds) for all live previews, advanced by the panel timer.</summary>
    public static double AnimationTime { get; set; }

    public static Color Average(IReadOnlyList<Color> colors)
    {
        if (colors.Count == 0)
        {
            return Color.Black;
        }

        // Brightest-weighted average so dark zones don't wash the dot out.
        double r = 0, g = 0, b = 0, w = 0;
        foreach (var c in colors)
        {
            var weight = 0.15 + Math.Max(c.R, Math.Max(c.G, c.B)) / 255.0;
            r += c.R * weight; g += c.G * weight; b += c.B * weight; w += weight;
        }

        return Color.FromArgb((int)(r / w), (int)(g / w), (int)(b / w));
    }

    /// <summary>Draw a stylized keyboard: rows of keycaps lit by the 4 lighting zones.</summary>
    public static void DrawKeyboard(Graphics g, RectangleF rect, IReadOnlyList<Color> zones, float strength)
    {
        if (zones.Count == 0)
        {
            return;
        }

        const int rows = 3;
        const int columns = 16;
        const float gap = 2f;
        var keyWidth = (rect.Width - gap * (columns - 1)) / columns;
        var keyHeight = (rect.Height - gap * (rows - 1)) / rows;
        using var off = new SolidBrush(Color.FromArgb(22, 255, 255, 255));
        for (var row = 0; row < rows; row++)
        {
            for (var col = 0; col < columns; col++)
            {
                var zone = zones[Math.Min(zones.Count - 1, col * zones.Count / columns)];
                var key = new RectangleF(rect.X + col * (keyWidth + gap), rect.Y + row * (keyHeight + gap), keyWidth, keyHeight);
                using var keyPath = RoundRect(key, 2.2f);
                using var lit = new SolidBrush(Color.FromArgb((int)(235 * strength), zone));
                g.FillPath(off, keyPath);
                g.FillPath(lit, keyPath);
            }
        }
    }

    /// <summary>Draw the 4 light-bar zones as rounded segments with a soft glow.</summary>
    public static void DrawLightBar(Graphics g, RectangleF rect, IReadOnlyList<Color> zones, float gap, float strength = 1f)
    {
        if (zones.Count == 0)
        {
            return;
        }

        var count = zones.Count;
        var segment = (rect.Width - gap * (count - 1)) / count;
        for (var i = 0; i < count; i++)
        {
            var zone = zones[i];
            var x = rect.X + i * (segment + gap);
            var seg = new RectangleF(x, rect.Y, segment, rect.Height);
            var glowRect = RectangleF.Inflate(seg, rect.Height * 0.45f, rect.Height * 0.45f);
            var luminance = Math.Max(zone.R, Math.Max(zone.G, zone.B)) / 255f;
            using (var glowPath = RoundRect(glowRect, glowRect.Height / 2f))
            using (var glow = new SolidBrush(Color.FromArgb((int)(55 * luminance * strength), zone)))
            {
                g.FillPath(glow, glowPath);
            }

            using var segPath = RoundRect(seg, Math.Min(seg.Height, seg.Width) / 2.6f);
            using var off = new SolidBrush(Color.FromArgb(30, 255, 255, 255));
            using var fill = new SolidBrush(Color.FromArgb((int)(255 * strength), zone));
            g.FillPath(off, segPath);
            g.FillPath(fill, segPath);
        }
    }

    public static StringFormat Format(ContentAlignment alignment)
    {
        var format = new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter };
        format.Alignment = alignment switch
        {
            ContentAlignment.TopCenter or ContentAlignment.MiddleCenter or ContentAlignment.BottomCenter => StringAlignment.Center,
            ContentAlignment.TopRight or ContentAlignment.MiddleRight or ContentAlignment.BottomRight => StringAlignment.Far,
            _ => StringAlignment.Near
        };
        format.LineAlignment = alignment switch
        {
            ContentAlignment.TopLeft or ContentAlignment.TopCenter or ContentAlignment.TopRight => StringAlignment.Near,
            ContentAlignment.BottomLeft or ContentAlignment.BottomCenter or ContentAlignment.BottomRight => StringAlignment.Far,
            _ => StringAlignment.Center
        };
        return format;
    }

    public static Color Lighten(Color color, double amount)
    {
        var factor = Math.Clamp(amount, 0.0, 1.0);
        return Color.FromArgb(
            color.A,
            Math.Clamp((int)Math.Round(color.R + (255 - color.R) * factor), 0, 255),
            Math.Clamp((int)Math.Round(color.G + (255 - color.G) * factor), 0, 255),
            Math.Clamp((int)Math.Round(color.B + (255 - color.B) * factor), 0, 255));
    }

    public static Color[] Breath(Color[] colors, double t, double intensity)
    {
        var pulse = 0.34 + ((Math.Sin(t * 2.5) + 1.0) / 2.0) * 0.66;
        return Enumerable.Range(0, 4)
            .Select(i => Scale(colors[i % colors.Length], Math.Min(1.0, pulse * (0.82 + i * 0.05)) * intensity))
            .ToArray();
    }

    public static Color[] Scanner(Color[] colors, double t, double intensity)
    {
        var pos = ((Math.Sin(t * 2.4) + 1.0) / 2.0) * 3.0;
        return Enumerable.Range(0, 4)
            .Select(i => Scale(colors[0], Math.Max(0.08, 1.0 - Math.Abs(i - pos) * 0.62) * intensity))
            .ToArray();
    }

    public static Color[] Police(Color[] colors, double t, double intensity)
    {
        var phase = (int)(t * 5.5) % 4;
        return Enumerable.Range(0, 4).Select(i =>
        {
            var left = i < 2;
            var active = left ? phase is 0 or 1 : phase is 2 or 3;
            return Scale(left ? colors[0] : colors[Math.Min(1, colors.Length - 1)], (active ? 1.0 : 0.16) * intensity);
        }).ToArray();
    }

    public static Color[] Mirror(Color[] colors, double t, double intensity)
    {
        var shift = (Math.Sin(t * 1.5) + 1.0) / 2.0;
        return Enumerable.Range(0, 4)
            .Select(i => Blend(colors[i % colors.Length], colors[(i + 1) % colors.Length], shift, intensity))
            .ToArray();
    }

    public static Color[] Prism(Color[] colors, double t, double intensity)
    {
        return Enumerable.Range(0, 4)
            .Select(i => Blend(colors[(i + (int)t) % colors.Length], colors[(i + 1 + (int)t) % colors.Length], t % 1.0, intensity))
            .ToArray();
    }

    public static Color[] SlowOrbit(Color[] colors, double t, double intensity)
    {
        return Enumerable.Range(0, 4).Select(i =>
        {
            var ratio = (Math.Sin(t * 1.25 + i * 0.9) + 1.0) / 2.0;
            return Blend(colors[i % colors.Length], colors[(i + 1) % colors.Length], ratio, intensity);
        }).ToArray();
    }

    public static Color[] StackRows(Color[] colors, double t, double intensity)
    {
        var step = ((int)(t * 3.0)) % 8;
        var fillCount = (step % 4) + 1;
        var reverse = step >= 4;
        return Enumerable.Range(0, 4).Select(i =>
        {
            var active = reverse ? i >= 4 - fillCount : i < fillCount;
            return Scale(colors[(i + step) % colors.Length], (active ? 1.0 : 0.13) * intensity);
        }).ToArray();
    }

    public static Color[] Neon(Color[] colors, double t, double intensity)
    {
        return Enumerable.Range(0, 4).Select(i =>
        {
            var flicker = ((int)(t * 10 + i * 2) % 7 == 0) ? 1.0 : 0.48 + (Math.Sin(t * 3.0 + i) + 1.0) * 0.26;
            return Scale(colors[i % colors.Length], flicker * intensity);
        }).ToArray();
    }

    public static Color[] Comet(Color[] colors, double t, double intensity)
    {
        var pos = ((Math.Sin(t * 2.8) + 1.0) / 2.0) * 3.0;
        return Enumerable.Range(0, 4).Select(i =>
        {
            var distance = Math.Abs(i - pos);
            var color = distance < 0.5 ? colors[0] : colors[(i % (colors.Length - 1)) + 1];
            return Scale(color, Math.Max(0.12, 1.0 - distance * 0.55) * intensity);
        }).ToArray();
    }

    public static Color[] Matrix(Color[] colors, double t, double intensity)
    {
        return Enumerable.Range(0, 4).Select(i =>
        {
            var glitch = ((int)(t * 12 + i * 5) % 11) == 0;
            var factor = glitch ? 1.0 : 0.2 + ((Math.Sin(t * 4.4 - i * 1.1) + 1.0) / 2.0) * 0.56;
            return Scale(colors[glitch ? 1 : 0], factor * intensity);
        }).ToArray();
    }

    public static Color[] Wave(Color[] colors, double t, double intensity)
    {
        return Enumerable.Range(0, 4)
            .Select(i => Scale(colors[i % colors.Length], (0.35 + ((Math.Sin(t * 1.9 + i * 0.8) + 1.0) / 2.0) * 0.62) * intensity))
            .ToArray();
    }

    public static Color[] Storm(Color[] colors, double t, double intensity)
    {
        var flash = ((int)(t * 8) % 23) is 0 or 1;
        return Enumerable.Range(0, 4)
            .Select(i => Scale(flash && i is 1 or 2 ? colors[2] : colors[i % colors.Length], (flash ? 1.0 : 0.28 + i * 0.12) * intensity))
            .ToArray();
    }

    public static Color[] Solar(Color[] colors, double t, double intensity)
    {
        var flare = ((int)(t * 5) % 19) < 2;
        return Enumerable.Range(0, 4).Select(i =>
        {
            var color = flare && i is 1 or 2 ? colors[3] : BlendRaw(colors[2], colors[0], (Math.Sin(t * 1.8 + i) + 1.0) / 2.0);
            return Scale(color, (flare ? 1.0 : 0.48 + i * 0.08) * intensity);
        }).ToArray();
    }

    public static Color[] Vice(Color[] colors, double t, double intensity)
    {
        // Mirrors vice_beach.py: sunset drift, with a short red/blue "wanted" flash every 18 s.
        var phase = t % 18.0;
        if (phase < 1.6)
        {
            var redLeft = (int)(phase * 6) % 2 == 0;
            var red = Color.FromArgb(255, 20, 40);
            var blue = Color.FromArgb(20, 70, 255);
            var off = Color.Black;
            Color[] wanted = redLeft ? [red, red, off, off] : [off, off, blue, blue];
            return wanted.Select(c => Scale(c, intensity)).ToArray();
        }

        var swell = 0.78 + 0.22 * Math.Sin(t * 0.9);
        return Enumerable.Range(0, 4).Select(i =>
        {
            var position = (t * 0.18 + i * 0.55) % colors.Length;
            var index = (int)position;
            var color = BlendRaw(colors[index], colors[(index + 1) % colors.Length], position - index);
            return Scale(color, swell * intensity);
        }).ToArray();
    }

    public static Color[] Split(Color[] colors, double t, double intensity)
    {
        // Mirrors game_theme.py "split": team colors left vs right, breathing in turn.
        var wave = (Math.Sin(t * 1.6) + 1.0) / 2.0;
        var left = Scale(colors[0], (0.45 + 0.55 * wave) * intensity);
        var right = Scale(colors[1 % colors.Length], (1.0 - 0.55 * wave) * intensity);
        return [left, left, right, right];
    }

    public static Color[] Radar(Color[] colors, double t, double intensity)
    {
        var pos = ((Math.Sin(t * 2.0) + 1.0) / 2.0) * 3.0;
        return Enumerable.Range(0, 4)
            .Select(i => Scale(BlendRaw(colors[0], colors[1], i / 3.0), Math.Max(0.13, 1.0 - Math.Abs(i - pos) * 0.48) * intensity))
            .ToArray();
    }

    private static Color Scale(Color color, double factor) =>
        Color.FromArgb(
            Math.Clamp((int)Math.Round(color.R * factor), 0, 255),
            Math.Clamp((int)Math.Round(color.G * factor), 0, 255),
            Math.Clamp((int)Math.Round(color.B * factor), 0, 255));

    private static Color Blend(Color left, Color right, double ratio, double intensity) => Scale(BlendRaw(left, right, ratio), intensity);

    private static Color BlendRaw(Color left, Color right, double ratio)
    {
        var r = Math.Clamp(ratio, 0.0, 1.0);
        return Color.FromArgb(
            (int)Math.Round(left.R + (right.R - left.R) * r),
            (int)Math.Round(left.G + (right.G - left.G) * r),
            (int)Math.Round(left.B + (right.B - left.B) * r));
    }
}

internal static class Theme
{
    public static readonly Color Void = Color.FromArgb(4, 8, 13);
    public static readonly Color Deep = Color.FromArgb(6, 10, 16);
    public static readonly Color Card = Color.FromArgb(13, 18, 28);
    public static readonly Color Text = Color.FromArgb(241, 245, 249);
    public static readonly Color Muted = Color.FromArgb(148, 163, 184);
    public static readonly Color Soft = Color.FromArgb(191, 219, 254);
    public static readonly Color Cyan = Color.FromArgb(34, 211, 238);
    public static readonly Color CyanDeep = Color.FromArgb(14, 116, 144);
    public static readonly Color Mint = Color.FromArgb(52, 211, 153);
    public static readonly Color MintDeep = Color.FromArgb(16, 185, 129);
    public static readonly Color Orange = Color.FromArgb(249, 115, 22);
    public static readonly Color Rose = Color.FromArgb(244, 63, 94);
    public static readonly Color Grape = Color.FromArgb(124, 58, 237);
    public static readonly Color Danger = Color.FromArgb(153, 27, 27);
    public static readonly Color Border = Color.FromArgb(45, 55, 72);
    public static readonly Color Ink = Color.FromArgb(15, 23, 42);
    public static readonly Color Glass = Color.FromArgb(18, 255, 255, 255);
    public static readonly Color GlassTint = Color.FromArgb(170, 8, 12, 20);
    public static readonly Color GlassBorder = Color.FromArgb(28, 255, 255, 255);
}

/// <summary>Windows 11 acrylic backdrop, dark title bar and native rounded corners (falls back to a solid theme elsewhere).</summary>
internal static class Backdrop
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const int DwmwaSystemBackdropType = 38;
    private const int DwmwcpRound = 2;
    private const int DwmsbtTransientWindow = 3;

    /// <summary>System backdrops need Windows 11 22H2 (build 22621) or later.</summary>
    public static bool IsSupported => Environment.OSVersion.Version.Build >= 22621;

    public static bool TryApply(IntPtr handle, Color border)
    {
        if (!IsSupported)
        {
            return false;
        }

        try
        {
            var on = 1;
            DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkMode, ref on, sizeof(int));
            var corner = DwmwcpRound;
            DwmSetWindowAttribute(handle, DwmwaWindowCornerPreference, ref corner, sizeof(int));
            var colorRef = border.R | (border.G << 8) | (border.B << 16);
            DwmSetWindowAttribute(handle, DwmwaBorderColor, ref colorRef, sizeof(int));
            var margins = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            DwmExtendFrameIntoClientArea(handle, ref margins);
            var backdrop = DwmsbtTransientWindow;
            return DwmSetWindowAttribute(handle, DwmwaSystemBackdropType, ref backdrop, sizeof(int)) == 0;
        }
        catch (DllNotFoundException)
        {
            return false;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins
    {
        public int Left;
        public int Right;
        public int Top;
        public int Bottom;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);
}
