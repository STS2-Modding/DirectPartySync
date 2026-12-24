using Godot;

namespace DirectPartySync.Presentation;

internal sealed partial class SyncPanel
{
    internal PanelContainer View { get; } = new();
    internal Func<ulong, Task<bool>>? ResumeRequested { get; set; }
    private readonly Button steamInvite = new() { Text = T("sync.invite"), Disabled = true };
    private readonly Button approveDownload = new() { Text = T("sync.review"), Visible = false };
    private readonly Button rejectDownload = new() { Text = T("sync.reject"), Visible = false };
    private readonly TextEdit details = new() { Editable = false, CustomMinimumSize = new Vector2(520, 255) };
    private readonly Label status = new() { AutowrapMode = TextServer.AutowrapMode.WordSmart };
    private readonly Button host = new() { Text = T("sync.startSharing") };
    private readonly Button stopHost = new() { Text = T("sync.stopSharing"), Disabled = true };
    private readonly Button apply = new() { Text = T("sync.restartJoin"), Disabled = true };
    private readonly Button restore = new() { Text = T("sync.restoreRestart") };
    private readonly Button cancelTransfer = new() { Text = T("sync.cancelOp"), Disabled = true };
    private readonly Button cancel = new() { Text = T("common.close") };
    private readonly LineEdit profile = new() { Text = T("sync.profile.default"), PlaceholderText = T("sync.profile.placeholder") };
    private readonly Tree inventory = new() { CustomMinimumSize = new Vector2(760, 460), Columns = 2, HideRoot = true };
    private readonly Label selectionSummary = new() { AutowrapMode = TextServer.AutowrapMode.WordSmart };
    private readonly ProgressBar bar = new() { Visible = false, ShowPercentage = true };
    private readonly CancellationTokenSource lifetime = new();
    private CancellationTokenSource? operation;
    private readonly Dictionary<string, bool> choices = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<ShareCategory> collapsed = [];
    private ShareCandidate[] candidates = [];
    private Dictionary<string, (string Label, long Bytes, string Note, string Source)> shareRows = new(StringComparer.OrdinalIgnoreCase);
    private bool drawing;
    private readonly LineEdit hostSearch = new() { PlaceholderText = T("sync.searchShared") };
    private (ulong Lobby, ulong Owner, bool Remember)? pendingHost;
    private IStagedPackage? pending;

    private bool busy;
    private enum Mode { Menu, Gate }
    private Action? continueHosting;
    private readonly Label heading = new() { AutowrapMode = TextServer.AutowrapMode.WordSmart };
    private readonly VBoxContainer hostControls = new();
    private Control[] menuOnly = [];

    private void SetMode(Mode mode)
    {
        if (mode != Mode.Gate) continueHosting = null;
        heading.Text = mode switch
        {
            _ => T("sync.heading")
        };
        foreach (var control in menuOnly) control.Visible = mode == Mode.Menu;
    }

    internal void OpenFromMenu()
    {
        if (!busy) SetMode(Mode.Menu);
        View.Show();
    }

    internal void OpenHostGate(Action proceed)
    {
        if (busy) { View.Show(); return; }
        // A previous lobby's package must not leak into this one.
        if (PartyContext.Lobby.Prepared) StopHosting();
        SetMode(Mode.Gate);
        covering = false;
        continueHosting = proceed;
        View.Hide();
        Screen.Show();
        status.Text = "";
        RefreshScreen();
        PrepareHostSelection();
    }

    private Action? abandonHosting;

    internal Task<bool>? OpenLoadedGate()
    {
        if (busy) return null;
        var choice = new TaskCompletionSource<bool>();
        OpenHostGate(() => { abandonHosting = null; choice.TrySetResult(true); });
        abandonHosting = () => choice.TrySetResult(false);
        status.Text = T("sync.hostFromSave");
        return choice.Task;
    }

    private void HostWithoutSharing()
    {
        PartyContext.Share.Shared(null);
        PartyContext.Mods.HideNothing();
        ContinueHosting();
    }

    private void ContinueHosting()
    {
        var proceed = continueHosting;
        continueHosting = null;
        if (proceed == null) { Screen.Hide(); return; }
        covering = true;
        status.Text = T("sync.creatingLobby");
        // Never leave the screen up if the game does not report back.
        Screen.GetTree().CreateTimer(15).Timeout += HostingSettled;
        proceed();
    }

    private bool covering;

    internal void HostingSettled()
    {
        if (!covering || !GodotObject.IsInstanceValid(Screen)) return;
        covering = false;
        Screen.Hide();
    }

