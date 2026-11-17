using IoTPlatform.Adapters.PostgreSql;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);
var options = new PostgreSqlOptions(
    builder.Configuration.GetConnectionString("PlatformDatabase") ?? string.Empty,
    builder.Configuration.GetValue("Persistence:CommandTimeoutSeconds", 30)).Validate();
var migrator = new DatabaseMigrator(options);

if (args.Contains("--check", StringComparer.Ordinal))
{
    var report = await migrator.CheckAsync();
    if (report.Pending.Count > 0)
    {
        Console.Error.WriteLine($"存在待执行迁移：{string.Join(", ", report.Pending)}");
        return 2;
    }

    Console.WriteLine("数据库结构已是最新版本。");
    return 0;
}

var applied = await migrator.ApplyAsync();
Console.WriteLine(applied.Applied.Count == 0
    ? "数据库结构已是最新版本。"
    : $"已执行迁移：{string.Join(", ", applied.Applied)}");
return 0;
