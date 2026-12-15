namespace DRN.Framework.Utils.Auth;

public class ScopedUserSummary : IScopedUserSummary
{
    [Sensitive]
    public IReadOnlyDictionary<string, ClaimGroupSummary> ClaimsByType { get; init; } = new Dictionary<string, ClaimGroupSummary>();
    [Sensitive(false, Justification = "Authentication outcome flag.")]
    public bool Authenticated { get; init; }
    public string? Id { get; init; }
    [Personal]
    public string? Name { get; init; }
    [Personal]
    public string? Email { get; init; }
}

public interface IScopedUserSummary
{
    [Sensitive]
    IReadOnlyDictionary<string, ClaimGroupSummary> ClaimsByType { get; }
    [Sensitive(false, Justification = "Authentication outcome flag.")]
    bool Authenticated { get; }
    string? Id { get; }
    [Personal]
    string? Name { get; }
    [Personal]
    string? Email { get; }
}