    // Backing out of the gate must not create the lobby once a pending scan finishes.
    private void LeaveGate()
    {
        continueHosting = null;
        operation?.Cancel();
        Screen.Hide();
        var abandon = abandonHosting;
        abandonHosting = null;
        abandon?.Invoke();
    }

    internal void OpenForMultiplayer(bool isHost)
    {
        OpenFromMenu();
        status.Text = T(isHost ? "sync.hint.host" : "sync.hint.guest");
        if (isHost)
        {
            host.GrabFocus();
            PrepareHostSelection();
        }
        else steamInvite.GrabFocus();
    }

    // What the host sees of the participants while the lobby is open.
    private void BuildHostNote()
    {
        var note = new Label { MouseFilter = Control.MouseFilterEnum.Ignore, Visible = false, Theme = GameTheme.Get() };
        note.AddThemeFontSizeOverride("font_size", 20);
        View.AddSibling(note);
        // Top right: the top left belongs to the game's own list of players.
        note.SetAnchorsPreset(Control.LayoutPreset.TopRight);
        note.GrowHorizontal = Control.GrowDirection.Begin;
        note.HorizontalAlignment = HorizontalAlignment.Right;
        note.OffsetLeft = note.OffsetRight = -24;
        note.OffsetTop = note.OffsetBottom = 96;
        var timer = new Godot.Timer { WaitTime = 0.5, Autostart = true };
        note.AddChild(timer);
        timer.Timeout += () =>
        {
            var lines = PartyContext.Lobby.Hosting ? PartyContext.Lobby.Progress() : [];
            note.Visible = lines.Length > 0;
            note.Text = string.Join("\n", lines);
        };
    }

    internal void ResumeLobby()
    {
        if (PartyContext.Lobby.Ready && PartyContext.Trust.Resume is { } ticket)
        {
            var owner = PartyContext.Lobby.OwnerOf(ticket.Lobby);
            if (owner != 0 && owner != ticket.Host)
            {
                status.Text = T("sync.hostChanged");
                return;
            }
            _ = ResumeRequested?.Invoke(ticket.Lobby);
        }
        else status.Text = T("sync.noResume");
    }

    private bool unlockRequired; // deliberately not remembered between sessions
    private Dictionary<string, ShareState> States() => ShareSelection.Resolve(candidates, choices, unlockRequired);

    // Builds what would be sent, and remembers which gameplay MODs stay with the host only.
    private (Plan Plan, Dictionary<string, string> Assets) BuildShare()
    {
        var states = States();
        var kept = HostSelection.KeptToHost(candidates, states);
        var (plan, files) = PartyContext.Files.Snapshot(Shared(), profile.Text.Trim(), kept);
        PartyContext.Mods.HideFromGuests(plan, kept);
        return (plan, files); // the guest is told nothing about them
    }
    private HashSet<string> Shared() => HostSelection.Shared(States());

    private async void PrepareHostSelection()
    {
        if (busy || PartyContext.Lobby.Prepared) return;
        try
        {
            status.Text = T("sync.classifying");
            await ScanCandidates();
        }
        catch (Exception error) { ShowError(error); }
    }

    internal async Task ScanCandidates()
    {
        var data = await PartyContext.Mods.ScanShareCandidates();
        if (!GodotObject.IsInstanceValid(View) || !View.IsInsideTree() || PartyContext.Lobby.Prepared) return;
        candidates = data.Select(row => row.Candidate).ToArray();
        LoadAdvice();
        shareRows = data.ToDictionary(row => row.Candidate.Id, row => (row.Label, row.Bytes, row.Note, row.Source), StringComparer.OrdinalIgnoreCase);
        if (PartyContext.Shares.Selection() is { } last)
        {
            choices.Clear();
            foreach (var (id, value) in last)
                choices[id] = value;
        }
        // The profile marked as default wins over what was chosen last time.
        string name = DefaultProfile();
        if (name.Length > 0 && Profiles().TryGetValue(name, out var standard))
        {
            screenProfile.Text = name;
            profileNote.Text = T("sync.profile.loadedDefault", name);
            UseChoices(standard);
        }
        else RefreshInventory();
        status.Text = T("sync.reviewShared");
    }

    private void SaveSelection() => PartyContext.Shares.SaveSelection(choices);

