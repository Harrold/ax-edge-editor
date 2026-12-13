using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AxEdgeEditor.App.Resources;
using AxEdgeEditor.App.Services;
using AxEdgeEditor.Core.Backup;
using AxEdgeEditor.Core.Device;
using AxEdgeEditor.Core.Diagnostics;
using AxEdgeEditor.Core.Model;
using AxEdgeEditor.Core.Updates;
using AxEdgeEditor.Core.Protocol;
using AxEdgeEditor.Midi;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AxEdgeEditor.App.ViewModels;

public sealed partial class ProgramListItem(int number, string name) : ObservableObject
{
    public int Number { get; } = number;
    public string NumberLabel => $"P{Number:000}";

    [ObservableProperty]
    public partial string Name { get; set; } = name;

    [ObservableProperty]
    public partial bool IsCurrent { get; set; }
}

public sealed partial class MainViewModel : ViewModelBase, IDisposable
{
    private Library? _library;
    private AxEdgeSession? _session;
    private LibraryViewModel? _libraryPage;
    private BackupsViewModel? _backupsPage;
    private SystemViewModel? _systemPage;
    private EffectCatalog? _catalog;

    public ObservableCollection<ProgramListItem> ProgramList { get; } = [];

    [ObservableProperty]
    public partial ViewModelBase? CurrentPage { get; set; }

    [ObservableProperty]
    public partial ProgramEditorViewModel? Editor { get; set; }

    partial void OnEditorChanged(ProgramEditorViewModel? value) => OnPropertyChanged(nameof(SaveLabel));

    public string SaveLabel => Editor is null ? Strings.Save : Localization.Format(Strings.SaveTo, Editor.NumberLabel);

    [ObservableProperty]
    public partial string Page { get; set; } = "program";

    [ObservableProperty]
    public partial string ConnectionLabel { get; set; } = Strings.NotConnected;

    /// <summary>Builds <see cref="ConnectionLabel"/> in the current language (re-run when the language changes).</summary>
    private Func<string> _connectionText = () => Strings.NotConnected;

    /// <summary>The connection in plain English for a bug report (the label above is translated).</summary>
    private string _unitInfo = "not connected";

    private void SetConnectionText(Func<string> text)
    {
        _connectionText = text;
        ConnectionLabel = text();
    }

    [ObservableProperty]
    public partial bool IsConnected { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial string? Message { get; set; }

    public bool IsProgramPage => Page == "program";
    public bool IsLibraryPage => Page == "library";
    public bool IsBackupsPage => Page == "backups";
    public bool IsSystemPage => Page == "system";

    partial void OnPageChanged(string value)
    {
        OnPropertyChanged(nameof(IsProgramPage));
        OnPropertyChanged(nameof(IsLibraryPage));
        OnPropertyChanged(nameof(IsBackupsPage));
        OnPropertyChanged(nameof(IsSystemPage));
        CurrentPage = value switch
        {
            "library" => _libraryPage ??= _library is null ? null : new LibraryViewModel(_library, n => _ = OpenProgramAsync(n),
                () => _session, OnProgramsWritten, StatusBar, n => _ = OpenToneEditorAsync(n)),
            "program" => Editor,
            "backups" => _backupsPage ??= new BackupsViewModel(() => _session,
                n => _library is { } lib && n <= lib.Programs.Count ? lib.Programs[n - 1].Name : null,
                (n, data) => OnProgramsWritten(new System.Collections.Generic.Dictionary<int, ProgramData> { [n] = data }),
                folder => _ = ReloadLibraryAsync(folder),
                () => _library?.PresetTones ?? [], StatusBar,
                n => _library is { } lib && n <= lib.Tones.Count ? lib.Tones[n - 1].Name : null,
                OnToneSaved),
            "system" => _systemPage ??= new SystemViewModel(() => _session, StatusBar, _catalog ??= DataFiles.EffectCatalog()),
            _ => new PlaceholderViewModel(Strings.NavSystem),
        };
    }

    [RelayCommand]
    private void Navigate(string page) => Page = page;

    // ---------------- update check ----------------

    /// <summary>A newer release than the one running, once the check at startup found it.</summary>
    [ObservableProperty]
    public partial ReleaseInfo? Update { get; set; }

    public bool HasUpdate => Update is not null;
    public string UpdateLabel => Update is { } u ? Localization.Format(Strings.UpdateAvailable, u.Tag.TrimStart('v')) : "";
    public string UpdateTip => Update is { } u ? Localization.Format(Strings.UpdateTip, AppVersion.Label, u.Tag.TrimStart('v')) : "";

    partial void OnUpdateChanged(ReleaseInfo? value)
    {
        OnPropertyChanged(nameof(HasUpdate));
        OnPropertyChanged(nameof(UpdateLabel));
        OnPropertyChanged(nameof(UpdateTip));
    }

    /// <summary>Raised once when a newer release is found (the window shows the dialog).</summary>
    public event Action<ReleaseInfo>? UpdateFound;

    /// <summary>
    /// Asks GitHub for the newest release in the background; quiet when offline. Local builds (1.0.0) don't check;
    /// AXEDGE_NO_UPDATE_CHECK=1 turns it off (the screenshot tool).
    /// </summary>
    public async Task CheckForUpdateAsync()
    {
        if (Environment.GetEnvironmentVariable("AXEDGE_NO_UPDATE_CHECK") == "1" || AppVersion.Current is not { } current) return;
        try
        {
            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            var latest = await ReleaseCheck.FetchLatestAsync(http);
            Log.Info("App", $"update check: running {current}, latest {latest?.Tag ?? "unknown"}");
            if (ReleaseCheck.NewerThan(current, latest) is { } newer) ShowUpdate(newer);
        }
        catch (Exception ex)
        {
            Log.Info("App", $"update check skipped: {ex.Message}");
        }
    }

    /// <summary>Marks the update in the sidebar and lets the window show the dialog.</summary>
    public void ShowUpdate(ReleaseInfo release)
    {
        Update = release;
        UpdateFound?.Invoke(release);
    }

    /// <summary>Opens a new GitHub issue with the version, system and unit filled in (status bar, Help menu).</summary>
    [RelayCommand]
    private void ReportProblem()
    {
        var url = BugReport.NewIssueUrl(_unitInfo);
        if (!Links.Open(url)) Message = Links.Issues;
    }

    [RelayCommand]
    private void OpenRelease()
    {
        var url = Update?.Url ?? ReleaseCheck.ReleasesPage;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Error("App", $"opening {url} failed", ex);
            Message = url;
        }
    }

