using System.IO.Compression;
using CauldronServer.Configuration;
using CauldronServer.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CauldronServer.Tests;

/// <summary>
/// An entry in an incoming zip's Backups never deletes the live one of the same name: the incoming one goes into the
/// restored world and the replaced save tree, with the live one in it, stays aside. Since 2026-11-28 (Security, due
/// 11/27) the replaced save tree stays aside after every restore, so each restore leaves one.
/// </summary>
public sealed class RestoreKeepsLiveBackupsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cauldron-livebk-" + Guid.NewGuid().ToString("N"));
    private string Saved => Path.Combine(_root, "userdir", "Saved");
    private string World => Path.Combine(Saved, "SaveGames", "savegame_0");

    public RestoreKeepsLiveBackupsTests()
    {
        Directory.CreateDirectory(World);
        Directory.CreateDirectory(Path.Combine(_root, "data"));
        File.WriteAllText(Path.Combine(World, "Actors.sav"), "live world");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private void Live(string name, string text)
    {
        var path = Path.Combine(World, "Backups", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private async Task Restore(string text, params string[] backups)
    {
        var incoming = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".zip");
        using (var zip = ZipFile.Open(incoming, ZipArchiveMode.Create))
        {
            foreach (var name in backups.Select(b => "savegame_0/Backups/" + b).Prepend("savegame_0/Actors.sav"))
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(text);
            }
        }
        var options = Options.Create(new CauldronServerOptions
        {
            GameUserDir = Path.Combine(_root, "userdir"),
            SaveDir = Path.Combine(_root, "saves"),
            HmacKeyPath = Path.Combine(_root, "data", "hmac.key"),
            SnapshotsEnabled = false,
        });
        using var service = new SaveOrchestratorService(
            NullLogger<SaveOrchestratorService>.Instance,
            options,
            new PipeServerState(NullLogger<PipeServerState>.Instance),
            new CauldronRestartCoordinator(NullLogger<CauldronRestartCoordinator>.Instance, options));
        await service.StartAsync(CancellationToken.None);
        Assert.True(await service.RestoreFromZipPathAsync(incoming, "test", "import"));
        await service.StopAsync(CancellationToken.None);
    }

    private string[] Aside() => Directory.Exists(Saved) ? Directory.GetDirectories(Saved, "SaveGames.old-*") : [];

    private string[] EveryText() => Directory.GetFiles(Saved, "*", SearchOption.AllDirectories).Select(File.ReadAllText).ToArray();

    [Theory]
    [InlineData("2026-10-15_20.00.00/Actors.sav", "2026-10-15_20.00.00/Actors.sav")]
    [InlineData("2026-10-15_20.00.00/Actors.sav", "2026-10-15_20.00.00/Other.sav")]
    [InlineData("notes.txt", "notes.txt")]
    public async Task A_same_named_entry_never_deletes_the_live_one(string live, string incoming)
    {
        Live(live, "live backup");

        await Restore("incoming", incoming);

        var old = Assert.Single(Aside());
        Assert.Equal("live backup", File.ReadAllText(Path.Combine(old, "savegame_0", "Backups", live)));
        Assert.Equal("incoming", File.ReadAllText(Path.Combine(World, "Backups", incoming)));
        Assert.Equal("incoming", File.ReadAllText(Path.Combine(World, "Actors.sav")));
    }

    [Fact]
    public async Task The_other_live_entries_still_move_into_the_restored_world()
    {
        Live("same/Actors.sav", "live same");
        Live("other/Actors.sav", "live other");

        await Restore("incoming", "same/Actors.sav");

        Assert.Equal("live other", File.ReadAllText(Path.Combine(World, "Backups", "other", "Actors.sav")));
        Assert.Contains("live same", EveryText());
    }

    [Fact]
    public async Task A_second_restore_keeps_what_the_first_set_aside_and_its_own()
    {
        Live("same/Actors.sav", "live backup");

        await Restore("first", "same/Actors.sav");
        await Restore("second", "same/Actors.sav");

        // one replaced tree per restore, each kept whole
        Assert.Equal(2, Aside().Length);
        var kept = EveryText();
        Assert.Contains("live backup", kept);
        Assert.Contains("first", kept);
        Assert.Contains("second", kept);
    }

    [Fact]
    public async Task With_no_same_name_the_replaced_tree_is_kept_whole_too()
    {
        Live("live/Actors.sav", "live backup");

        await Restore("incoming", "new/Actors.sav");

        // the live backups still move into the restored world, and the replaced world stays aside, never deleted
        var old = Assert.Single(Aside());
        Assert.Equal("live world", File.ReadAllText(Path.Combine(old, "savegame_0", "Actors.sav")));
        // the live backups moved out entry by entry into the restored world's Backups: what stays in the kept tree is empty
        var oldBackups = Path.Combine(old, "savegame_0", "Backups");
        Assert.False(Directory.Exists(oldBackups) && Directory.EnumerateFileSystemEntries(oldBackups).Any());
        Assert.Equal("live backup", File.ReadAllText(Path.Combine(World, "Backups", "live", "Actors.sav")));
        Assert.Matches(@"^SaveGames\.old-[0-9]{8}T[0-9]{6}Z-[0-9a-f]{4}$", Path.GetFileName(old));
    }
}