    internal void Initialize()
    {
        View.Hide();
        View.TreeExiting += OnExitTree;
        View.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.Center);
        View.OffsetLeft = -420;
        View.OffsetRight = 420;
        View.OffsetTop = -440;
        View.OffsetBottom = 440;
        var background = new StyleBoxFlat
        {
            BgColor = new Color("#191717F5"),
            BorderColor = new Color("#796248")
        };
        background.SetBorderWidthAll(1);
        background.SetCornerRadiusAll(7);
        View.AddThemeStyleboxOverride("panel", background);

        var margin = new MarginContainer();
        foreach (string side in new[] { "left", "right", "top", "bottom" })
            margin.AddThemeConstantOverride("margin_" + side, 14);
        View.AddChild(margin);
        var scroll = new ScrollContainer { CustomMinimumSize = new Vector2(800, 840), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        margin.AddChild(scroll);
        var box = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        scroll.AddChild(box);
        box.AddChild(new Label { Text = "Direct Party Sync" });
        box.AddChild(heading);
        box.AddChild(hostControls);

        hostSearch.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        hostControls.AddChild(hostSearch);
        inventory.SetColumnExpand(0, true);
        inventory.SetColumnExpand(1, false);
        inventory.SetColumnCustomMinimumWidth(1, 210);
        hostControls.AddChild(inventory);
        hostControls.AddChild(selectionSummary);
        var reset = new Button { Text = T("sync.resetSelection") };
        var estimate = new Button { Text = T("sync.estimate") };
        AddRow(hostControls, reset, estimate);
        profile.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        var saveProfile = new Button { Text = T("common.save") };
        var loadProfile = new Button { Text = T("sync.profile.load") };
        AddRow(hostControls, profile, saveProfile, loadProfile);

        AddRow(hostControls, host, stopHost, steamInvite);
        var resume = new Button { Text = T("sync.returnLobby") };
        box.AddChild(resume);
        resume.Pressed += ResumeLobby;

        AddRow(box, cancel);
        AddRow(box, restore, cancelTransfer);
        box.AddChild(status);
        box.AddChild(bar);
        menuOnly = [stopHost, steamInvite, resume, restore];
        SetMode(Mode.Menu);
        BuildScreen();
        BuildNotice();
        BuildJoinScreen();
        BuildResumeScreen();
        BuildHostNote();
        restore.Disabled = !PartyContext.Files.CanRestore;
        try
        {
            details.Text = PartyContext.Files.Verify();
            if (details.Text.Length > 0)
                GD.Print($"[DirectPartySync] {details.Text}");
        }
        catch (Exception ex) { ShowError(ex); }

        host.Pressed += StartHosting;
        stopHost.Pressed += StopHosting;
        steamInvite.Pressed += () => { try { PartyContext.Lobby.Invite(); } catch (Exception error) { ShowError(error); } };
        apply.Pressed += Apply;
        restore.Pressed += ConfirmRestore;
        cancelTransfer.Pressed += () => operation?.Cancel();
        cancel.Pressed += () => View.Hide();
        hostSearch.TextChanged += _ => RefreshInventory();
        inventory.ItemEdited += OnShareEdited;
        inventory.ItemCollapsed += item =>
        {
            if (drawing || item.GetMetadata(0).VariantType != Variant.Type.Int) return;
            var category = (ShareCategory)item.GetMetadata(0).AsInt32();
            if (item.Collapsed) collapsed.Add(category);
            else collapsed.Remove(category);
        };
        reset.Pressed += () =>
        {
            if (busy || PartyContext.Lobby.Prepared) return;
            choices.Clear();
            RefreshInventory();
        };
        estimate.Pressed += Estimate;
        saveProfile.Pressed += () => ManageProfile(true);
        loadProfile.Pressed += () => ManageProfile(false);
        var timer = new Godot.Timer { WaitTime = 1, Autostart = true };
        View.AddChild(timer);
        timer.Timeout += () =>
        {
            steamInvite.Disabled = !PartyContext.Lobby.Hosting;
            if (PartyContext.Lobby.Hosting)
                status.Text = string.Join("\n", PartyContext.Lobby.Progress().Prepend(T("sync.accepting")));
        };
    }
    private void OnExitTree()
    {
        lifetime.Cancel();
        PartyContext.Lobby.Reset();
        CleanPending();
    }

