using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Daybreak;

// Offline checks. No UI, network calls, live wallpaper calls or user profile access.
if (args is ["--benchmark-index"])
{
    IndexBenchmark.Run();
    return;
}
int passed = 0;
string folder = Directory.CreateTempSubdirectory("DaybreakChecks-").FullName;
try
{
    Expect(SystemTray.KeysFor("notifications").SequenceEqual(new ushort[]{0x5B,0x4E}),"notification shortcut");
    Expect(SystemTray.KeysFor("new").SequenceEqual(new ushort[]{0x5B,0x11,0x44}),"new desktop shortcut");
    Expect(SystemTray.KeysFor("other").Length==0,"reject unknown shortcuts");
    var hosts=SystemTools.GroupHosts([new("a","First",4,30),new("b","Second",4,30),new("c","Third",1,0)],
        new System.Collections.Generic.Dictionary<int,(string,long)>{{30,("service",5000)}});
    Expect(hosts.Length==2 && hosts.Sum(r=>r.Bytes)==5000 && hosts[0].Detail.Contains("Second"),"count shared service memory once");
    Expect(SystemTools.Program("unknown.exe")==null && SystemTools.Program("../cmd.exe")==null,"no arbitrary system action");
    Expect(SystemTools.Actions.Select(x=>x.Target).Distinct().Count()==SystemTools.Actions.Length,"unique system actions");
    Expect(SystemTools.Program("restart")!.ArgumentList.SequenceEqual(new[]{"/r","/t","0"}) &&
        SystemTools.Program("logoff")!.ArgumentList.SequenceEqual(new[]{"/l"}),"never force applications closed");
    Expect(SystemTools.Matches("Device Manager","Windows","windows device"),"search across tool and category");
    var relations=SystemTools.ProcessRows([new(1,"parent",20,0,0,1),new(2,"live",30,0,100,2,Parent:1),new(3,"older",10,0,50,1,Parent:1)]);
    Expect(relations[0].Detail.Contains("parent (1)") && !relations[1].Detail.Contains("Parent"),"exclude reused parent PIDs");
    var runningService=new ServiceManager.State("fixture",16,2,4,1,273,"fixture");
    Expect(runningService.Supports("Stop") && !runningService.Supports("Start") && runningService.Supports("Manual"),"service controls respect state");
    Expect(!(runningService with {Kind=1}).Supports("Stop") && !(runningService with {Controls=0}).Supports("Stop") &&
        !runningService.Supports("Disable"),"never disable, change drivers or force service stops");
    Expect(ProcessActions.ValidAffinity(3,7) && !ProcessActions.ValidAffinity(0,7) && !ProcessActions.ValidAffinity(8,7),"nonempty CPU affinity subset");
    Expect(ControlDevices.ValidPanel(10,25,50) && !ControlDevices.ValidPanel(10,51,50) &&
        !ControlDevices.ValidPanel(10,10,10),"external brightness honours monitor limits");
    var viewRoot=Directory.CreateDirectory(Path.Join(folder,"view-fixture")).FullName;
    var sampleView=new FolderView(2,"Name",false,true);
    FolderView.Store(viewRoot,@"C:\Example",sampleView);
    Expect(FolderView.Load(viewRoot,@"C:\EXAMPLE")==sampleView && FolderView.Load(viewRoot,@"C:\Another")==null,"view snapshot scoped to one folder");
    Expect(!File.ReadAllText(Path.Join(viewRoot,"folder-views.json")).Contains("Example"),"no plain folder names in layout file");
    FolderView.Store(viewRoot,@"C:\Example",null);
    Expect(FolderView.Load(viewRoot,@"C:\Example")==null,"forget view");
    File.Delete(Path.Join(viewRoot,"folder-views.json"));
    Directory.Delete(viewRoot);
    CheckProfile();
    CheckProfiles();
    LaptopChecks.Run(Expect);
    TuningChecks.Run(Expect);
    LaptopProfileChecks.Run(folder,Expect);
    ModePlanChecks.Run(Expect);
    CodexQuotaChecks.Run(folder,Expect);
    AgentWatchChecks.Run(folder,Expect);
    HookProtocolChecks.Run(Expect);
    DecisionHookSettingsChecks.Run(folder,Expect);
    DecisionChecks.Run(Expect).GetAwaiter().GetResult();
    DesktopPreferencesChecks.Run(folder, Expect);
    DesktopIconsChecks.Run(folder, Expect);
    WidgetCatalogueChecks.Run(folder, Expect);
    TaskbarSessionChecks.Run(folder, Expect);
    TaskbarGuardChecks.Run(Expect);
    TaskbarLayoutChecks.Run(Expect);
    DaybreakMemoryChecks.Run(folder,Expect);
    TaskbarPinsChecks.Run(folder, Expect);
    TrayProtocolChecks.Run(Expect);
    InstalledShellChecks.Run(Expect);
    ReplacementChecks.Run(Expect);
    BriefingHistoryChecks.Run(Expect);
    DailyBriefingChecks.Run(Expect);
    AltTabChecks.Run(Expect);
    DaybreakKeysChecks.Run(Expect);
    JumpListChecks.Run(folder, Expect);
    CheckWidgetPositions();
    WorkspaceLayoutChecks.Run(Expect);
    SnapLayoutChecks.Run(Expect);
    TaskbarClearanceChecks.Run(Expect);
    WidgetAlignmentChecks.Run(folder, Expect);
    WorkPrioritiesChecks.Run(Expect);
    ResourceChecks.Run(Expect);
    DaybreakCpuChecks.Run(Expect);
    ThreadExportChecks.Run(folder, Expect);
    AgentSearchChecks.Run(folder, Expect);
    WorkProfileChecks.Run(folder, Expect);
    WorkspaceActivityChecks.Run(Expect);
    WorkSessionChecks.Run(Expect).GetAwaiter().GetResult();
    SwitchListChecks.Run(Expect);
    SidebarLayoutChecks.Run(Expect);
    OnScreenKeyboardChecks.Run(Expect);
    ChromeProfileChecks.Run(folder, Expect);
    CheckWorkspaces();
    WorkspaceTargetChecks.Run(folder, Expect);
    ProjectLaunchChecks.Run(folder, Expect);
    ProjectActivityChecks.Run(Expect);
    ProjectJournalChecks.Run(folder, Expect);
    ProjectFoldersChecks.Run(Expect);
    ProjectSourceChecks.Run(Expect);
    CheckIndependentSizing();
    CheckWeather();
    ControlSystemChecks.Run(Expect);
    DaybreakNotificationsChecks.Run(Expect);
    ControlDevicesChecks.Run(Expect);
    PerformanceChecks.Run(Expect);
    ShellCalculatorChecks.Run(Expect);
    ShellRecoveryChecks.Run(Expect);
    TrialAppChecks.Run(Expect);
    ProcessMonitorChecks.Run(Expect);
    GpuMonitorChecks.Run(Expect);
    ProcessActionsChecks.Run(Expect);
    BackgroundAppsChecks.Run(Expect);
    StartupAppsChecks.Run(Expect);
    CodexActivityChecks.Run(Expect);
    ProcessListChecks.Run(Expect);
    CheckWallpaper();
    PulseChecks.Run(folder, Expect);
    ThreadPickerChecks.Run(folder, Expect);
    GuardianReviewChecks.Run(folder, Expect);
    AgentProviderChecks.Run(folder, Expect);
    ClaudeCodeChecks.Run(folder, Expect);
    VsCodeChecks.Run(folder, Expect);
    ActivityRulesChecks.Run(folder, Expect);
    ActivityTimelineChecks.Run(Expect);
    FilesSessionChecks.Run(folder, Expect);
    ShellSessionChecks.Run(Expect);
    ShellProjectsChecks.Run(folder, Expect);
    ShellNotebookChecks.Run(folder, Expect);
    AppSessionChecks.Run(folder, Expect);
    SessionBookChecks.Run(folder, Expect);
    AttentionSourceChecks.Run(folder, Expect);
    AttentionChecks.Run(folder, Expect);
    AnsweredQuestionChecks.Run(folder, Expect);
    AttentionFilterChecks.Run(Expect);
    QuestionEventChecks.Run(Expect);
    QuestionTrackerChecks.Run(folder, Expect);
    QuestionReplyChecks.Run(folder, Expect);
    CodexQueueChecks.Run(folder, Expect);
    FocusChecks.Run(folder, Expect);
    StartChecks.Run(folder, Expect);
    StartPlacementChecks.Run(Expect);
    FileInventoryChecks.Run(folder, Expect);
    FileBrowserChecks.Run(folder, Expect);
    DiskUsageChecks.Run(folder, Expect);
    FileFavouritesChecks.Run(folder, Expect);
    FileOperationsChecks.Run(folder, Expect);
    FileBatchChecks.Run(folder, Expect);
    PermanentChecks.Run(folder,Expect);
    ReconcileChecks.Run(folder, Expect);
    FileArchiveChecks.Run(folder, Expect);
    FileShareChecks.Run(folder, Expect);
    var locations = new FolderHistory();
    locations.Visit(@"C:\Apps");
    locations.Visit(@"C:\App\Projects");
    locations.Visit(@"C:\App");
    locations.Relocate(@"C:\App", @"C:\Archive");
    locations.Previous();
    Expect(locations.Current == @"C:\Archive\Projects" && locations.Forward == @"C:\Archive" &&
        locations.Back == @"C:\Apps", "folder moves update current, forward and back history only inside the moved path");
    FileTextChecks.Run(folder, Expect);
    ContentSearchChecks.Run(folder, Expect);
    ContentIntegrationChecks.Run(folder, Expect).GetAwaiter().GetResult();
    SearchFoldersChecks.Run(folder, Expect);
    FileMatcherChecks.Run(Expect);
    NativeSearchChecks.Run(Expect);
    FileSearchChecks.Run(folder, Expect).GetAwaiter().GetResult();
    if (args is ["--benchmark"]) PulseBenchmark.Run(folder);
    if (args is ["--benchmark-search"]) FileSearchBenchmark.Run();
    if (args is ["--compare-search"]) SearchComparison.Run();
    if (args is ["--benchmark-content"]) ContentBenchmark.Run(folder);
}
finally
{
    foreach (string file in new[] { "state.json", "start.json", "workspaces.json", "wallpaper-restore.json", "original.jpg", "day.png", "other.jpg" })
        File.Delete(Path.Combine(folder, file));
    Directory.Delete(folder); // Nonrecursive. Unexpected files should fail the test.
}
Console.WriteLine($"All {passed} checks passed.");

