using CauldronServer.Services;

namespace CauldronServer.Tests;

/// <summary>
/// A world restore never writes through a link (2026-11-18). The Saved folder and every folder above it must be
/// real folders, except the server's own folder kept on a second drive; the live save folder and the folders the
/// restore makes beside it must be real folders. Checked before the game is stopped, and again right before every
/// folder is made, renamed or deleted.
/// </summary>
public sealed class RestoreFoldersTests : IDisposable
{
    private const long KiB = RestoreTestServer.KiB;
    private readonly List<RestoreTestServer> _servers = new();

    public void Dispose()
    {
        foreach (var s in _servers) s.Dispose();
    }

    private RestoreTestServer Server(Func<string, string>? userDir = null, bool liveWorld = true)
    {
        var s = new RestoreTestServer(userDir, liveWorld);
        _servers.Add(s);
        return s;
    }

    // ---- refused before the stop ----

    [Fact]
    public async Task A_Saved_folder_that_is_a_link_is_refused_before_the_game_is_stopped()
    {
        var s = Server(liveWorld: false);
        Directory.CreateDirectory(s.UserDir);
        s.MakeFolderLink(s.SavedDir, s.Outside);

        Assert.False(await s.Restore(s.Zip("w.zip", withWorld: true)));

        Assert.Equal(0, s.Coordinator.KillRequests);
        s.OutsideUntouched();
        Assert.Empty(s.Service.ListSnapshots());
    }

    [Fact]
    public async Task A_user_folder_that_is_a_link_is_refused_before_the_game_is_stopped()
    {
        var s = Server(liveWorld: false);
        Directory.CreateDirectory(Path.GetDirectoryName(s.UserDir)!);
        s.MakeFolderLink(s.UserDir, s.Outside);

        Assert.False(await s.Restore(s.Zip("w.zip", withWorld: true)));

        Assert.Equal(0, s.Coordinator.KillRequests);
        s.OutsideUntouched();
    }

    [Fact]
    public async Task A_live_save_folder_that_is_a_link_is_refused_before_the_game_is_stopped()
    {
        var s = Server(liveWorld: false);
        Directory.CreateDirectory(s.SavedDir);
        s.MakeFolderLink(s.Tree, s.Outside);

        Assert.False(await s.Restore(s.Zip("w.zip", withWorld: true)));

        Assert.Equal(0, s.Coordinator.KillRequests);
        s.OutsideUntouched();
        Assert.Empty(Directory.GetDirectories(s.SavedDir, "*.incoming-*"));
    }

    // ---- a link that appears after the first check ----

    [Fact]
    public async Task A_link_put_in_place_of_the_live_save_folder_before_it_is_moved_aside_stops_the_restore()
    {
        var s = Server();
        var real = Path.Combine(s.Root, "real-tree");
        s.Service.TestBeforeMove = step =>
        {
            if (step != "move-live-aside") return;
            Directory.Move(s.Tree, real);
            s.MakeFolderLink(s.Tree, s.Outside);
        };

        Assert.False(await s.Restore(s.Zip("w.zip", withWorld: true)));

        Assert.Equal(1, s.Coordinator.KillRequests);
        s.OutsideUntouched();
        Assert.True(RestoreFolders.IsLink(s.Tree), "the link was left where it was, not renamed");
        Assert.Empty(Directory.GetDirectories(s.SavedDir, "*.old-*"));
        Assert.Empty(Directory.GetDirectories(s.SavedDir, "*.incoming-*"));
        Assert.Equal("live world", File.ReadAllText(Path.Combine(real, RestoreTestServer.LiveFile)));
    }

    [Fact]
    public async Task A_link_put_in_place_of_the_Saved_folder_before_the_new_world_moves_in_stops_the_restore()
    {
        var s = Server();
        var realSaved = Path.Combine(s.Root, "real-saved");
        s.Service.TestBeforeMove = step =>
        {
            if (step != "move-incoming-in") return;
            Directory.Move(s.SavedDir, realSaved);
            s.MakeFolderLink(s.SavedDir, s.Outside);
        };

        Assert.False(await s.Restore(s.Zip("w.zip", withWorld: true)));

        Assert.Equal(1, s.Coordinator.KillRequests);
        s.OutsideUntouched();
        // Nothing went through the link: the moved-aside world and the unpacked one are both still in the real
        // folder, for staff to put back (the rollback refuses to rename through the link too).
        Assert.Single(Directory.GetDirectories(realSaved, "*.old-*"));
    }

