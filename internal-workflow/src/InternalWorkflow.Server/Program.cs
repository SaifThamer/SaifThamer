using InternalWorkflow.Server;

if (args.Length == 0 || args[0] == "run")
{
    var options = ServerOptions.Load(Cli.Option(args, "--data") ?? ServerOptions.DefaultDataDir);
    var app = ServerApp.Create(options);
    // PostgreSQL may still be starting after a reboot.
    for (var attempt = 1; ; attempt++)
    {
        try { await ServerApp.MigrateAsync(app); break; }
        catch (Exception e) when (attempt < 30 && e.GetBaseException() is System.Net.Sockets.SocketException or Npgsql.PostgresException { SqlState: "57P03" } or Npgsql.NpgsqlException { InnerException: System.Net.Sockets.SocketException })
        { app.Logger.LogWarning("The database is not ready (attempt {Attempt})", attempt); await Task.Delay(2000); }
    }
    await app.RunAsync();
    return 0;
}
return await Cli.RunAsync(args);
