using CodeSwitchX.Core.Persistence;
using CodeSwitchX.Data.Stores;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodeSwitchX.Data;

public static class DataServiceCollectionExtensions
{
    public static IServiceCollection AddCodeSwitchXData(this IServiceCollection services, string databaseFile)
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databaseFile,
            Mode = SqliteOpenMode.ReadWriteCreate,
            // A cache of its own per connection (#273): a shared one made a read of a table wait for a write to it in
            // progress, up to the command timeout; with write-ahead logging, a read now sees what was committed, at once.
            Cache = SqliteCacheMode.Private,
            Pooling = true,
        }.ToString();

        services.AddSingleton<SqlitePragmaInterceptor>();
        services.AddPooledDbContextFactory<CodeSwitchXDbContext>((sp, options) => options
            // A collection in a query goes as one JSON parameter: EF Core 10 sends one parameter per item by default, and
            // SQLite takes at most 32,766 of them in a statement.
            .UseSqlite(connectionString, sqlite => sqlite.UseParameterizedCollectionMode(ParameterTranslationMode.Parameter))
            .AddInterceptors(sp.GetRequiredService<SqlitePragmaInterceptor>()));
        services.AddSingleton<DatabaseInitializer>();
        services.AddSingleton<IWorkspaceStore, WorkspaceStore>();
        services.AddSingleton<ISessionStore, SessionStore>();
        services.AddSingleton<IUsageStore, UsageStore>();
        services.AddSingleton<ISettingsStore, SettingsStore>();
        services.AddSingleton<IChatLedgerStore, ChatLedgerStore>();
        services.AddSingleton<IDayRecordStore, DayRecordStore>();
        services.AddSingleton<IDayReportStore, DayReportStore>();
        services.AddSingleton<IHostedChatStore, HostedChatStore>();
        services.AddSingleton<PersistenceWriterOptions>();
        services.AddSingleton<PersistenceWriter>();
        services.AddHostedService(sp => sp.GetRequiredService<PersistenceWriter>());
        return services;
    }
}
