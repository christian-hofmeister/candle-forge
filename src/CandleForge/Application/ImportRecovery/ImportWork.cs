namespace CandleForge.Application;

public enum ImportWorkState { Pending, Running, Failed, Cancelled, Completed }

public sealed record ImportWork(
    Guid RunId, 
    ImportRequest Market, 
    ImportSource Source,
    ImportWorkState State, 
    long NextSourceRow, 
    long Revision, 
    DateTimeOffset UpdatedAt, 
    string? ErrorCode,
    DateTimeOffset? LastPageEnd = null, 
    long CandleCount = 0, 
    long MissingIntervals = 0, 
    long PageCount = 0)
{
    public DateTimeOffset NextPageStart => LastPageEnd ?? Market.Start;

    public void ValidateTransition(ImportWorkState target, string? errorCode)
    {
        var allowed = target switch
        {
            ImportWorkState.Running => State is ImportWorkState.Pending or ImportWorkState.Running or ImportWorkState.Failed or ImportWorkState.Cancelled,
            ImportWorkState.Failed or ImportWorkState.Cancelled => State == ImportWorkState.Running,
            _ => false
        };
        if (!allowed)
            throw new InvalidOperationException("Invalid import work transition. Completion requires an atomic final page commit.");
        if (target == ImportWorkState.Failed)
        {
            if (string.IsNullOrWhiteSpace(errorCode) || errorCode.Length > 128 ||
                errorCode.Any(character => !(char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-')))
                throw new ArgumentException("Use a short error code, not an exception message.", nameof(errorCode));
        }
        else if (errorCode is not null)
            throw new ArgumentException("Only failed work accepts an error code.", nameof(errorCode));
    }
}
