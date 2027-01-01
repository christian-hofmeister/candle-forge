using System.Globalization;
using CandleForge.Application.Contracts;
using CandleForge.Application.Exceptions;
using static CandleForge.CliTimestamp;

namespace CandleForge;

/// <summary>
/// Represents a command for managing market data series.
/// </summary>
internal sealed record SeriesCommand
{
    public const string Help = """
        CandleForge series add SYMBOL --start UTC --adopt-existing
        CandleForge series add SYMBOL --start UTC --listed-at UTC --documented-until UTC --evidence TEXT
        CandleForge series list [--json]
        CandleForge series show SYMBOL
        CandleForge series configure SYMBOL [--sync true|false] [--verify true|false] [--repair true|false] [--status true|false]
        CandleForge series onboard SYMBOL --archive-until UTC --sync-start UTC
        CandleForge series enable SYMBOL [--accept-unresolved --note TEXT]
        CandleForge series disable SYMBOL
        Series commands with a symbol accept --provider binance-spot and --interval 60 (defaults).
        """;

    public required string Action { get; init; }
    public MarketSeriesIdentity? Identity { get; init; }
    public DateTimeOffset Start { get; init; }
    public MarketSeriesCoverageEvidence? Evidence { get; init; }
    public bool Json { get; init; }
    public bool? Sync { get; init; }
    public bool? Verify { get; init; }
    public bool? Repair { get; init; }
    public bool? Status { get; init; }
    public DateTimeOffset ArchiveUntil { get; init; }
    public DateTimeOffset SyncStart { get; init; }
    public bool AcceptUnresolved { get; init; }
    public string? Note { get; init; }

    public static SeriesCommand Parse(string[] args)
    {
        try
        {
            return ParseCore(args);
        }
        catch (ArgumentException exception)
        {
            // Parsing only handles user input and controlled validation diagnostics.
            throw new MarketSeriesOperationException(exception.Message);
        }
    }

    private static SeriesCommand ParseCore(string[] args)
    {
        if (args.Length < 2) throw new ArgumentException("Specify a series action. Use series --help for usage.");
        var action = args[1];
        var list = action == "list";
        if (!list && (args.Length < 3 || args[2].StartsWith("--", StringComparison.Ordinal)))
            throw new ArgumentException("Specify a market series symbol.");
        var options = ParseOptions(args.AsSpan(list ? 2 : 3));
        var allowed = action switch
        {
            "list" => new[] { "--json" },
            "add" => ["--start", "--listed-at", "--documented-until", "--evidence", "--adopt-existing"],
            "show" or "disable" => [],
            "configure" => ["--sync", "--verify", "--repair", "--status"],
            "onboard" => ["--archive-until", "--sync-start"],
            "enable" => ["--accept-unresolved", "--note"],
            _ => throw new ArgumentException("Unknown series action. Use series --help for usage.")
        };
        if (!list) allowed = [.. allowed, "--provider", "--interval"];
        if (options.Keys.Any(key => !allowed.Contains(key, StringComparer.Ordinal)))
            throw new ArgumentException("An option is not supported by this series action. Use series --help for usage.");
        if (list) return new() { Action = action, Json = options.ContainsKey("--json") };

        var provider = options.GetValueOrDefault("--provider") ?? MarketProviders.BinanceSpot;
        if (!int.TryParse(options.GetValueOrDefault("--interval") ?? "60", NumberStyles.None, CultureInfo.InvariantCulture, out var interval))
            throw new ArgumentException("Interval must be a positive number of seconds.");
        var identity = new MarketSeriesIdentity(args[2], provider, interval);
        var command = new SeriesCommand { Action = action, Identity = identity };
        return action switch
        {
            "add" => ParseAdd(command, options, identity),
            "configure" => command with
            {
                Sync = OptionalBoolean(options, "--sync"), Verify = OptionalBoolean(options, "--verify"),
                Repair = OptionalBoolean(options, "--repair"), Status = OptionalBoolean(options, "--status")
            },
            "onboard" => ParseOnboard(command, options, identity),
            "enable" => command with { AcceptUnresolved = options.ContainsKey("--accept-unresolved"), Note = options.GetValueOrDefault("--note") },
            _ => command
        };
    }

    private static SeriesCommand ParseAdd(SeriesCommand command, Dictionary<string, string?> options, MarketSeriesIdentity identity)
    {
        var start = ParseUtc(Required(options, "--start"));
        identity.ValidateBaseline(start);
        if (options.ContainsKey("--adopt-existing"))
        {
            if (options.ContainsKey("--listed-at") || options.ContainsKey("--documented-until") || options.ContainsKey("--evidence"))
                throw new ArgumentException("Adoption preserves existing coverage. Do not supply replacement evidence with --adopt-existing.");
            return command with { Start = start };
        }
        var evidence = new MarketSeriesCoverageEvidence(ParseUtc(Required(options, "--listed-at")),
            ParseUtc(Required(options, "--documented-until")), Required(options, "--evidence"));
        evidence.Validate(start);
        return command with { Start = start, Evidence = evidence };
    }

    private static SeriesCommand ParseOnboard(SeriesCommand command, Dictionary<string, string?> options, MarketSeriesIdentity identity)
    {
        var until = ParseUtc(Required(options, "--archive-until"));
        var start = ParseUtc(Required(options, "--sync-start"));
        identity.ValidateBaseline(until);
        identity.ValidateBaseline(start);
        return command with { ArchiveUntil = until, SyncStart = start };
    }

    private static Dictionary<string, string?> ParseOptions(ReadOnlySpan<string> args)
    {
        var result = new Dictionary<string, string?>(StringComparer.Ordinal);
        for (var index = 0; index < args.Length; index++)
        {
            var key = args[index];
            if (!key.StartsWith("--", StringComparison.Ordinal) || result.ContainsKey(key))
                throw new ArgumentException("Expected a unique named option. Use series --help for usage.");
            if (key is "--adopt-existing" or "--json" or "--accept-unresolved")
            {
                result.Add(key, null);
                continue;
            }
            if (index + 1 == args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException("A named option requires a value. Use series --help for usage.");
            result.Add(key, args[++index]);
        }
        return result;
    }

    private static string Required(Dictionary<string, string?> options, string key) =>
        options.GetValueOrDefault(key) is { } value && !string.IsNullOrWhiteSpace(value)
            ? value : throw new ArgumentException($"Specify {key}.");

    private static bool? OptionalBoolean(Dictionary<string, string?> options, string key) =>
        !options.ContainsKey(key) ? null : bool.TryParse(options[key], out var value)
            ? value : throw new ArgumentException($"{key} requires true or false.");
}