    private void RefreshInventory()
    {
        drawing = true;
        inventory.Clear();
        var root = inventory.CreateItem();
        var states = States();
        string filter = hostSearch.Text.Trim();
        bool locked = busy || PartyContext.Lobby.Prepared;
        foreach (var (category, nameKey) in ShareSelection.Names)
        {
            string name = T(nameKey);
            var members = candidates.Where(mod => mod.Category == category &&
                (filter.Length == 0 || mod.Id.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                 shareRows[mod.Id].Label.Contains(filter, StringComparison.OrdinalIgnoreCase))).ToArray();
            if (members.Length == 0) continue;
            var header = inventory.CreateItem(root);
            header.SetCellMode(0, TreeItem.TreeCellMode.Check);
            header.SetText(0, T("sync.categoryHeader", name, members.Count(mod => states[mod.Id] != ShareState.Off), members.Length));
            header.SetChecked(0, members.All(mod => states[mod.Id] != ShareState.Off));
            header.SetEditable(0, !locked && members.Any(mod => !mod.Required));
            header.SetMetadata(0, (int)category);
            header.Collapsed = collapsed.Contains(category) && filter.Length == 0;
            foreach (var mod in members.OrderBy(mod => shareRows[mod.Id].Label, StringComparer.OrdinalIgnoreCase))
            {
                var item = inventory.CreateItem(header);
                var state = states[mod.Id];
                item.SetCellMode(0, TreeItem.TreeCellMode.Check);
                item.SetText(0, shareRows[mod.Id].Label);
                item.SetChecked(0, state != ShareState.Off);
                item.SetEditable(0, !locked && state is ShareState.Chosen or ShareState.Off);
                item.SetMetadata(0, mod.Id);
                item.SetText(1, state == ShareState.Required ? T("share.state.required")
                    : state == ShareState.Dependency ? T("sync.state.dependency")
                    : $"{shareRows[mod.Id].Bytes / 1048576.0:N1} MiB");
                item.SetTooltipText(0, state == ShareState.Required
                    ? T("sync.tip.required")
                    : state == ShareState.Dependency
                        ? T("share.detail.neededBy", string.Join(", ", candidates.Where(other => states[other.Id] != ShareState.Off &&
                            other.Dependencies.Contains(mod.Id, StringComparer.OrdinalIgnoreCase)).Select(other => other.Id)))
                        : mod.Id);
            }
        }
        var on = candidates.Where(mod => states[mod.Id] != ShareState.Off).ToArray();
        selectionSummary.Text = T("sync.summary", on.Length, candidates.Length, on.Sum(mod => shareRows[mod.Id].Bytes) / 1048576.0);
        drawing = false;
        RefreshScreen();
    }

    private void OnShareEdited()
    {
        if (busy || PartyContext.Lobby.Prepared || inventory.GetEdited() is not { } item) return;
        bool enabled = item.IsChecked(0);
        var key = item.GetMetadata(0);
        if (key.VariantType == Variant.Type.String)
            choices[key.AsString()] = enabled;
        else
            foreach (var mod in candidates.Where(mod => mod.Category == (ShareCategory)key.AsInt32() && !mod.Required))
                choices[mod.Id] = enabled;
        // The Tree is still handling the click, so rebuild it afterwards.
        Callable.From(RefreshInventory).CallDeferred();
    }

    private void Estimate()
    {
        if (busy || PartyContext.Lobby.Prepared) return;
        try
        {
            if (candidates.Length == 0) throw new InvalidOperationException(T("sync.error.notClassified"));
            var (plan, files) = PartyContext.Files.Snapshot(Shared(), profile.Text.Trim());
            long bytes = files.Values.Sum(path => new FileInfo(path).Length);
            status.Text = T("sync.estimateResult", plan.Mods.Length, bytes / 1048576.0);
        }
        catch (Exception error) { ShowError(error); }
    }

    private static void AddRow(VBoxContainer box, params Control[] buttons)
    {
        var row = new HBoxContainer();
        box.AddChild(row);
        foreach (var button in buttons)
            row.AddChild(button);
    }