    // Ctrl+Z / Ctrl+Y act on the program editor only while it is on screen
    [RelayCommand]
    private void Undo()
    {
        if (IsProgramPage) Editor?.UndoCommand.Execute(null);
    }

    [RelayCommand]
    private void Redo()
    {
        if (IsProgramPage) Editor?.RedoCommand.Execute(null);
    }
    // ---------------- keyboard shortcuts (see MainWindow.KeyBindings) ----------------

    /// <summary>Ctrl+S: save the open program, or start writing the system settings on the System screen.</summary>
    [RelayCommand]
    private async Task SaveShortcut()
    {
        if (IsSystemPage && _systemPage is { IsDirty: true } system) system.SaveCommand.Execute(null);
        else if (IsProgramPage && Editor is { IsDirty: true, IsVerifying: false } editor) await editor.SaveCommand.ExecuteAsync(null);
    }

    /// <summary>Ctrl+B: A/B – switch between hearing the saved version and the edits (live edit, program screen).</summary>
    [RelayCommand]
    private void CompareShortcut()
    {
        if (IsProgramPage) Editor?.ToggleCompareCommand.Execute(null);
    }

    /// <summary>PgUp / PgDn: previous / next program (on the program screen).</summary>
    [RelayCommand]
    private Task StepProgram(string direction) => !IsProgramPage || Editor is null ? Task.CompletedTask
        : direction == "next" ? NextProgramCommand.ExecuteAsync(null) : PreviousProgramCommand.ExecuteAsync(null);

    // ---------------- connection ----------------

    private readonly AppSettings _settings = AppSettings.Load();
    private string? _backupFolder;

    /// <summary>What the user can connect to: found MIDI devices (USB, Bluetooth) and the virtual unit.</summary>
    public ObservableCollection<ConnectionOption> Connections { get; } = [];

    [ObservableProperty]
    public partial ConnectionOption? CurrentConnection { get; set; }

    /// <summary>
    /// The hint under the connection list: Windows pairs over Bluetooth itself, macOS through Audio MIDI Setup,
    /// Linux is USB only (ALSA sequencer) for now.
    /// </summary>
    public string ConnectionHelp => OperatingSystem.IsWindows() ? Strings.ConnectionHelp
        : OperatingSystem.IsLinux() ? Strings.ConnectionHelpLinux
        : Strings.ConnectionHelpMac;

    /// <summary>The bar at the bottom of the window: what is happening right now.</summary>
    public StatusBarViewModel StatusBar { get; } = new();