void Expect(bool condition, string name)
{
    if (!condition) throw new InvalidOperationException($"Failed check: {name}");
    passed++;
}

void CheckProfile()
{
    string path = Path.Combine(folder, "state.json");
    Profile defaults = Profile.Load(folder);
    Expect(!defaults.Weather && defaults.Tasks.Count == 0 && defaults.PulseThreads.Length == 0 && !File.Exists(path),
        "clean start with weather off and no selected agents");
    File.WriteAllText(path, """{"PulseThreads":["aaaaaaaa-0000-4000-8000-000000000001"]}""");
    Expect(Profile.Load(folder) is { PulseThreads.Length: 1, PulseWidthFactor: 1, PulseHeightFactor: 1, PulseWindowWidth: 0, PulseWindowHeight: 0 },
        "an older selection gets the default pulse sizes");
    File.WriteAllText(path, """{"PulseScale":1.17,"PulseWindowWidth":760,"PulseWindowHeight":600}""");
    var migrated = Profile.Load(folder);
    Expect(migrated is { PulseWidthFactor: 1.17, PulseHeightFactor: 1.17, PulseWindowWidth: 760, PulseWindowHeight: 600 },
        "migration preserves legacy tile and list dimensions");
    (migrated with { PulseHeightFactor = 3 }).Save(folder);
    Expect(Profile.Load(folder).TileSize == new PulseSize(1.17, 3) && !File.ReadAllText(path).Contains("PulseScale"),
        "changing height persists independently after upgrade");

    var sample = defaults with
    {
        Note = "First line\nSecond line — café",
        Edited = new DateTimeOffset(2024, 2, 29, 18, 30, 0, TimeSpan.FromHours(1)),
        Tasks = ["One", "Two", "Three"],
        LightHeading = true, HideDock = true, Weather = true,
        City = "São Paulo", Latitude = -23.55, Longitude = -46.63, Scale = 1.25,
        PulseThreads = ["aaaaaaaa-0000-4000-8000-000000000001"], PulsePrivate = true,
        PulseWidthFactor = 1.36, PulseHeightFactor = 2.18, PulseWindowWidth = 892, PulseWindowHeight = 547
    };
    sample.Save(folder);
    Profile loaded = Profile.Load(folder);
    Expect(loaded.Tasks.SequenceEqual(sample.Tasks), "reminders keep their order");
    Expect(loaded.PulseThreads.SequenceEqual(sample.PulseThreads), "agent selection round trip");
    Expect((loaded with { Tasks = sample.Tasks, PulseThreads = sample.PulseThreads }) == sample, "profile fields round trip");
    (sample with { Note = "", Tasks = [], Scale = 0.75 }).Save(folder);
    Expect(Profile.Load(folder) is { Note: "", Tasks.Count: 0, Scale: 0.75 }, "edits replace old state");
    Expect(Directory.EnumerateFiles(folder).Count() == 1, "save leaves no temporary files");

    foreach (string invalid in new[]
    {
        "{", "null", """{"Note":null}""", """{"Tasks":[null]}""",
        """{"Scale":1.26}""", """{"Scale":0.74}""", """{"Latitude":-91}""", """{"Longitude":181}""",
        """{"PulseThreads":null}""", """{"PulseThreads":["not-an-id"]}""", """{"PulseThreads":[null]}""",
        """{"PulseScale":0.74}""", """{"PulseScale":2.01}""", """{"PulseWindowWidth":-2}""", """{"PulseWindowHeight":999999}""",
        """{"PulseWidthFactor":0.74}""", """{"PulseHeightFactor":0.74}""",
        """{"PulseWidthFactor":2.51}""", """{"PulseHeightFactor":6.01}""",
        JsonSerializer.Serialize(new { PulseThreads = Enumerable.Repeat(sample.PulseThreads[0], 101).ToArray() }),
        JsonSerializer.Serialize(new { Tasks = Enumerable.Repeat("task", 101).ToArray() }),
        JsonSerializer.Serialize(new { Tasks = new[] { new string('a', 181) } }),
        JsonSerializer.Serialize(new { Note = new string('x', 4001) })
    })
    {
        File.WriteAllText(path, invalid);
        bool rejected = false;
        try { Profile.Load(folder); }
        catch (Exception error) when (error is InvalidDataException or JsonException) { rejected = true; }
        Expect(rejected && File.ReadAllText(path) == invalid, $"invalid settings are preserved ({invalid})");
    }
}

