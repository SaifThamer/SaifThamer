using System.Security.Cryptography;
using InternalWorkflow.Domain;
using InternalWorkflow.Infrastructure;
using InternalWorkflow.Shared;
using InternalWorkflow.Application;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;

namespace InternalWorkflow.Server;

/// <summary>Command-line administration, used by the installer and for recovery. Secrets come from environment variables, never from arguments.</summary>
public static class Cli
{
    const string Help = """
        InternalWorkflow.Server <command> [--data <folder>]
          run                                   start the server (default)
          setup --pg-bin <dir> [--files <dir>] [--backups <dir>] [--port n] [--host <name>] [--name <server name>]
                IW_PG_ADMIN       connection string of a PostgreSQL superuser
                IW_ADMIN_USER     first administrator (default: admin)
                IW_ADMIN_PASSWORD password of the first administrator
          reset-admin                           set IW_ADMIN_PASSWORD for IW_ADMIN_USER, unlock it and make it an administrator
          backup                                take a backup now
          verify-backup [--set <folder>]        restore into a scratch database and check every file (default: newest set)
          restore --set <folder> --yes          replace the live data; stop the service first
                --with-identity                 also take over the server identity, so staff computers trust a replacement server
          publish-update --file <setup.exe> --version x.y.z --key <update-private.pem>
        """;

    public static string? Option(string[] args, string name) { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }

    public static async Task<int> RunAsync(string[] args)
    {
        var data = Path.GetFullPath(Option(args, "--data") ?? ServerOptions.DefaultDataDir);
        try
        {
            switch (args[0])
            {
                case "setup": await SetupAsync(args, data); return 0;
                case "reset-admin": await using (var db = Open(ServerOptions.Load(data))) await SaveAdminAsync(db); Console.WriteLine("OK"); return 0;
                case "backup":
                {
                    var o = ServerOptions.Load(data);
                    await using var db = Open(o);
                    var path = await SettingAsync(db, SettingsService.BackupPath) is { Length: > 0 } p ? p : o.BackupDir;
                    var keep = int.Parse(await SettingAsync(db, SettingsService.BackupKeep) ?? "14");
                    Console.WriteLine((await Engine(o).RunAsync(path, keep, ServerApp.Version, default)).Path); return 0;
                }
                case "verify-backup": { var o = ServerOptions.Load(data); Console.WriteLine("OK: " + await Engine(o).VerifyAsync(await SetAsync(args, o), default)); return 0; }
                case "restore":
                {
                    var o = ServerOptions.Load(data);
                    if (Option(args, "--set") is not { } set || !args.Contains("--yes")) { Console.Error.WriteLine("Give --set <folder> and --yes."); return 2; }
                    Console.WriteLine($"Restored. The previous database is kept as '{await Engine(o).RestoreAsync(set, default)}'.");
                    await using var db = Open(o); await DatabaseSetup.MigrateAsync(db);
                    if (args.Contains("--with-identity")) { TakeOverIdentity(o, Path.Combine(set, "config")); Console.WriteLine("The certificate and identity of the backed-up server are now in use."); }
                    // Sessions in the backup may belong to people who have left since.
                    await db.Sessions.Where(s => s.RevokedAt == null).ExecuteUpdateAsync(x => x.SetProperty(s => s.RevokedAt, DateTime.UtcNow));
                    return 0;
                }
                case "publish-update":
                {
                    if (Option(args, "--file") is not { } file || Option(args, "--version") is not { } version || Option(args, "--key") is not { } key) { Console.Error.WriteLine(Help); return 2; }
                    Console.WriteLine($"Published {Updates.Publish(ServerOptions.Load(data), file, version, File.ReadAllText(key)).FileName}"); return 0;
                }
                default: Console.WriteLine(Help); return args[0] is "help" or "--help" ? 0 : 2;
            }
        }
        catch (Exception e) { Console.Error.WriteLine($"ERROR: {e.GetBaseException().Message}"); return 1; }
    }

    /// <summary>Copies the certificate and server id only. Database password, ports and folders stay those of this installation.</summary>
    static void TakeOverIdentity(ServerOptions o, string config)
    {
        var old = ServerOptions.Load(config);
        var trust = TrustInfo.FromFile(Path.Combine(config, TrustInfo.FileName)) ?? throw new FileNotFoundException($"{TrustInfo.FileName} is missing from the backup.");
        var certificate = File.ReadAllBytes(Path.Combine(config, Path.GetFileName(o.CertificatePath)));
        PrivateFile.Write(o.CertificatePath, certificate);
        File.WriteAllText(o.TrustPath, (trust with { Host = TrustInfo.FromFile(o.TrustPath)?.Host ?? Environment.MachineName, Port = o.HttpsPort }).ToJson());
        o.ServerId = old.ServerId;
        o.Save();
    }