    [RelayCommand]
    private async Task RefreshDevices()
    {
        using var op = StatusBar.Begin(Strings.StSearching);
        var devices = await MidiDevices.FindAllAsync();
        Log.Info("App", $"devices found: {(devices.Count == 0 ? "none" : string.Join(", ", devices.Select(d => $"{d.Name} ({d.Kind})")))}");
        op.Complete(Localization.Format(Strings.StFound, devices.Count));
        Connections.Clear();
        foreach (var d in devices) Connections.Add(ConnectionOption.ForDevice(d));
        if (_backupFolder is not null) Connections.Add(ConnectionOption.ForVirtual(_backupFolder));
        foreach (var c in Connections) c.IsCurrent = c.Key == CurrentConnection?.Key;
    }

    [RelayCommand]
    private async Task Connect(ConnectionOption option)
    {
        // reconnecting reloads the open program and the system settings
        if (!await ConfirmLeaveProgramAsync() || !await ConfirmLeaveSystemAsync()) return;
        Log.Info("App", $"connect clicked: {option.Name}");
        await ConnectAsync(option);
        if (_library is null)
        {
            // started without a unit and without a backup: nothing is loaded yet, so load it now
            if (_session is null) return;
            IsBusy = true;
            try
            {
                await LoadLibraryAsync();
            }
            catch (Exception ex)
            {
                Message = Localization.Format(Strings.StartupFailed, ex.Message);
                Log.Error("App", "loading the library after connecting failed", ex);
            }
            finally
            {
                IsBusy = false;
            }
            return;
        }
        if (Editor is not null) await OpenProgramAsync(Editor.Number, confirmed: true);
        StartExpansionTones();
        if (_session is { IsVirtual: false }) StartLibrarySync();
    }