void CheckProfiles()
{
    var path = Path.Combine(folder, "state.json");
    File.WriteAllText(path, """{"Note":"Keep me","Positions":{"NoteTile":{"X":0.1,"Y":0.4}}}""");
    var classic = Profile.Load(folder);
    Expect(!classic.CommandCentre && !classic.BarAutoHide && !classic.BarRight, "existing installs keep Classic");
    Expect(!classic.AutoHideWindowsTaskbar, "existing profiles leave the Windows taskbar alone");
    Expect(!classic.ShowTaskbar && !classic.QuietNotifications, "old profiles preserve the existing layout and allow banners");
    Expect(!classic.ExtraTaskbars && !classic.ShiftSnap, "existing profiles opt in separately to Shift snapping and secondary taskbars");
    Expect(!classic.WindowsKeyStart && !classic.AltTabSwitcher && classic.TaskbarPreviews && classic.TaskbarJumpLists,
        "legacy layout keeps system keys and enables taskbar controls");
    (classic with { CommandCentre = true, ShowTaskbar = true, DaybreakOnly = true, WindowsKeyStart = true,
        AltTabSwitcher = true, TaskbarPreviews = false, TaskbarJumpLists = false }).Save(folder);
    Expect(Profile.Load(folder) is { WindowsKeyStart: true, AltTabSwitcher: true, TaskbarPreviews: false, TaskbarJumpLists: false },
        "independent keyboard, thumbnail and jump list preferences persist");
    (classic with { CommandCentre = true, ShowTaskbar = true, ExtraTaskbars = true, ShiftSnap = true }).Save(folder);
    Expect(Profile.Load(folder) is { ExtraTaskbars: true, ShiftSnap: true, ShowTaskbar: true },
        "snap and secondary taskbar preferences survive a restart");
    (classic with { CommandCentre = true, ShowTaskbar = true, QuietNotifications = true, BarRight = true }).Save(folder);
    Expect(Profile.Load(folder) is { ShowTaskbar: true, QuietNotifications: true, BarRight: true, AutoHideWindowsTaskbar: false },
        "Daybreak taskbar and quiet mode persist independently of the Windows taskbar");
    Expect(!classic.TaskManagerShortcut, "existing profiles leave the Task Manager shortcut off");
    (classic with { TaskManagerShortcut = true, StartShortcut = "Off" }).Save(folder);
    Expect(Profile.Load(folder) is { TaskManagerShortcut: true, StartShortcut: "Off" },
        "Daybreak Task Manager shortcut is independent of Start");
    (classic with { CommandCentre = true, AutoHideWindowsTaskbar = true, BarAutoHide = false }).Save(folder);
    Expect(Profile.Load(folder) is { AutoHideWindowsTaskbar: true, BarAutoHide: false },
        "Windows auto-hide is independent of the fixed Daybreak sidebar");
    Expect(classic.ShowRunningApps && classic.WindowShortcut && !classic.PrivateWindows,
        "older profiles default to app switching in Command Centre");
    Expect((classic with { PulsePrivate = true }).PrivateWindows, "private display always hides window titles");
    (classic with { ShowRunningApps = false, WindowShortcut = false, HideWindowTitles = true }).Save(folder);
    Expect(Profile.Load(folder) is { ShowRunningApps:false, WindowShortcut:false, PrivateWindows:true },
        "independent switching preferences survive a restart");
    var centre = (classic with { CommandCentre = true }).PrepareLayout();
    Expect(centre.Position("NoteTile") == classic.Position("NoteTile"), "initial Centre positions follow Classic");
    Expect(!ReferenceEquals(centre.CommandPositions, classic.Positions), "independent layouts");
    centre = centre.WithPosition("NoteTile", new WidgetPosition(.7, .9));
    foreach (var hide in new[]{false,true})
    foreach (var right in new[]{false,true})
    {
        (centre with { BarAutoHide = hide, BarRight = right }).Save(folder);
        var profile = Profile.Load(folder);
        Expect(profile.CommandCentre && profile.BarAutoHide == hide && profile.BarRight == right,
            "remember placement and visibility");
        Expect(profile.Position("NoteTile")?.X == .7 && profile.Note == "Keep me", "preserve moved widget and content");
        var back = profile with { CommandCentre = false };
        Expect(back.Position("NoteTile")?.X == .1, "restore Classic layout");
        Expect((back.ClearPositions() with { CommandCentre = true }).Position("NoteTile")?.X == .7,
            "Classic reset leaves Command Centre intact");
        Expect(profile.ClearPositions().Position("NoteTile") == null, "reset does not fall back to Classic");
    }
}

