using System.Net.Sockets;
using Npgsql;
using CandleForge.Infrastructure.Adapters.Binance;

namespace CandleForge;

public static class FailureDiagnostics
{
    public static string Describe(Exception exception)
    {
        var details = new List<string>();
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            // Emit types, machine-readable codes and explicitly sanitized archive diagnostics.
            details.Add(current switch
            {
                PostgresException postgres => $"PostgresException (SQLSTATE {postgres.SqlState})",
                SocketException socket => $"SocketException ({socket.SocketErrorCode})",
                InvalidDataException when ArchiveRecordDiagnostic.From(current) is { } archive =>
                    $"InvalidDataException (archive {archive.Source}, entry {archive.Entry}, data record {archive.Offset} (zero-based): {archive.Reason})",
                _ => current.GetType().Name
            });
        }
        return "Failure chain: " + string.Join(" -> ", details);
    }
}