    private async Task ConnectAsync(ConnectionOption option)
    {
        _syncCts?.Cancel(); // the background refresh talks to the old connection
        IsBusy = true;
        using var op = StatusBar.Begin(Localization.Format(Strings.StConnecting, option.Name));
        Log.Info("App", $"connecting to {option.Name}");
        try
        {
            _session?.Dispose();
            _session = null;
            IsConnected = false;
            _unitInfo = "not connected";
            _systemPage = null; // read again from the new connection

            if (option.Device is { } device)
            {
                // Writing verified on hardware (rename survives a power cycle). Saves back up the slot first.
                // open on the thread pool: WinRT Bluetooth objects set up on the UI thread delivered data late
                var transport = await Task.Run(() => device.OpenAsync(step => op.Step(step switch
                {
                    ConnectStep.RemovingOldPairing => Strings.StStepUnpair,
                    ConnectStep.Connecting => Strings.StStepConnect,
                    ConnectStep.Pairing => Strings.StStepPair,
                    _ => Strings.StStepMidi,
                })));
                _session = new AxEdgeSession(transport, writesEnabled: true);
                op.Step(Strings.StStepIdentify);
                Log.Info("App", $"identifying {device.Name}");
                var id = await Task.Run(() => _session.Identify());
                var kind = ConnectionOption.KindLabel(device.Kind);
                SetConnectionText(() => id is null
                    ? $"{device.Name} · {kind} · {Strings.ConnNoResponse}"
                    : $"{device.Name} · {kind} · fw {FormatFirmware(id.SoftwareRevision)}");
                _unitInfo = id is null ? $"AX-Edge (no identity reply) via {device.Kind}"
                    : $"AX-Edge fw {FormatFirmware(id.SoftwareRevision)} via {device.Kind}";
                if (id is null)
                    Message = Localization.Format(Strings.ConnNoIdentity, device.Name);
            }
            else if (option.BackupFolder is { } folder)
            {
                _session = new AxEdgeSession(VirtualAxEdge.FromBackup(folder), writesEnabled: true);
                SetConnectionText(() => Localization.Format(Strings.ConnVirtualLabel, Path.GetFileName(folder)));
                _unitInfo = "virtual unit (from a backup)";
            }

            IsConnected = _session is not null;
            Log.Info("App", $"connected: {ConnectionLabel}");
            CurrentConnection = option;
            foreach (var c in Connections) c.IsCurrent = c.Key == option.Key;
            _settings.LastConnection = option.Key;
            _settings.Save();
            op.Complete(Localization.Format(Strings.StConnected, ConnectionLabel, op.Seconds));
        }
        catch (Exception ex)
        {
            op.Fail(Localization.Format(Strings.ConnFailed, option.Name, ex.Message));
            SetConnectionText(() => Strings.NotConnected);
            _unitInfo = "not connected";
            Message = Localization.Format(Strings.ConnFailed, option.Name, ex.Message);
            Log.Error("App", $"connect to {option.Name} failed", ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Startup: load the newest backup as the offline library, then connect to the last used connection,
    /// else to an AX-Edge found over USB/Bluetooth, else to the virtual unit.
    /// </summary>
    public async Task InitializeAsync(string? backupFolder = null, bool virtualOnly = false)
    {
        _ = CheckForUpdateAsync();
        IsBusy = true;
        try
        {
            _backupFolder = backupFolder ?? BackupLocator.FindDefault();
            if (virtualOnly)
            {
                // tests/screenshots: never touch real hardware
                Connections.Clear();
                if (_backupFolder is not null) Connections.Add(ConnectionOption.ForVirtual(_backupFolder));
            }
            else
            {
                await RefreshDevices();
            }

            // A connected AX-Edge always wins (the last choice only decides USB vs. Bluetooth);
            // otherwise the last used connection, otherwise the virtual unit.
            var axEdge = Connections.Where(c => c.Device?.LooksLikeAxEdge == true).ToList();
            var choice = axEdge.FirstOrDefault(c => c.Key == _settings.LastConnection)
                         ?? axEdge.FirstOrDefault()
                         ?? Connections.FirstOrDefault(c => c.Key == _settings.LastConnection)
                         ?? Connections.FirstOrDefault(c => c.IsVirtual);
            Log.Info("App", $"startup: {Connections.Count} connection(s), choice: {choice?.Name ?? "none"}");
            if (choice is not null) await ConnectAsync(choice);
            IsBusy = true;
            await LoadLibraryAsync();
        }
        catch (Exception ex)
        {
            Message = Localization.Format(Strings.StartupFailed, ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Loads the library for the current connection (or the backup when there is none), fills the program list,
    /// opens P001 and, for the real unit, starts the background sync. Without a unit or a backup it only says so.
    /// </summary>
    private async Task LoadLibraryAsync()
    {
        // The real unit: the library it had last time (instant), refreshed from the unit in the background.
        // The virtual unit: the backup it plays.
        var real = _session is { IsVirtual: false };
        if (real) _library = await Task.Run(LibraryCache.Load);
        if (_library is null && _backupFolder is not null)
        {
            var name = Path.GetFileName(_backupFolder);
            using var op = StatusBar.Begin(Localization.Format(Strings.StLoadingLibrary, name));
            _library = await Task.Run(() => BackupReader.LoadLibrary(_backupFolder));
            op.Complete(Localization.Format(Strings.StLibraryLoaded, name, op.Seconds));
        }
        if (_library is null && _session is not null) _library = EmptyLibrary(); // the sync fills it in

        if (_library is not null)
        {
            _library.PresetTones = DataFiles.PresetTones();
            _library.ExpansionTones = _session is { IsVirtual: true } ? ExpansionToneList.Empty : ExpansionToneLibrary.Cached;
        }

        if (_library is null)
        {
            Message = Strings.NoUnitNoBackup;
            return;
        }
        if (Message == Strings.NoUnitNoBackup) Message = null;

        ProgramList.Clear();
        foreach (var slot in _library.Programs)
            ProgramList.Add(new ProgramListItem(slot.Number, slot.Name.Length > 0 ? slot.Name : "…"));
        await OpenProgramAsync(1);
        StartExpansionTones();
        if (real) StartLibrarySync();
    }

    /// <summary>
    /// Reads the tones of the installed expansions in the background (only a quick check when the cached list still
    /// matches), so the parts show their names and the tone browser offers them.
    /// </summary>
    private void StartExpansionTones()
    {
        if (_session is not { } session || _library is not { } library) return;
        _ = Task.Run(async () =>
        {
            var cached = !session.IsVirtual && ExpansionToneLibrary.Cached.Count > 0;
            using var op = cached ? null : StatusBar.Begin(Strings.StReadingExpansionTones);
            try
            {
                var list = await ExpansionToneLibrary.EnsureAsync(session, progress: op is null ? null : (done, total) => op.Report(done, total));
                op?.Complete(Localization.Format(Strings.StExpansionTonesRead, list.Count, list.Banks.Count, op.Seconds));
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (_library != library || ReferenceEquals(library.ExpansionTones, list)) return;
                    library.ExpansionTones = list;
                    Editor?.RefreshToneNames();
                    RefreshLibraryPage();
                });
            }
            catch (Exception ex)
            {
                Log.Warn("App", $"reading the expansion tones failed: {ex.Message}");
                op?.Fail(Localization.Format(Strings.StExpansionTonesFailed, ex.Message));
            }
        });
    }

    private static string FormatFirmware(byte[] rev) => rev.Length == 4 ? $"{rev[1]}.{rev[3]:00}" : Convert.ToHexString(rev);

    [RelayCommand]
    private Task OpenProgram(int number) => OpenProgramAsync(number);

    [RelayCommand]
    private Task PreviousProgram() => Editor is null ? Task.CompletedTask : OpenProgramAsync(Editor.Number == 1 ? 320 : Editor.Number - 1);

    [RelayCommand]
    private Task NextProgram() => Editor is null ? Task.CompletedTask : OpenProgramAsync(Editor.Number == 320 ? 1 : Editor.Number + 1);

    public Task OpenProgramAsync(int number) => OpenProgramAsync(number, confirmed: false);

    private async Task OpenProgramAsync(int number, bool confirmed)
    {
        if (_library is null) return;
        if (!confirmed && !await ConfirmLeaveProgramAsync()) return;
        IsBusy = true;
        var label = $"P{number:000}";
        using var op = StatusBar.Begin(Localization.Format(Strings.StLoadingProgram, label));
        try
        {
            var session = _session;
            var slot = _library.Programs[number - 1];
            var wasLive = Editor?.LiveEdit == true;
            var tab = Editor?.Tab ?? "parts"; // stay on the same tab when switching programs

            // A program read whole before (this session or an earlier one, via the cache) is shown at once and
            // checked against the unit in the background; editing waits for that check.
            ProgramEditorViewModel? shown = null;
            if (session is not null && slot.IsComplete)
            {
                shown = ShowEditor(number, slot.Data.Clone(), tab, verifying: true);
                op.Step(Localization.Format(Strings.StVerifyingProgram, label));
            }

            // Fresh from the unit when connected; otherwise from the library snapshot.
            var data = session is not null
                ? await Task.Run(() => session.ReadProgram(number, (done, total) => op.Report(done, total)))
                : slot.Data.Clone();

            if (shown is not null && Editor != shown)
            {
                op.Complete(); // another program was opened meanwhile
                return;
            }
            var editor = shown is not null && SameContent(shown.Program, data) ? shown : ShowEditor(number, data, tab, verifying: false);
            editor.IsVerifying = false;
            if (shown is not null && editor != shown)
            {
                Log.Info("App", $"{label} changed on the unit since it was cached – shown fresh");
                Message = Localization.Format(Strings.ProgramChangedOnUnit, label);
            }
            if (wasLive) editor.LiveEdit = true; // live edit follows to the next program, like the mobile editor
            op.Complete(Localization.Format(Strings.StProgramLoaded, label, data.Name, op.Seconds));
            if (session is { IsVirtual: false }) KnowWholeProgram(number, data);
        }
        catch (Exception ex)
        {
            op.Fail(Localization.Format(Strings.ProgramLoadFailed, number, ex.Message));
            Message = Localization.Format(Strings.ProgramLoadFailed, number, ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Slots were overwritten on the unit (restore, rearrangement): update library, sidebar and the open program.</summary>
    private void OnProgramsWritten(System.Collections.Generic.IReadOnlyDictionary<int, ProgramData> written)
    {
        if (_library is null) return;
        foreach (var (number, data) in written)
        {
            _library.Programs[number - 1].Data = data.Clone();
            ProgramList[number - 1].Name = data.Name;
        }
        foreach (var number in written.Keys) _library.Programs[number - 1].IsComplete = true;
        if (_session is { IsVirtual: false }) LibraryCache.Save(_library);
        if (Page != "library") _libraryPage = null; // the library page refreshes itself after a rearrangement
        if (Editor is { } editor && written.ContainsKey(editor.Number))
        {
            if (editor.IsDirty) Message = Localization.Format(Strings.OpenProgramOverwritten, editor.NumberLabel);
            else _ = ReopenEditorAsync(editor.Number);
        }
    }

    // ---------------- unsaved changes ----------------

    /// <summary>
    /// Asks "Save / Discard / Stay" (the window shows a dialog; null = discard without asking, for tools and tests).
    /// </summary>
    public Func<UnsavedPrompt, Task<UnsavedChoice>>? ConfirmUnsaved { get; set; }

    /// <summary>True when the open program may be left: no edits, or the user saved or discarded them.</summary>
    public async Task<bool> ConfirmLeaveProgramAsync()
    {
        if (Editor is not { IsDirty: true } editor || ConfirmUnsaved is null) return true;
        var choice = await ConfirmUnsaved(new UnsavedPrompt(
            Localization.Format(Strings.UnsavedProgram, editor.NumberLabel, editor.Name.Trim(), editor.ChangeCount), editor.CanWrite));
        switch (choice)
        {
            case UnsavedChoice.Stay:
                return false;
            case UnsavedChoice.Save:
                await editor.SaveCommand.ExecuteAsync(null);
                return !editor.IsDirty; // a failed save keeps you here
            default:
                return true;
        }
    }

    /// <summary>The same for unwritten system settings (they are written from their own screen, so only discard / stay).</summary>
    public async Task<bool> ConfirmLeaveSystemAsync()
    {
        if (_systemPage is not { IsDirty: true } system || ConfirmUnsaved is null) return true;
        return await ConfirmUnsaved(new UnsavedPrompt(Localization.Format(Strings.UnsavedSystem, system.ChangeCount), CanSave: false))
            == UnsavedChoice.Discard;
    }

    /// <summary>Before the window closes.</summary>
    public async Task<bool> ConfirmCloseAsync() => await ConfirmLeaveProgramAsync() && await ConfirmLeaveSystemAsync();

    private ProgramEditorViewModel ShowEditor(int number, ProgramData data, string tab, bool verifying)
    {
        _catalog ??= DataFiles.EffectCatalog();
        var editor = new ProgramEditorViewModel(number, data, _library!, _session, _catalog, StatusBar)
        {
            Tab = tab,
            IsVerifying = verifying,
            EditTone = n => _ = OpenToneEditorAsync(n),
        };
        editor.Saved += OnProgramSaved;
        Editor?.Close();
        Editor = editor;
        foreach (var item in ProgramList) item.IsCurrent = item.Number == number;
        Page = "program";
        CurrentPage = editor;
        return editor;
    }

    private static bool SameContent(ProgramData a, ProgramData b) =>
        a.Blocks.All(block => block.Data.AsSpan().SequenceEqual(b.Block(block.Def.Name).Data));

    private async Task ReopenEditorAsync(int number)
    {
        var page = Page;
        await OpenProgramAsync(number);
        if (page != "program") Page = page;
    }

    /// <summary>After a new full backup: it becomes the library (names, tones used, the virtual unit's image).</summary>
    private async Task ReloadLibraryAsync(string folder)
    {
        try
        {
            var library = await Task.Run(() => BackupReader.LoadLibrary(folder));
            library.PresetTones = _library?.PresetTones ?? [];
            library.ExpansionTones = _library?.ExpansionTones ?? ExpansionToneList.Empty;
            _library = library;
            _backupFolder = folder;
            for (var i = 0; i < ProgramList.Count && i < library.Programs.Count; i++) ProgramList[i].Name = library.Programs[i].Name;
            _libraryPage = null;
        }
        catch (Exception ex)
        {
            Log.Error("App", $"loading {folder} failed", ex);
        }
    }

    private void OnProgramSaved(int number, ProgramData data)
    {
        if (_library is null) return;
        _library.Programs[number - 1].Data = data;
        _library.Programs[number - 1].IsComplete = true;
        ProgramList[number - 1].Name = data.Name;
        _libraryPage = null; // rebuilt on next visit
        if (_session is { IsVirtual: false }) LibraryCache.Save(_library);
    }

    // ---------------- tone editor (own window per user tone) ----------------

    /// <summary>Brings an already open editor of the tone forward; false when there is none.</summary>
    public Func<int, bool>? ActivateToneEditor { get; set; }

    /// <summary>Opens the window for a new tone editor (set by the main window).</summary>
    public Action<ToneEditorViewModel>? ShowToneEditor { get; set; }

    public async Task OpenToneEditorAsync(int number)
    {
        if (ActivateToneEditor?.Invoke(number) == true) return;
        if (_session is not { } session)
        {
            Message = Strings.TeNeedsUnit;
            return;
        }
        var label = $"T{number:000}";
        using var op = StatusBar.Begin(Localization.Format(Strings.StLoadingTone, label));
        try
        {
            var tone = await Task.Run(() => session.ReadTone(number, (done, total) => op.Report(done, total)));
            _catalog ??= DataFiles.EffectCatalog();
            var editor = new ToneEditorViewModel(number, tone, session, _catalog, StatusBar);
            editor.ToneNameOf = n => _library is { } lib && n <= lib.Tones.Count ? lib.Tones[n - 1].Name : null;
            editor.Saved += OnToneSaved;
            op.Complete();
            if (ActivateToneEditor?.Invoke(number) == true) { editor.Dispose(); return; }
            ShowToneEditor?.Invoke(editor);
        }
        catch (Exception ex)
        {
            Log.Error("App", $"loading {label} failed", ex);
            op.Fail(ex.Message);
            Message = ex.Message;
        }
    }

    private void OnToneSaved(int number, ToneData tone)
    {
        if (_library is null || number > _library.Tones.Count) return;
        var tones = _library.Tones.ToList();
        tones[number - 1] = tones[number - 1] with { Name = tone.Name, Category = tone.Category };
        _library.Tones = tones;
        _libraryPage?.Tones.Rebuild();
        Editor?.RefreshToneNames();
        if (_session is { IsVirtual: false }) LibraryCache.Save(_library);
    }

    // ---------------- library: instant start, refreshed from the unit in the background ----------------

    private CancellationTokenSource? _syncCts;
    private readonly System.Collections.Generic.HashSet<int> _freshThisSession = [];

    /// <summary>320 unknown programs and 256 unknown tones, filled in by the background refresh.</summary>
    private static Library EmptyLibrary()
    {
        var programs = Enumerable.Range(1, AxEdgeMap.UserProgramCount).Select(n =>
        {
            var data = ProgramData.Partial([]);
            data.Name = "";
            return new ProgramSlot(n, data, isComplete: false);
        }).ToList();
        var tones = Enumerable.Range(1, AxEdgeMap.UserToneCount).Select(n => new ToneInfo(n, "", 0)).ToList();
        return new Library { Programs = programs, Tones = tones, Source = "unit" };
    }

    /// <summary>A program just read whole from the unit: the library slot is now exact.</summary>
    private void KnowWholeProgram(int number, ProgramData data)
    {
        if (_library is null) return;
        _freshThisSession.Add(number);
        var slot = _library.Programs[number - 1];
        slot.Data = data.Clone();
        slot.IsComplete = true;
        ProgramList[number - 1].Name = data.Name;
    }

    private void StartLibrarySync()
    {
        if (_session is not { IsVirtual: false } session || _library is not { } library) return;
        _syncCts?.Cancel();
        var cts = _syncCts = new CancellationTokenSource();
        _ = SyncLibraryAsync(session, library, cts.Token);
    }

    /// <summary>
    /// Brings the library up to date with the unit in three passes, so it is usable right away and fills in as it goes:
    /// 1) every program's name, 2) the user tones' names, 3) which tones the parts play and whether they are on (only
    /// those bytes – see <see cref="LibrarySummary"/>). Requests are pipelined (~20 ms each over Bluetooth instead of
    /// ~80 ms), about a minute for a whole unit. Programs read whole this session are skipped in 3.
    /// </summary>
    private async Task SyncLibraryAsync(AxEdgeSession session, Library library, CancellationToken ct)
    {
        using var op = StatusBar.Begin(Strings.StSyncing);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var count = library.Programs.Count;
        var changed = 0;
        void Ui(Action a) => Avalonia.Threading.Dispatcher.UIThread.Post(a);
        try
        {
            await Task.Run(() =>
            {
                const int batch = 32; // programs per UI update

                // 1) names (the whole Program Common, 0x37 B)
                var commonDef = AxEdgeLayout.Program.Single(d => d.Name == "Program Common");
                for (var first = 1; first <= count; first += batch)
                {
                    var numbers = Enumerable.Range(first, Math.Min(batch, count - first + 1)).ToList();
                    var commons = session.ReadPipelined(numbers.Select(n => (AxEdgeMap.UserProgram(n), commonDef.Size)).ToList(), ct: ct);
                    op.Report(numbers[^1], count, Localization.Format(Strings.StSyncNames, numbers[^1], count));
                    for (var i = 0; i < numbers.Count; i++)
                    {
                        var slot = library.Programs[numbers[i] - 1];
                        var common = commons[i];
                        if (common.AsSpan().SequenceEqual(slot.Data.Block("Program Common").Data)) continue;
                        changed++;
                        var data = slot.Data.Clone();
                        common.CopyTo(data.Block("Program Common").Data, 0);
                        var number = numbers[i];
                        Ui(() =>
                        {
                            slot.Data = data;
                            slot.IsComplete = false; // the name changed, so the rest may have changed too
                            ProgramList[number - 1].Name = data.Name;
                        });
                    }
                }

                // 2) user tone names
                var tones = session.ReadToneInfos(Enumerable.Range(1, AxEdgeMap.UserToneCount).ToList(),
                    (done, total) => op.Report(done, total, Localization.Format(Strings.StSyncTones, done, total)), ct);
                Ui(() =>
                {
                    library.Tones = tones;
                    RefreshLibraryPage();
                    LibraryCache.Save(library);
                });

                // 3) parts: which tones play, which parts are on – only those bytes
                var perProgram = LibrarySummary.PartBytes.Count;
                for (var first = 1; first <= count; first += batch)
                {
                    var numbers = Enumerable.Range(first, Math.Min(batch, count - first + 1)).Where(n => !_freshThisSession.Contains(n)).ToList();
                    if (numbers.Count == 0) continue;
                    var replies = session.ReadPipelined(numbers.SelectMany(LibrarySummary.PartRequests).ToList(), ct: ct);
                    op.Report(numbers[^1], count, Localization.Format(Strings.StSyncParts, numbers[^1], count));
                    for (var i = 0; i < numbers.Count; i++)
                    {
                        var slot = library.Programs[numbers[i] - 1];
                        var mine = replies.Skip(i * perProgram).Take(perProgram).ToList();
                        if (!LibrarySummary.Differs(slot.Data, mine)) continue;
                        changed++;
                        var data = slot.Data.Clone();
                        LibrarySummary.Apply(data, mine);
                        Ui(() => { slot.Data = data; slot.IsComplete = false; });
                    }
                    Ui(RefreshLibraryPage);
                }
            }, ct);
            RefreshLibraryPage();
            LibraryCache.Save(library);
            op.Complete(Localization.Format(Strings.StSynced, changed, sw.Elapsed.TotalMinutes));
        }
        catch (OperationCanceledException)
        {
            op.Complete();
        }
        catch (Exception ex)
        {
            Log.Error("App", "refreshing the library failed", ex);
            op.Fail(Localization.Format(Strings.StSyncFailed, ex.Message));
        }
    }

    /// <summary>The current library (for tools and tests).</summary>
    public Library? Library => _library;
    public AxEdgeSession? Session => _session;

    /// <summary>Runs the background refresh now and waits for it – on any connection (tests use the virtual unit).</summary>
    public Task RefreshLibraryFromUnitAsync() =>
        _session is { } session && _library is { } library ? SyncLibraryAsync(session, library, CancellationToken.None) : Task.CompletedTask;

    private void RefreshLibraryPage()
    {
        if (_libraryPage is { } page) page.Refresh();
    }

    // ---------------- language ----------------

    public Localization.Language Language
    {
        get => Localization.Languages.First(l => l.Code == Localization.Current);
        set
        {
            if (value is null || value.Code == Localization.Current) return;
            Localization.Apply(value.Code);
            _settings.Language = value.Code;
            _settings.Save();
            Relocalize();
            LanguageChanged?.Invoke();
        }
    }

    /// <summary>Raised after the language changed; the app then rebuilds the window (texts in XAML are read once).</summary>
    public event Action? LanguageChanged;

    /// <summary>Re-creates every text built in code; edits, live edit and the connection stay as they are.</summary>
    private void Relocalize()
    {
        ConnectionLabel = _connectionText();
        Message = null;
        _libraryPage = null;
        Editor?.Relocalize();
        _systemPage?.Relocalize();
        OnPageChanged(Page);
        OnPropertyChanged(string.Empty);
    }

    public void Dispose()
    {
        _syncCts?.Cancel();
        _session?.Dispose();
    }
}

/// <summary>One entry of the connection menu.</summary>
public sealed partial class ConnectionOption : ObservableObject
{
    public required string Key { get; init; }
    public MidiDeviceInfo? Device { get; init; }

    // texts are computed on read, so they follow the UI language
    public string Name => Device?.Name ?? Strings.VirtualName;
    public string Kind => Device is null ? "Offline" : KindLabel(Device.Kind);

    /// <summary>
    /// "USB" / "Bluetooth" on Windows. Elsewhere every device is an OS MIDI port (on macOS also an AX-Edge paired over
    /// Bluetooth in Audio MIDI Setup), so it says "MIDI" rather than claim USB.
    /// </summary>
    public static string KindLabel(MidiConnectionKind kind) =>
        kind == MidiConnectionKind.Bluetooth ? "Bluetooth" : OperatingSystem.IsWindows() ? "USB" : "MIDI";
    public string Detail => Device is { } d
        ? d.Kind == MidiConnectionKind.Bluetooth ? Strings.ConnBluetoothDetail : d.LooksLikeAxEdge ? "AX-Edge" : Strings.ConnOtherDevice
        : Localization.Format(Strings.VirtualDetail, Path.GetFileName(BackupFolder));
    public string? BackupFolder { get; init; }
    public bool IsVirtual => BackupFolder is not null;

    [ObservableProperty]
    public partial bool IsCurrent { get; set; }

    public static ConnectionOption ForDevice(MidiDeviceInfo d) => new()
    {
        Key = d.Key,
        Device = d,
    };

    public static ConnectionOption ForVirtual(string folder) => new()
    {
        Key = "Virtual",
        BackupFolder = folder,
    };
}

public sealed class PlaceholderViewModel(string title) : ViewModelBase
{
    public string Title { get; } = title;
}

public enum UnsavedChoice { Save, Discard, Stay }

/// <summary>What the unsaved-changes question says, and whether "Save" is offered.</summary>
public sealed record UnsavedPrompt(string Message, bool CanSave);