    private async void StartHosting()
    {
        if (busy || PartyContext.Lobby.Prepared) return;
        using var scope = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        operation = scope;
        SetBusy(true);
        string? archive = null;
        try
        {
            if (!PartyContext.Lobby.Ready) throw new InvalidOperationException(T("steam.error.notLaunched"));
            if (candidates.Length == 0) await ScanCandidates();
            var states = States();
            var undecided = candidates.Where(mod => mod.Category == ShareCategory.Unclassified &&
                states[mod.Id] == ShareState.Off && !choices.ContainsKey(mod.Id)).Select(mod => shareRows[mod.Id].Label).ToArray();
            if (undecided.Length > 0)
            {
                if (!await GameDialog.Confirm(T("sync.unclassified.title"),
                        T("sync.unclassified.body") + "\n\n" + string.Join("\n", undecided.Take(12)) +
                        (undecided.Length > 12 ? "\n" + T("common.andMore", undecided.Length - 12) : ""), T("sync.unclassified.confirm"), scope.Token)) return;
                foreach (var mod in candidates.Where(mod => mod.Category == ShareCategory.Unclassified &&
                             states[mod.Id] == ShareState.Off))
                    choices[mod.Id] = false;
            }
            if (!PartyContext.Trust.SkipHostWarning && !await ConfirmHost(scope.Token)) return;
            SaveSelection();
            var (plan, files) = BuildShare();
            details.Text = Describe(plan) + "\n\n" + T("sync.compat") + "\n" + string.Join("\n", PartyContext.Mods.DescribeCompatibility());
            archive = NewWorkFolder() + ".zip";
            string target = archive;
            await Task.Run(() => PartyContext.Transport.Create(target, plan, files, scope.Token), scope.Token);
            PartyContext.Share.Shared(plan.Mods.Select(mod => mod.Id).ToArray());
            PartyContext.Lobby.Prepare(archive);
            archive = null;
            status.Text = T("sync.prepared");
            if (continueHosting != null) ContinueHosting();
        }
        catch (Exception error)
        {
            ShowError(error);
            // The status line is too easy to miss: a button that seems to do nothing.
            if (error is not OperationCanceledException && Screen.Visible)
                await GameDialog.Confirm(T("sync.lobbyFailed"), Loc.Describe(error), "OK", lifetime.Token);
        }
        finally
        {
            if (archive != null) TryDelete(archive);
            operation = null;
            SetBusy(false);
        }
    }

    private async Task<bool> ConfirmHost(CancellationToken stop)
    {
        var remember = new CheckBox { Text = T("sync.hostWarning.hide") };
        bool persist = false;
        remember.Toggled += value => persist = value;
        bool accepted = await GameDialog.Confirm(T("sync.hostWarning.title"), T("sync.hostWarning.body"), T("sync.hostWarning.confirm"), stop, remember);
        if (accepted && persist) PartyContext.Trust.HideHostWarning();
        return accepted;
    }
    private void StopHosting()
    {
        PartyContext.Lobby.Reset();
        status.Text = T("sync.stopped");
        SetBusy(false);
    }