    [Fact]
    public async Task A_link_put_in_the_staging_folder_before_the_unpack_stops_it()
    {
        var s = Server();
        s.Service.TestBeforeMove = step =>
        {
            if (step != "unpack") return;
            var staging = Directory.GetDirectories(s.SavedDir, "*.incoming-*").Single();
            s.MakeFolderLink(Path.Combine(staging, "linked"), s.Outside);
        };

        Assert.False(await s.Restore(s.Zip("w.zip", withWorld: true, ("linked/x.bin", 2 * KiB))));

        Assert.Equal(1, s.Coordinator.KillRequests);
        s.OutsideUntouched();
        Assert.Equal("live world", s.LiveText());
        Assert.Empty(Directory.GetDirectories(s.SavedDir, "*.incoming-*"));
    }

    // ---- the server's own folder on a second drive ----

    // Two stand-in "drives" inside the test folder: C\servers\game\1001 is a link to D\servers\game\1001, and the
    // user folder sits under it, as a hosting panel keeps a server on a second drive.
    private static string DriveC(string root) => Path.Combine(root, "C") + Path.DirectorySeparatorChar;
    private static string DriveD(string root) => Path.Combine(root, "D") + Path.DirectorySeparatorChar;
    private static string ServerC(string root) => Path.Combine(DriveC(root), "servers", "game", "1001");

    private static SecondDriveRule TwoDrives(string root, string serverFolder) => new()
    {
        ServerFolder = serverFolder,
        DriveOf = p => p.StartsWith(DriveC(root), StringComparison.Ordinal) ? DriveC(root)
            : p.StartsWith(DriveD(root), StringComparison.Ordinal) ? DriveD(root) : null,
        IsFixedDrive = _ => true,
    };

    private RestoreTestServer SecondDriveServer()
    {
        var s = Server(root => Path.Combine(ServerC(root), "userdir"), liveWorld: false);
        var real = Path.Combine(DriveD(s.Root), "servers", "game", "1001");
        var live = Path.Combine(real, "userdir", "Saved", "SaveGames", RestoreTestServer.LiveFile);
        Directory.CreateDirectory(Path.GetDirectoryName(live)!);
        File.WriteAllText(live, "live world");
        Directory.CreateDirectory(Path.GetDirectoryName(ServerC(s.Root))!);
        s.MakeFolderLink(ServerC(s.Root), real);
        s.Service.FolderRule = _ => TwoDrives(s.Root, ServerC(s.Root));
        return s;
    }

    [Fact]
    public async Task A_server_folder_kept_on_a_second_drive_still_restores_in_its_real_folder()
    {
        var s = SecondDriveServer();

        Assert.True(await s.Restore(s.Zip("w.zip", withWorld: true)));

        Assert.Equal(1, s.Coordinator.KillRequests);
        var realTree = Path.Combine(DriveD(s.Root), "servers", "game", "1001", "userdir", "Saved", "SaveGames");
        Assert.Equal("restored world", File.ReadAllText(Path.Combine(realTree, RestoreTestServer.WorldEntry)));
        Assert.True(RestoreFolders.IsLink(ServerC(s.Root)), "the server folder link is still the link");
        Assert.Single(s.Service.ListSnapshots());
    }

    [Fact]
    public async Task Without_the_second_drive_rule_the_same_link_is_refused_before_the_game_is_stopped()
    {
        var s = SecondDriveServer();
        s.Service.FolderRule = _ => TwoDrives(s.Root, Path.Combine(s.Root, "some-other-folder"));

        Assert.False(await s.Restore(s.Zip("w.zip", withWorld: true)));

        Assert.Equal(0, s.Coordinator.KillRequests);
    }

