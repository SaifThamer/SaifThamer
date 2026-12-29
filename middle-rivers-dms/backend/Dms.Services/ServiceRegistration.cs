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
        s.AddDbContext<DmsDb>(o => o.UseNpgsql(connectionString, n => n.UseQuerySplittingBehavior(Microsoft.EntityFrameworkCore.QuerySplittingBehavior.SingleQuery)));
        s.AddSingleton<SettingsStore>().AddSingleton<SessionCache>().AddSingleton<CallRegistry>().AddSingleton<BackupService>().AddSingleton<Maintenance>().AddSingleton<JobStatus>();
        s.AddScoped<RequestContext>().AddScoped<Work>().AddScoped<Audit>().AddScoped<Notifier>().AddScoped<Access>().AddScoped<HistoryWriter>().AddScoped<AuthService>().AddScoped<FileService>().AddScoped<GisService>()
            .AddScoped<TransactionService>().AddScoped<ReferralService>().AddScoped<BookQueries>().AddScoped<NotificationService>().AddScoped<ChatService>().AddScoped<CallLogService>().AddScoped<ReportService>()
            .AddScoped<ReportExport>().AddScoped<AdminService>().AddScoped<HealthService>().AddScoped<Seeder>();
        return s;
    }
}