void CheckWidgetPositions()
{
    var profile = new Profile { PulseWidthFactor = 1.35, PulseHeightFactor = 3.3, Note = "keep" };
    string[] widgets = ["Heading", "CalendarTile", "WeatherPanel", "MeterTile", "AgentTile",
        "ReminderTile", "NoteTile", "Dock", "PulseDetails"];
    var moved = profile;
    for (int i = 0; i < widgets.Length; i++)
        moved = moved.WithPosition(widgets[i], new WidgetPosition(i / 8d, 1 - i / 8d, i == 0 ? "Second" : null));
    moved.Save(folder);
    var restored = Profile.Load(folder);
    Expect(profile.Positions == null && restored.Positions?.Count == 9, "saving positions keeps original profile unchanged");
    foreach (string key in widgets)
        Expect(moved.Position(key) == restored.Position(key), $"restore {key} independently");
    Expect(restored.Position("Heading")?.Display == "Second", "secondary display retained");
    var relocated = restored.WithPosition("CalendarTile", new WidgetPosition(0.4, 0.6));
    Expect(relocated.Position("CalendarTile")?.Layer == 9, "last moved widget is in front");
    Expect(relocated.Position("WeatherPanel") is { X: .25, Y: .75 }, "weather doesn't follow calendar");
    Expect(WidgetPosition.Fraction(-20, 500) == 0 && WidgetPosition.Fraction(700, 500) == 1 &&
        WidgetPosition.Fraction(5, 0) == 0 && WidgetPosition.Fraction(100, 500) == .2, "position limits");
    (relocated with { Positions = null }).Save(folder);
    Expect(Profile.Load(folder) is { Positions: null, Note: "keep", PulseWidthFactor: 1.35, PulseHeightFactor: 3.3 },
        "reset only changes layout");
    (restored with { Positions = new() { ["bad"] = new WidgetPosition(-2, 5) } }).Save(folder);
    Expect(Profile.Load(folder) is { Positions: null, Note: "keep" }, "invalid coordinates leave data accessible");
}

