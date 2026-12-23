using InternalWorkflow.Server;

if (args.Length == 0 || args[0] == "run")
{
    var data = Cli.Option(args, "--data") ?? ServerOptions.DefaultDataDir;
    try { await RunServerAsync(data); return 0; }
    catch (Exception e)
    {
        // A Windows service has no console, and the log may be the very thing that failed.
        var text = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} The server could not start.{Environment.NewLine}{e}{Environment.NewLine}";
        Console.Error.WriteLine(text);
        try { File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(data, "logs")).FullName, "startup-error.txt"), text); }
        catch (Exception inner) when (inner is IOException or UnauthorizedAccessException) { Environment.FailFast(text); } // reaches the Windows event log
        return 1;
    }
}
return await Cli.RunAsync(args);

static async Task RunServerAsync(string data)
{
    var options = ServerOptions.Load(data);
    var app = ServerApp.Create(options);
    // PostgreSQL may still be starting after a reboot.
    for (var attempt = 1; ; attempt++)
    {
        try { await ServerApp.MigrateAsync(app); break; }
        catch (Exception e) when (attempt < 30 && e.GetBaseException() is System.Net.Sockets.SocketException or Npgsql.PostgresException { SqlState: "57P03" } or Npgsql.NpgsqlException { InnerException: System.Net.Sockets.SocketException })
        { app.Logger.LogWarning("The database is not ready (attempt {Attempt})", attempt); await Task.Delay(2000); }
    }
    await app.RunAsync();
}