    internal async Task<bool> Preflight(ulong lobby, ulong owner, CancellationToken stop)
    {
        if (busy || PartyContext.Lobby.Prepared) return false;
        // The end of the join does not end the sync: this screen has its own stop button. Rejoining after the
        // restart downloads nothing and does stop with the join.
        using var scope = resuming ? CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, stop)
            : CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        scope.CancelAfter(TimeSpan.FromMinutes(60));
        operation = scope;
        SetBusy(true);
        View.Hide();
        details.Text = "";
        apply.Hide();
        status.Text = T("sync.connecting");
        ResetJoin();
        if (resuming) Stage(1);
        ShowJoinHost(PartyContext.Lobby.Name(owner),
            PartyContext.Lobby.IsFriend(owner),
            PartyContext.Trust.Contains(owner));
        Join.Visible = !resuming;
        bool remember = false;
        string? folder = null;
        try
        {
            CleanPending();
            bool alreadyMatched = false;
            Plan? matchedPlan = null;
            bool trusted = PartyContext.Trust.Contains(owner);
            folder = NewWorkFolder();
            string archive = folder + ".zip";
            nothingToFetch = false;
            await using var stream = await PartyContext.Lobby.Connect(lobby, owner, scope.Token);
            var progress = new Progress<(long Bytes, long Total, Msg Status)>(value =>
            {
                if (!GodotObject.IsInstanceValid(View) || !View.IsInsideTree() || operation != scope) return;
                bar.Visible = value.Total > 0;
                bar.MaxValue = Math.Max(value.Total, 1);
                bar.Value = value.Bytes;
                ReportDownload(value.Bytes, Of(value.Status));
                status.Text = nothingToFetch ? T("sync.preparingHave")
                    : value.Total > 0 ? T("sync.syncing") : Of(value.Status);
            });
            try
            {
                await PartyContext.Transport.Receive(stream, archive, PartyContext.Game.Build(), PartyContext.Files.Reusable(), progress,
                    async (plan, matches, bytes, token) =>
                    {
                        if (plan.SteamBranch != null && PartyContext.Game.SteamBranch() is { } branch &&
                            !string.Equals(plan.SteamBranch, branch, StringComparison.Ordinal))
                            throw new InvalidDataException(T("sync.error.branch", plan.SteamBranch));
                        // An older host sends game rules as a list of files. That is not read any more, and silently not
                        // applying a game rule is the one thing that must not happen.
                        if (plan.Gameplay is { Count: > 0 })
                            throw new InvalidDataException(T("sync.error.oldHost"));
                        if (resuming) Stage(2);
                        if (PartyContext.Files.MatchesActivePlan(plan))
                        {
                            alreadyMatched = true;
                            matchedPlan = plan;
                            return new DownloadChoice(false);
                        }
                        if (resuming)
                            throw new InvalidDataException(T("sync.error.mismatch"));
                        if (!trusted)
                        {
                            var choice = new CheckBox { Text = T("sync.trustHost") };
                            choice.Toggled += value => remember = value;
                            var identity = new HBoxContainer();
                            identity.AddChild(new TextureRect { Texture = TrustedHostsDialog.Avatar(owner), CustomMinimumSize = new Vector2(42, 42),
                                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered });
                            identity.AddChild(choice);
                            string relationship = PartyContext.Lobby.IsFriend(owner)
                                ? T("join.friend") : T("join.notFriend");
                            string name = PartyContext.Lobby.Name(owner).Replace("[", "").Replace("]", "");
                            if (!await GameDialog.Confirm(T("sync.receive.title"),
                                T("sync.receive.body", name, relationship, T("join.firstSync")),
                                T("common.continue"), token, identity)) return new DownloadChoice(false);
                        }                        return await ConfirmDownload(plan, matches, bytes, token);
                    }, scope.Token);
            }
            catch (OperationCanceledException) when (alreadyMatched)
            {
                // The host's settings come before the confirmation: a guest that cannot take a game rule is never "ready".
                status.Text = T("sync.applyingSettings");
                var refused = await SettingsFlow.Gate(matchedPlan!, scope.Token);
                if (refused.Count > 0)
                {
                    status.Text = T("sync.settingsRefused") + "\n" + string.Join("\n", refused.Take(8).Select(line => T("list.bullet", line))) +
                        "\n" + T("sync.settingsRefused.hint");
                    Join.Hide();
                    if (resuming) resumeFailure = status.Text;
                    return false;
                }
                if (stop.IsCancellationRequested)
                {
                    // Everything matches, but the join this began in is gone.
                    status.Text = T("sync.joinAgain");
                    return false;
                }
                await PartyContext.Lobby.ReportVerified(stream, scope.Token);
                status.Text = T("sync.verified");
                Join.Hide();
                if (resuming) Stage(3);
                PartyExit.Joined(MegaCrit.Sts2.Core.Nodes.NGame.Instance?.MainMenu);
                return true;
            }
            GD.Print("[DirectPartySync] download complete; checking the files");
            var path = folder;
            var received = await Task.Run(() => PartyContext.Transport.Stage(archive, path, PartyContext.Game.Build(), scope.Token), scope.Token);
            pending = received;
            pendingHost = (lobby, owner, remember);
            folder = null;
            GD.Print($"[DirectPartySync] files checked; restart={(nothingToFetch || autoRestart.ButtonPressed ? "now" : "on request")}");
            apply.Show();
            details.Text = Describe(received.Plan);
            status.Text = T("sync.received", PartyContext.Lobby.Name(owner));
            // After this method has finished and the join has been told to stop.
            if (nothingToFetch || autoRestart.ButtonPressed) Callable.From(Apply).CallDeferred();
            return false;
        }
        catch (OperationCanceledException)
        {
            GD.Print("[DirectPartySync] the sync was cancelled");
            status.Text = T("settingsflow.cancelled");
            Join.Hide();
            return false;
        }
        catch (Exception error)
        {
            ShowError(error);
            if (resuming) resumeFailure = status.Text;
            return false;
        }
        finally
        {
            if (folder != null) { TryDelete(folder); TryDelete(folder + ".zip"); }
            operation = null;
            SetBusy(false);
        }
    }
    private async Task<DownloadChoice> ConfirmDownload(Plan plan, IReadOnlySet<string> matches, long bytes, CancellationToken token)
    {
        string? branch = PartyContext.Game.SteamBranch();
        if (plan.SteamBranch != null && branch != null && !string.Equals(plan.SteamBranch, branch, StringComparison.Ordinal))
            throw new InvalidDataException(T("sync.error.branch2", plan.SteamBranch, branch));
        var mine = PartyContext.Mods.Installed();
        var installed = mine.Select(mod => mod.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var wanted = plan.Mods.Select(mod => mod.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var required = JoinEligibility.Required(plan);
        var rows = plan.Mods.Select(mod =>
        {
            var files = plan.Files!.Where(file => file.Path.StartsWith(mod.Folder + "/", StringComparison.Ordinal)).ToArray();
            string action = T(files.Length > 0 && files.All(file => matches.Contains(file.Path)) ? "sync.action.reuse"
                : installed.Contains(mod.Id) ? "sync.action.differs" : "sync.action.new");
            return $"[{T(required.Contains(mod.Id) ? "share.state.required" : "join.group.optional")}] {mod.Name ?? mod.Id} {mod.Version} / {action}";
        });
        var local = mine.Where(mod => mod.Loaded && !wanted.Contains(mod.Id))
            .Select(mod => $"[{T(mod.Gameplay ? "join.state.disabled" : "sync.keep")}] {mod.Name ?? mod.Id}");
        var warnings = required.Where(id => !wanted.Contains(id)).Select(id => T("sync.missingDep", id));
        var notes = (plan.Features ?? []).Where(feature => feature.Required && feature.Reason.Length > 0)
            .Select(feature => T("sync.requiredFeature", feature.Reason)).Concat(PartyContext.Mods.ReviewExtensions(plan));
        details.Text = string.Join("\n", rows.Concat(local).Concat(warnings).Concat(notes));
        var optional = PlanRules.OptionalFolders(plan);
        long expanded = plan.Files!.Sum(file => file.Size);
        var descriptions = mine.DistinctBy(mod => mod.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(mod => mod.Id, mod => mod.Description?.ReplaceLineEndings(" ") ?? "",
                StringComparer.OrdinalIgnoreCase);
        // Names and versions come from the host: one short line each.
        static string Line(string value) => (value.Length > 80 ? value[..80] : value).ReplaceLineEndings(" ");
        var shown = plan.Mods.Select(mod =>
        {
            var files = plan.Files!.Where(file => file.Path.StartsWith(mod.Folder + "/", StringComparison.Ordinal)).ToArray();
            var kind = JoinEligibility.Kind(plan, mod, matches, installed);
            return new JoinMod(mod.Id, Line($"{mod.Name ?? mod.Id} {mod.Version}"), descriptions.GetValueOrDefault(mod.Id, ""),
                files.Sum(file => file.Size), files.Where(file => !matches.Contains(file.Path)).Sum(file => file.Size),
                required.Contains(mod.Id), mod.Folder != null && optional.Contains(mod.Folder) ? mod.Folder : null, kind);
        }).ToList();
        shown.AddRange(mine.Where(mod => mod.Loaded && mod.Gameplay && !wanted.Contains(mod.Id))
            .Select(mod => new JoinMod(mod.Id, $"{mod.Name ?? mod.Id} {mod.Version}",
                descriptions.GetValueOrDefault(mod.Id, ""), 0, 0, false, null, JoinKind.Disabled)));
        ResetJoin(shown, warnings);
        nothingToFetch = bytes == 0;
        approveDownload.Text = nothingToFetch ? T("sync.restartJoin") : T("join.syncAndJoin");
        autoRestart.Visible = !nothingToFetch;
        // The disabled "apply" button would show a second, identical label beside the review buttons.
        apply.Hide();
        approveDownload.Show();
        rejectDownload.Show();
        status.Text = nothingToFetch ? T("sync.allHave")
            : T("sync.compared", bytes / 1048576.0, expanded / 1048576.0);
        var review = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Continue() => review.TrySetResult(true);
        void Reject() => review.TrySetResult(false);
        approveDownload.Pressed += Continue;
        rejectDownload.Pressed += Reject;
        try
        {
            if (!await review.Task.WaitAsync(token)) return new DownloadChoice(false);
            bool accept = nothingToFetch || await GameDialog.Confirm(T("sync.approve.title"),
                T("sync.approve.body", plan.GameBuild, bytes / 1048576.0, expanded / 1048576.0),
                T("sync.approve.confirm"), token);
            if (accept && !nothingToFetch)
                StartDownload(plan.Files!.Where(file => !matches.Contains(file.Path))
                    .GroupBy(file => file.Path.Split('/', 2)[0], StringComparer.Ordinal)
                    .Where(group => !declined.Contains(group.Key))
                    .Select(group => (group.Key, Line(string.Join(" / ", plan.Mods.Where(mod => mod.Folder == group.Key)
                        .Select(mod => mod.Name ?? mod.Id).DefaultIfEmpty(group.Key))), group.Sum(file => file.Size))));
            return new DownloadChoice(accept, declined.ToHashSet(optional.Comparer));
        }
        finally
        {
            if (GodotObject.IsInstanceValid(View))
            {
                approveDownload.Pressed -= Continue;
                rejectDownload.Pressed -= Reject;
                choosing = false;
                RefreshJoin();
                approveDownload.Hide();
                rejectDownload.Hide();
            }
        }
    }
    private async void ConfirmRestore()
    {
        if (busy || PartyContext.Lobby.Prepared)
            return;
        try
        {
            if (!await GameDialog.Confirm(T("sync.restore.title"), T("sync.restore.body"), T("sync.restore.confirm"), lifetime.Token)) return;
            if (!await GameDialog.Restore(lifetime.Token)) return;
            PartyContext.Game.Restart();
        }
        catch (Exception error) { ShowError(error); }
    }

    private void Apply()
    {
        if (pending == null)
            return;
        try
        {
            string backup = PartyContext.Files.Apply(pending);
            if (pendingHost is { } hostInfo)
            {
                try
                {
                    PartyContext.Trust.Apply(hostInfo.Lobby, hostInfo.Owner, hostInfo.Remember, Convert.ToHexString(
                        System.Security.Cryptography.SHA256.HashData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(pending.Plan))));
                }
                catch (Exception error) { GD.PushWarning($"[DPS Steam] {error.Message}"); }
            }
            GD.Print($"[DirectPartySync] Backup: {backup}");
            CleanPending();
            PartyContext.Game.Restart();
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private static string NewWorkFolder() => PartyContext.Files.NewWorkFolder();

    private static string Describe(Plan plan)
    {
        var mods = plan.Mods.Select(m => $"{m.Name ?? m.Id} [{m.Id}] {m.Version} / {m.Source}" +
            (m.Enabled ? "" : T("sync.describe.disabled")) + (m.WorkshopId is ulong id ? $" / Workshop {id}" : "") +
            T("sync.describe.order", m.ConfiguredOrder + 1, m.LoadedOrder + 1));
        string configs = plan.Gameplay == null ? "" : string.Join("\n", plan.Gameplay.Select(
            item => $"{item.Key}  {string.Join(", ", item.Value.Select(field => field.Key))}"));
        string size = plan.Files == null ? "" : $" / {plan.Files.Sum(file => file.Size) / 1048576.0:N1} MiB";
        return $"STS2 {plan.GameBuild} / {plan.Profile}\n\nMOD ({plan.Mods.Length})\n{string.Join("\n", mods)}" +
            "\n\n" + T("sync.describe.files") + size +
            (configs.Length == 0 ? "" : "\n\n" + T("sync.describe.gameplay") + "\n" + configs);
    }

    private void SetBusy(bool value)
    {
        busy = value;
        if (!GodotObject.IsInstanceValid(View) || !View.IsInsideTree())
            return;
        host.Disabled = busy || PartyContext.Lobby.Prepared;
        RefreshInventory();
        stopHost.Disabled = !PartyContext.Lobby.Prepared;
        apply.Disabled = busy || PartyContext.Lobby.Prepared || pending == null;
        cancelTransfer.Disabled = !busy;
        restore.Disabled = busy || PartyContext.Lobby.Prepared || !PartyContext.Files.CanRestore;
        if (!busy)
            bar.Hide();
    }

    private void ShowError(Exception error)
    {
        if (error is OperationCanceledException && operation?.IsCancellationRequested == true)
        {
            if (GodotObject.IsInstanceValid(View) && View.IsInsideTree())
                status.Text = T("sync.cancelledOp");
            return;
        }
        GD.PushWarning($"[DirectPartySync] {error}");
        if (error is EndOfStreamException) // the other side gave up; say that, not the .NET wording
            error = new IOException(T("sync.error.hostLost"), error);
        if (GodotObject.IsInstanceValid(View) && View.IsInsideTree())
            status.Text = Loc.Describe(error);
    }

    private void CleanPending()
    {
        if (pending == null)
            return;
        TryDelete(pending.Folder);
        TryDelete(pending.Archive);
        pending = null;
        pendingHost = null;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, true);
            else
                File.Delete(path);
        }
        catch (IOException ex) { GD.PushWarning(ex.Message); }
        catch (UnauthorizedAccessException ex) { GD.PushWarning(ex.Message); }
    }
}