void CheckWorkspaces()
{
    string path = Path.Combine(folder, WorkspaceStore.FileName);
    var frame = new WorkspaceBounds(-1000, 120, 800, 600);
    var info = new WorkspaceWindow("test", "Editor", "instance", "opaque", "Screen", new(-1280,0,1280,1024), frame, "Normal");
    var live = new LiveWindow(12, 52, "Do not write my title", info, @"C:\Private\Editor.exe");
    var saved = new Workspace(Guid.NewGuid().ToString("D"), "Design", DateTimeOffset.UtcNow, [live.Info]);
    var store = WorkspaceStore.Load(folder);
    Expect(store.Items.Length == 0, "new workspace library");
    store.Put(saved).Save(folder);
    var file = File.ReadAllText(path);
    Expect(!file.Contains(live.Title) && !file.Contains("Private") && !file.Contains("ProcessId"), "transient window details omitted");
    var loaded = WorkspaceStore.Load(folder);
    Expect(loaded.Items.Single().Windows.Single() == info, "window properties survive a restart");
    var changed = loaded.Put(saved with { Name = "  Writing  ", Reopen = true });
    Expect(changed.Items is [{ Name: "Writing", Reopen: true }], "rename keeps the same slot");
    Expect(loaded.Items.Single().Name == "Design", "new version leaves source alone");
    bool duplicate = false;
    try { changed.Put(saved with { Id = Guid.NewGuid().ToString("D"), Name = "writing" }); }
    catch (InvalidDataException) { duplicate = true; }
    Expect(duplicate, "reject duplicate names");
    Expect(changed.Remove(saved.Id).Items.Length == 0, "remove layout");
    Expect(!(info with { CatalogId = "file:///file.exe" }).Valid, "refuse arbitrary launch strings");
    Expect(!(info with { State = "Run" }).Valid && !(frame with { Width = -1 }).Valid, "validate stored states and geometry");
    Expect(!(saved with { Windows = [] }).Valid, "reject empty layout");
    Expect((info with { CatalogId = "app:" + new string('A',64) }).Valid, "accept known catalogue key format");
    foreach (string invalid in new[] { "null", "{", """{"Version":2}""", """{"Items":[null]}""" })
    {
        File.WriteAllText(path, invalid);
        bool rejected = false;
        try { WorkspaceStore.Load(folder); }
        catch (Exception e) when (e is InvalidDataException or JsonException) { rejected = true; }
        Expect(rejected && File.ReadAllText(path) == invalid,"preserve damaged workspace store");
    }
}