    [Fact]
    public void A_server_folder_link_to_another_servers_folder_is_refused()
    {
        var s = Server(r => Path.Combine(ServerC(r), "userdir"), liveWorld: false);
        var other = Path.Combine(DriveD(s.Root), "servers", "game", "2002");
        Directory.CreateDirectory(Path.Combine(other, "userdir", "Saved"));
        Directory.CreateDirectory(Path.GetDirectoryName(ServerC(s.Root))!);
        s.MakeFolderLink(ServerC(s.Root), other);

        Assert.NotNull(RestoreFolders.Problem(s.SavedDir, TwoDrives(s.Root, ServerC(s.Root)), out _));
    }

    [Fact]
    public void A_link_one_level_above_the_server_folder_is_refused()
    {
        var s = Server(liveWorld: false);
        var realGame = Path.Combine(s.Root, "elsewhere", "game");
        Directory.CreateDirectory(Path.Combine(realGame, "1001", "userdir", "Saved"));
        var gameFolder = Path.Combine(s.Root, "servers", "game");
        Directory.CreateDirectory(Path.GetDirectoryName(gameFolder)!);
        s.MakeFolderLink(gameFolder, realGame);
        var saved = Path.Combine(gameFolder, "1001", "userdir", "Saved");

        var why = RestoreFolders.Problem(saved, SecondDriveRule.ForUserFolder(Path.Combine(gameFolder, "1001", "userdir")), out _);

        Assert.NotNull(why);
        Assert.Contains("link", why);
    }

    [Fact]
    public void Folders_that_do_not_exist_yet_are_fine_and_kept_as_written()
    {
        var s = Server(liveWorld: false);

        var why = RestoreFolders.Problem(s.SavedDir, SecondDriveRule.ForUserFolder(s.UserDir), out var real);

        Assert.Null(why);
        Assert.Equal(Path.GetFullPath(s.SavedDir), real);
    }

    [Fact]
    public void A_file_where_a_folder_should_be_is_refused()
    {
        var s = Server(liveWorld: false);
        Directory.CreateDirectory(s.UserDir);
        File.WriteAllText(s.SavedDir, "a file, not a folder");

        Assert.NotNull(RestoreFolders.Problem(s.SavedDir, SecondDriveRule.ForUserFolder(s.UserDir), out _));
        Assert.NotNull(RestoreFolders.EntryProblem(s.SavedDir));
    }

    // ---- the restore's own clean-up never goes through a link ----

    [Fact]
    public void Deleting_a_restore_folder_removes_a_link_inside_it_and_never_what_it_points_at()
    {
        var s = Server(liveWorld: false);
        var folder = Path.Combine(s.Root, "SaveGames.old-test");
        Directory.CreateDirectory(Path.Combine(folder, "deeper"));
        File.WriteAllText(Path.Combine(folder, "deeper", "a.sav"), "a");
        s.MakeFolderLink(Path.Combine(folder, "deeper", "linked"), s.Outside);

        RestoreFolders.DeleteTree(folder);

        Assert.False(Directory.Exists(folder));
        s.OutsideUntouched();
    }

    [Fact]
    public void A_restore_folder_that_is_itself_a_link_is_not_deleted()
    {
        var s = Server(liveWorld: false);
        var link = Path.Combine(s.Root, "SaveGames.old-link");
        s.MakeFolderLink(link, s.Outside);

        Assert.Throws<IOException>(() => RestoreFolders.DeleteTree(link));

        s.OutsideUntouched();
        Assert.True(RestoreFolders.IsLink(link));
    }

    // ---- 2026-11-26 (Security): a link inside the saves a restore would replace stops the restore before it writes ----

    private static void AssertOneAlarmRow(RestoreTestServer s, string name, string step)
    {
        var rows = s.Service.Database.RecentAudit(50).Where(r => r.Action == SaveOrchestratorService.LinkRefusedAction).ToList();
        var row = Assert.Single(rows);
        Assert.Equal(name, row.Target);
        Assert.Contains($"\"step\":\"{step}\"", row.DetailJson);
    }

    private static void AssertNoAlarmRow(RestoreTestServer s) =>
        Assert.DoesNotContain(s.Service.Database.RecentAudit(50), r => r.Action == SaveOrchestratorService.LinkRefusedAction);

