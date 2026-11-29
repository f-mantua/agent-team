using AgentTeam.Storage.Sqlite;

namespace AgentTeam.Storage.Sqlite.Tests;

/// <summary>The data folder and the database are readable by their owner only (security review, A02).</summary>
public class FilePermissionTests
{
    private const UnixFileMode OwnerOnlyFolder = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode OwnerOnlyFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    [Fact]
    public async Task A_new_data_folder_and_its_database_are_owner_only()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix permissions");
            return;
        }
        var root = Directory.CreateTempSubdirectory("agent-team-perm-").FullName;
        var dir = Path.Combine(root, "data");
        try
        {
            await using (new SqliteTeamStore(dir))
            {
                Assert.Equal(OwnerOnlyFolder, File.GetUnixFileMode(dir));
                Assert.Equal(OwnerOnlyFile, File.GetUnixFileMode(Path.Combine(dir, SqliteTeamStore.DatabaseFileName)));
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task An_existing_world_readable_data_folder_is_tightened()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix permissions");
            return;
        }
        var dir = Directory.CreateTempSubdirectory("agent-team-perm-").FullName;
        try
        {
            File.SetUnixFileMode(dir, OwnerOnlyFolder | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            var db = Path.Combine(dir, SqliteTeamStore.DatabaseFileName);
            await using (new SqliteTeamStore(dir))
            {
            }
            File.SetUnixFileMode(db, OwnerOnlyFile | UnixFileMode.GroupRead | UnixFileMode.OtherRead);

            await using (new SqliteTeamStore(dir))
            {
                Assert.Equal(OwnerOnlyFolder, File.GetUnixFileMode(dir));
                Assert.Equal(OwnerOnlyFile, File.GetUnixFileMode(db));
            }
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