void CheckIndependentSizing()
{
    var limits = new PulseLimits(3, 4, 1.45, 2.4);
    var start = new PulseSize(1, 1);
    Expect(limits.Drag(start, 0, -2) == new PulseSize(1, 3), "vertical drag keeps width");
    Expect(limits.Drag(start, -.5, 0) == new PulseSize(1.5, 1), "horizontal drag keeps height");
    Expect(limits.Drag(start, -.2, -1) == new PulseSize(1.2, 2), "corner drag has no fixed aspect ratio");
    Expect(limits.Drag(start, 0, -8) == new PulseSize(1, 4), "narrow column can grow past heading");
    Expect(limits.Drag(new PulseSize(1, 3), -1, 0) == new PulseSize(1.45, 3), "wide drag stops at heading and keeps height");
    Expect(limits.Drag(new PulseSize(2, 1), 0, -3) == new PulseSize(2, 2.4), "tall drag stops below heading and keeps width");
    Expect(limits.Drag(start, 1, 0) == new PulseSize(.75, 1), "minimum width cannot shrink height");
    Expect(limits.Drag(start, 0, 1) == new PulseSize(1, .75), "minimum height cannot shrink width");
    Expect(limits.Drag(start, -4, 0) == new PulseSize(2.5, 1), "maximum width cannot grow height");
}