    // The live saves as they were: the live world, no restore folder beside them.
    private static void AssertLiveSavesAsTheyWere(RestoreTestServer s)
    {
        Assert.Equal("live world", s.LiveText());
        Assert.Empty(Directory.GetDirectories(s.SavedDir, "SaveGames.incoming-*"));
        Assert.Empty(Directory.GetDirectories(s.SavedDir, "SaveGames.old-*"));
    }

    [Theory]
    [InlineData("linked")]
    [InlineData("savegame_0/linked")]
    [InlineData("savegame_0/Backups/linked")]
    public async Task A_junction_inside_the_replaced_saves_stops_the_restore_before_the_game_is_stopped(string at)
    {
        var s = Server();
        var link = Path.Combine(s.Tree, at.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        s.MakeFolderLink(link, s.Outside); // a junction on Windows, a symbolic link elsewhere

        Assert.False(await s.Restore(s.Zip("w.zip", withWorld: true)));

        Assert.Equal(0, s.Coordinator.KillRequests);
        s.LiveWorldUntouched();
        s.OutsideUntouched();
        Assert.True(RestoreFolders.IsLink(link), "the link is still where it was: not removed, not followed");
        AssertOneAlarmRow(s, "linked", "before-stop");
    }

    [Fact]
    public async Task A_folder_symbolic_link_inside_the_replaced_saves_stops_the_restore_before_the_game_is_stopped()
    {
        var s = Server();
        var link = Path.Combine(s.Tree, "savegame_0", "linked-folder");
        if (!s.MakeSymbolicLink(link, s.Outside, folder: true)) return;

        Assert.False(await s.Restore(s.Zip("w.zip", withWorld: true)));

        Assert.Equal(0, s.Coordinator.KillRequests);
        s.LiveWorldUntouched();
        s.OutsideUntouched();
        Assert.True(RestoreFolders.IsLink(link));
        AssertOneAlarmRow(s, "linked-folder", "before-stop");
    }

    [Fact]
    public async Task A_file_link_inside_the_replaced_saves_stops_the_restore_before_the_game_is_stopped()
    {
        var s = Server();
        var link = Path.Combine(s.Tree, "savegame_0", "Slot.sav");
        if (!s.MakeSymbolicLink(link, Path.Combine(s.Outside, "outside.txt"), folder: false)) return;

        Assert.False(await s.Restore(s.Zip("w.zip", withWorld: true)));

        Assert.Equal(0, s.Coordinator.KillRequests);
        s.LiveWorldUntouched();
        s.OutsideUntouched();
        Assert.True(RestoreFolders.IsLink(link));
        AssertOneAlarmRow(s, "Slot.sav", "before-stop");
    }

    [Theory]
    [InlineData("make-staging")]
    [InlineData("move-live-aside")]
    public async Task A_link_that_appears_in_the_saves_after_the_stop_stops_the_restore_before_it_writes_to_them(string step)
    {
        var s = Server();
        var link = Path.Combine(s.Tree, "savegame_0", "linked");
        s.Service.TestBeforeMove = at => { if (at == step) s.MakeFolderLink(link, s.Outside); };

        Assert.False(await s.Restore(s.Zip("w.zip", withWorld: true)));

        Assert.Equal(1, s.Coordinator.KillRequests);
        AssertLiveSavesAsTheyWere(s);
        s.OutsideUntouched();
        Assert.True(RestoreFolders.IsLink(link));
        AssertOneAlarmRow(s, "linked", step);
    }

    [Theory]
    [InlineData("keep-backups")]
    [InlineData("keep-old")]
    public async Task A_link_that_appears_in_the_replaced_saves_after_the_swap_keeps_them_whole_and_raises_the_alarm(string step)
    {
        var s = Server();
        string? link = null;
        s.Service.TestBeforeMove = at =>
        {
            if (at != step) return;
            var old = Directory.GetDirectories(s.SavedDir, "SaveGames.old-*").Single();
            link = Path.Combine(old, "savegame_0", "linked");
            s.MakeFolderLink(link, s.Outside);
        };

        Assert.True(await s.Restore(s.Zip("w.zip", withWorld: true)));

        Assert.Equal("restored world", s.RestoredText());
        s.OutsideUntouched();
        var kept = Assert.Single(Directory.GetDirectories(s.SavedDir, "SaveGames.old-*"));
        Assert.Equal("live world", File.ReadAllText(Path.Combine(kept, RestoreTestServer.LiveFile)));
        Assert.NotNull(link);
        Assert.True(RestoreFolders.IsLink(link!), "the link is still where it was: not removed, not followed");
        AssertOneAlarmRow(s, "linked", step);
    }

    [Fact]
    public async Task Saves_with_no_link_restore_as_before_and_raise_no_alarm()
    {
        var s = Server();

        Assert.True(await s.Restore(s.Zip("w.zip", withWorld: true)));

        Assert.Equal("restored world", s.RestoredText());
        // the replaced saves are kept whole beside the restored ones (Security, due 2026-11-27), never deleted
        var kept = Assert.Single(Directory.GetDirectories(s.SavedDir, "SaveGames.old-*"));
        Assert.Equal("live world", File.ReadAllText(Path.Combine(kept, RestoreTestServer.LiveFile)));
        // the restore's own audit row names the kept folder, so it can be found again from the record
        var row = Assert.Single(s.Service.Database.RecentAudit(50), r => r.Action == "snapshot.import_restore");
        Assert.Contains($"\"replaced_saves_kept\":\"{Path.GetFileName(kept)}\"", row.DetailJson);
        AssertNoAlarmRow(s);
    }

    [Fact]
    public void The_walk_finds_a_link_at_any_depth_and_never_follows_one()
    {
        var s = Server(liveWorld: false);
        var deep = Path.Combine(s.Tree, "a", "b", "c");
        Directory.CreateDirectory(deep);
        File.WriteAllText(Path.Combine(deep, "x.sav"), "x");
        Assert.Null(RestoreFolders.FirstLinkInside(s.Tree));
        Assert.Null(RestoreFolders.FirstLinkInside(Path.Combine(s.Root, "missing")));

        var link = Path.Combine(deep, "linked");
        s.MakeFolderLink(link, s.Outside);
        Assert.Equal(Path.GetFullPath(link), RestoreFolders.FirstLinkInside(s.Tree));

        var top = Path.Combine(s.Root, "top-link");
        s.MakeFolderLink(top, s.Tree);
        Assert.Equal(Path.GetFullPath(top), RestoreFolders.FirstLinkInside(top));
    }

    [Fact]
    public void A_tree_deeper_than_the_walk_goes_answers_its_deepest_folder()
    {
        var s = Server(liveWorld: false);
        var at = s.Tree;
        for (var i = 0; i < RestoreFolders.LinkWalkMaxDepth; i++) at = Path.Combine(at, "d");
        Directory.CreateDirectory(at);
        Assert.Null(RestoreFolders.FirstLinkInside(s.Tree));

        var deeper = Path.Combine(at, "d");
        Directory.CreateDirectory(deeper);
        Assert.Equal(Path.GetFullPath(deeper), RestoreFolders.FirstLinkInside(s.Tree));
    }

    [Theory]
    [InlineData(@"C:\servers\1001\Saved\SaveGames\savegame_0\linked", "linked")]
    [InlineData("/srv/a/Slot.sav", "Slot.sav")]
    [InlineData("/srv/a/we<i>rd&name", "we_i_rd_name")]
    [InlineData("/srv/a/", "a")]
    [InlineData("", "(none)")]
    public void The_alarm_row_names_only_the_links_own_name(string path, string expected)
    {
        if (!OperatingSystem.IsWindows() && path.Contains('\\')) path = path.Replace('\\', '/');
        Assert.Equal(expected, SaveOrchestratorService.AlarmName(path));
    }

    [Fact]
    public void A_long_link_name_is_cut_to_80_characters_in_the_alarm_row()
    {
        Assert.Equal(new string('n', 80), SaveOrchestratorService.AlarmName(Path.Combine("x", new string('n', 120))));
    }
}
