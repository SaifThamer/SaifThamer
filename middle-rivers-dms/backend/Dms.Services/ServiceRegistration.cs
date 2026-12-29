using Dms.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Dms.Services;

public static class ServiceRegistration
{
    public static IServiceCollection AddDms(this IServiceCollection s, string connectionString, DmsOptions options)
    {
        s.AddSingleton(options);
        s.AddSingleton(new ConnectionInfo(connectionString));
        // الاستعلامات قصيرة ومتكررة؛ الترجمة الفورية (JIT) في PostgreSQL تضيف إلى كل منها مئات الأجزاء من الألف من الثانية بلا فائدة
        var pooled = new Npgsql.NpgsqlConnectionStringBuilder(connectionString);
        if (string.IsNullOrEmpty(pooled.Options)) pooled.Options = "-c jit=off";
        if (!pooled.ContainsKey("Maximum Pool Size")) pooled.MaxPoolSize = 60; // PostgreSQL يقبل 100 اتصال افتراضياً، ويبقى متسع للنسخ الاحتياطي والصيانة
        s.AddDbContext<DmsDb>(o => o.UseNpgsql(pooled.ConnectionString, n => n.UseQuerySplittingBehavior(Microsoft.EntityFrameworkCore.QuerySplittingBehavior.SingleQuery)));
        s.AddMemoryCache().AddSingleton<TotalsCache>().AddSingleton<SettingsStore>().AddSingleton<SessionCache>().AddSingleton<CallRegistry>().AddSingleton<BackupService>().AddSingleton<Maintenance>().AddSingleton<JobStatus>();
        s.AddScoped<RequestContext>().AddScoped<Work>().AddScoped<Audit>().AddScoped<Notifier>().AddScoped<Access>().AddScoped<HistoryWriter>().AddScoped<AuthService>().AddScoped<FileService>().AddScoped<GisService>()
            .AddScoped<TransactionService>().AddScoped<ReferralService>().AddScoped<BookQueries>().AddScoped<NotificationService>().AddScoped<ChatService>().AddScoped<CallLogService>().AddScoped<ReportService>()
            .AddScoped<ReportExport>().AddScoped<AdminService>().AddScoped<HealthService>().AddScoped<Seeder>();
        return s;
    }
}