void CheckWeather()
{
    static Forecast? Parse(string json) => WeatherClient.Parse(Encoding.UTF8.GetBytes(json));
    Expect(Parse("""{"current":{"temperature_2m":-4.5,"weather_code":71,"extra":1}}""") == new Forecast(-4.5, 71),
        "subzero temperature and extra fields");
    Expect(Parse("""{"current":{"temperature_2m":0,"weather_code":0}}""") == new Forecast(0, 0),
        "zero is a valid reading");
    foreach (string invalid in new[]
    {
        "{", "[]", "{}", """{"current":null}""", """{"current":{"temperature_2m":10}}""",
        """{"current":{"temperature_2m":"10","weather_code":0}}""",
        """{"current":{"temperature_2m":1e999,"weather_code":0}}""",
        """{"current":{"temperature_2m":10,"weather_code":1.5}}""",
        """{"current":{"temperature_2m":10,"weather_code":-1}}""",
        """{"current":{"temperature_2m":10,"weather_code":100}}"""
    })
        Expect(Parse(invalid) is null, $"invalid weather is unavailable ({invalid})");
}

void CheckWallpaper()
{
    string original = Path.Combine(folder, "original.jpg");
    string image = Path.Combine(folder, "day.png");
    string other = Path.Combine(folder, "other.jpg");
    string record = Path.Combine(folder, "wallpaper-restore.json");
    foreach (string file in new[] { original, image, other }) File.WriteAllText(file, "dummy");

    // Invoke the logic behind Apply/Restore with a fake IDesktopWallpaper, skipping
    // the entry points that create a real Windows COM object.
    var shell = typeof(Wallpaper).GetNestedType("IDesktopWallpaper", BindingFlags.NonPublic)!;
    var fake = (FakeDesktop)DispatchProxy.Create(shell, typeof(FakeDesktop));
    var update = typeof(Wallpaper).GetMethod("Update", BindingFlags.Static | BindingFlags.NonPublic)!;
    string? Change(string? path) => (string?)update.Invoke(null, [fake, folder, path]);

    Expect(!Wallpaper.CanRestore(folder), "no initial restore record");
    fake.Current = original;
    fake.State = 3;
    Expect(Change(image) != null && fake.Writes == 0 && !Wallpaper.CanRestore(folder), "skip slideshow");
    fake.State = 4;
    Expect(Change(image) != null && fake.Writes == 0, "skip remote slideshow");
    fake.State = 1;
    fake.Position = 5;
    Expect(Change(image) != null && fake.Writes == 0, "skip spanning picture");
    fake.Position = 4;
    fake.Current = "";
    Expect(Change(image) != null && fake.Writes == 0, "skip solid color");
    fake.Current = original;
    fake.Ambiguous = true;
    Expect(Change(image) != null && fake.Writes == 0, "skip ambiguous primary display");

    fake.Ambiguous = false;
    Expect(Change(image) == null && fake.Current == image && fake.Writes == 1 && Wallpaper.CanRestore(folder),
        "apply to primary display");
    string backup = File.ReadAllText(record);
    Expect(Change(image) == null && fake.Writes == 1 && File.ReadAllText(record) == backup,
        "repeat apply preserves original");
    fake.Current = other;
    Expect(Change(null) != null && fake.Current == other && fake.Writes == 1, "respect a newer wallpaper");
    Expect(Change(image) != null && File.ReadAllText(record) == backup && fake.Writes == 1,
        "preserve pending restore record");
    fake.Current = image;
    fake.Primary = "different";
    Expect(Change(null) != null && fake.Writes == 1, "respect a different primary display");
    fake.Primary = "main";
    File.Delete(original);
    Expect(Change(null) != null && fake.Writes == 1, "skip missing original picture");
    File.WriteAllText(original, "dummy");
    fake.RejectWrite = true;
    Expect(Change(null) != null && fake.Writes == 1 && Wallpaper.CanRestore(folder), "restore can be retried");
    fake.RejectWrite = false;
    Expect(Change(null) == null && fake.Current == original && fake.Writes == 2 && !Wallpaper.CanRestore(folder),
        "successful restore clears backup");
    fake.RejectWrite = true;
    Expect(Change(image) != null && fake.Current == original && fake.Writes == 2 && Wallpaper.CanRestore(folder),
        "failed apply preserves backup");
    fake.RejectWrite = false;
    Expect(Change(image) == null && fake.Current == image && fake.Writes == 3, "retry apply");
    Expect(Change(null) == null && fake.Current == original && fake.Writes == 4 && !Wallpaper.CanRestore(folder),
        "undo after retry");
}

