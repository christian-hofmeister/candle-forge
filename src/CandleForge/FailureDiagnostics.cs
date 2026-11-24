using System.Net.Sockets;
using Npgsql;

namespace CandleForge;

public static class FailureDiagnostics
{
    public static string Describe(Exception exception)
    {
        var details = new List<string>();
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            // Emit only types and machine-readable codes, never provider messages or connection details.
            details.Add(current switch
            {
                PostgresException postgres => $"PostgresException (SQLSTATE {postgres.SqlState})",
                SocketException socket => $"SocketException ({socket.SocketErrorCode})",
                _ => current.GetType().Name
            });
        }
        return "Failure chain: " + string.Join(" -> ", details);
    }
}