    static BackupEngine Engine(ServerOptions o) => new(ServerApp.BackupOptions(o), NullLogger<BackupEngine>.Instance);
    static AppDbContext Open(ServerOptions o) => new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(o.ConnectionString).Options);
    static async Task<string?> SettingAsync(AppDbContext db, string key) => (await db.SystemSettings.FindAsync(key))?.Value;
    static async Task<string> SetAsync(string[] args, ServerOptions o)
    {
        if (Option(args, "--set") is { } s) return s;
        await using var db = Open(o);
        return BackupEngine.Sets(await SettingAsync(db, SettingsService.BackupPath) is { Length: > 0 } p ? p : o.BackupDir).LastOrDefault() ?? throw new InvalidOperationException("There is no backup yet.");
    }

    /// <summary>Safe to run again: with an existing server.json it only applies pending database migrations.</summary>
    public static async Task SetupAsync(string[] args, string data)
    {
        Directory.CreateDirectory(data);
        if (File.Exists(Path.Combine(data, ServerOptions.FileName)))
        {
            await using var existing = Open(ServerOptions.Load(data));
            await DatabaseSetup.MigrateAsync(existing);
            Console.WriteLine("Existing installation upgraded.");
            return;
        }
        var admin = Environment.GetEnvironmentVariable("IW_PG_ADMIN") ?? throw new InvalidOperationException("Set IW_PG_ADMIN.");
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("IW_ADMIN_PASSWORD"))) throw new InvalidOperationException("Set IW_ADMIN_PASSWORD.");
        var pgBin = Option(args, "--pg-bin") ?? throw new InvalidOperationException("Give --pg-bin.");
        var database = Option(args, "--database") ?? "internal_workflow";
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        await using (var c = new NpgsqlConnection(admin))
        {
            await c.OpenAsync();
            async Task<bool> Exists(string sql) { await using var cmd = new NpgsqlCommand(sql, c); return await cmd.ExecuteScalarAsync() is not null; }
            async Task Run(string sql) { await using var cmd = new NpgsqlCommand(sql, c); await cmd.ExecuteNonQueryAsync(); }
            if (!database.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '_')) throw new InvalidOperationException("Invalid database name.");
            // CREATEDB lets the application prove its backups in a scratch database. It is not a superuser.
            await Run(await Exists($"SELECT 1 FROM pg_roles WHERE rolname='{database}'") ? $"ALTER ROLE \"{database}\" LOGIN CREATEDB PASSWORD '{password}'" : $"CREATE ROLE \"{database}\" LOGIN CREATEDB PASSWORD '{password}'");
            if (await Exists($"SELECT 1 FROM pg_database WHERE datname='{database}'")) throw new InvalidOperationException($"Database '{database}' already exists but server.json is missing. Restore server.json from a backup, or rename the database.");
            await Run($"CREATE DATABASE \"{database}\" OWNER \"{database}\" TEMPLATE template0 ENCODING 'UTF8'");
        }
        var a = new NpgsqlConnectionStringBuilder(admin);
        var o = new ServerOptions
        {
            ServerId = Guid.NewGuid().ToString("N"), DataDir = data, PgBin = pgBin, FilesDir = Path.GetFullPath(Option(args, "--files") ?? Path.Combine(data, "files")),
            BackupDir = Path.GetFullPath(Option(args, "--backups") ?? Path.Combine(data, "backups")), HttpsPort = int.Parse(Option(args, "--port") ?? Discovery.DefaultHttpsPort.ToString()),
            ConnectionString = new NpgsqlConnectionStringBuilder { Host = a.Host, Port = a.Port, Database = database, Username = database, Password = password, MaxPoolSize = 60 }.ConnectionString
        };
        await using (var db = Open(o))
        {
            await DatabaseSetup.MigrateAsync(db);
            await SaveAdminAsync(db);
            if (Option(args, "--name") is { } name) { db.SystemSettings.Add(new SystemSetting { Key = SettingsService.ServerName, Value = name }); await db.SaveChangesAsync(); }
        }
        var host = Option(args, "--host") ?? Environment.MachineName;
        PrivateFile.Write(o.CertificatePath, ServerOptions.CreateCertificate([host, Environment.MachineName, "localhost"]));
        var (privatePem, publicPem) = UpdateSignature.CreateKeys();
        PrivateFile.Write(Path.Combine(data, "update-private.pem"), System.Text.Encoding.ASCII.GetBytes(privatePem));
        using var cert = o.LoadCertificate();
        File.WriteAllText(o.TrustPath, new TrustInfo(o.ServerId, Option(args, "--name") ?? "Internal Workflow Server", TrustInfo.FingerprintOf(cert), publicPem, host, o.HttpsPort).ToJson());
        o.Save(); // last: its presence marks a finished setup
        Console.WriteLine($"Setup finished. Fingerprint: {TrustInfo.FingerprintOf(cert)}");
    }

    static async Task SaveAdminAsync(AppDbContext db)
    {
        var name = Environment.GetEnvironmentVariable("IW_ADMIN_USER") is { Length: > 0 } n ? n : "admin";
        var password = Environment.GetEnvironmentVariable("IW_ADMIN_PASSWORD") ?? "";
        if (password.Length < 10 || !password.Any(char.IsLetter) || !password.Any(char.IsDigit)) throw new InvalidOperationException("IW_ADMIN_PASSWORD needs at least 10 characters with letters and digits.");
        var normalized = AuthService.NormalizeName(name);
        var user = await db.Users.Include(u => u.Roles).FirstOrDefaultAsync(u => u.NormalizedUserName == normalized);
        if (user is null) db.Users.Add(user = new User { UserName = name, NormalizedUserName = normalized, FullName = "مدير النظام", CreatedAt = DateTime.UtcNow });
        user.PasswordHash = new PasswordHasher<User>(Options.Create(new PasswordHasherOptions { IterationCount = 210_000 })).HashPassword(user, password);
        (user.IsActive, user.LockedUntil, user.FailedLogins, user.MustChangePassword) = (true, null, 0, false);
        var role = await db.Roles.FirstAsync(r => r.IsSystem);
        if (user.Roles.All(r => r.RoleId != role.Id)) user.Roles.Add(new UserRole { UserId = user.Id, RoleId = role.Id });
        db.AuditLogs.Add(new AuditLog { At = DateTime.UtcNow, UserName = "setup", Action = "user.password.reset", Machine = Environment.MachineName, Details = name });
        await db.SaveChangesAsync();
    }
}