public class FakeDesktop : DispatchProxy
{
    public string Current = "", Primary = "main";
    public uint State, Position;
    public bool Ambiguous, RejectWrite;
    public int Writes;

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        object?[] values = args!;
        switch (targetMethod!.Name)
        {
            case "GetStatus": values[0] = State; return 0;
            case "GetPosition": values[0] = Position; return 0;
            case "GetMonitorDevicePathCount": values[0] = 3u; return 0;
            case "GetMonitorDevicePathAt":
                values[1] = new[] { "secondary", "detached", Primary }[(uint)values[0]!];
                return 0;
            case "GetMonitorRECT":
                var rect = targetMethod.GetParameters()[1].ParameterType.GetElementType()!;
                values[1] = Activator.CreateInstance(rect);
                rect.GetField("Right")!.SetValue(values[1], 3840);
                rect.GetField("Bottom")!.SetValue(values[1], 2160);
                if ((string)values[0]! == "detached") return 1; // S_FALSE
                if ((string)values[0]! == "secondary" && !Ambiguous)
                    rect.GetField("Left")!.SetValue(values[1], 1920);
                return 0;
            case "GetWallpaper":
                if ((string)values[0]! != Primary) throw new InvalidOperationException("Read from wrong display.");
                values[1] = Current;
                return 0;
            case "SetWallpaper":
                if ((string)values[0]! != Primary) throw new InvalidOperationException("Write to wrong display.");
                if (RejectWrite) return -1;
                Current = (string)values[1]!;
                Writes++;
                return 0;
            default: throw new InvalidOperationException($"Unexpected API call to {targetMethod.Name}.");
        }
    }
}
