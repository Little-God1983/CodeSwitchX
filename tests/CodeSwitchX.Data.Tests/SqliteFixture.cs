using CodeSwitchX.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodeSwitchX.Data.Tests;

/// <summary>A fresh migrated SQLite file per test class instance, deleted on dispose.</summary>
public sealed class SqliteFixture : IAsyncDisposable
{
    public SqliteFixture()
    {
        Root = Path.Combine(Path.GetTempPath(), "csx-data-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
        DatabaseFile = Path.Combine(Root, "test.db");
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddCodeSwitchXData(DatabaseFile);
        Services = services.BuildServiceProvider();
    }

    public string Root { get; }
    public string DatabaseFile { get; }
    public ServiceProvider Services { get; }

    public async Task InitializeAsync()
    {
        await Services.GetRequiredService<DatabaseInitializer>().InitializeAsync(CancellationToken.None);
    }

    public T Get<T>() where T : notnull => Services.GetRequiredService<T>();

    /// <summary>
    /// For a connection of a test's own to <paramref name="file"/>, as another process would open one. Not pooled (#500): its pool would hold the file open
    /// after the test, and <see cref="DisposeAsync"/> clears the pool of the app's connections alone.
    /// </summary>
    public static string Unpooled(string file) => new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString();

    public async ValueTask DisposeAsync()
    {
        string? connectionString;
        await using (var db = await Get<IDbContextFactory<CodeSwitchXDbContext>>().CreateDbContextAsync())
        {
            connectionString = db.Database.GetConnectionString();
        }

        await Services.DisposeAsync();
        // This database's pool, not every pool (#500): the test classes run side by side, and clearing them all closed the connections the others were using.
        await using (var own = new SqliteConnection(connectionString))
        {
            SqliteConnection.ClearPool(own);
        }

        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // best effort; the temp folder is cleaned by the OS eventually
        }
    }
}
