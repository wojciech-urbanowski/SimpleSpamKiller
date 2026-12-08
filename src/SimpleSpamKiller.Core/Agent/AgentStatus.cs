namespace SimpleSpamKiller.Core.Agent;

/// <summary>Stan jednego konta w tej chwili (do raportu i do chmury – panel, zakładka Stan).</summary>
public sealed record AccountStatus(
    string Address,
    string Mode,
    DateTimeOffset? LastCheck,
    DateTimeOffset? LastSuccess,
    string? LastError,
    DateTimeOffset? FailingSince,
    int ConsecutiveFailures)
{
    public bool IsHealthy => LastError is null;
}

/// <summary>Bieżący stan kont, aktualizowany przez pętle kont (wątkowo bezpieczny).</summary>
public sealed class AgentStatus
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, AccountStatus> _accounts = new(StringComparer.OrdinalIgnoreCase);
    private string? _reportProblem;

    public AgentStatus(DateTimeOffset startedAt) => StartedAt = startedAt;

    public DateTimeOffset StartedAt { get; }

    /// <summary>Dlaczego raport nie wychodzi (brak nadawcy, odrzucone logowanie do Gmaila…); null – raport w porządku.</summary>
    public string? ReportProblem
    {
        get
        {
            lock (_lock)
                return _reportProblem;
        }

        set
        {
            lock (_lock)
                _reportProblem = value;
        }
    }

    public IReadOnlyList<AccountStatus> Accounts
    {
        get
        {
            lock (_lock)
                return _accounts.Values.OrderBy(a => a.Address, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    public AccountStatus? Get(string address)
    {
        lock (_lock)
            return _accounts.GetValueOrDefault(address);
    }

    public void SetMode(string address, string mode) =>
        Update(address, s => s with { Mode = mode });

    public void ReportSuccess(string address, DateTimeOffset at) =>
        Update(address, s => s with { LastCheck = at, LastSuccess = at, LastError = null, FailingSince = null, ConsecutiveFailures = 0 });

    public void ReportFailure(string address, DateTimeOffset at, string error) =>
        Update(address, s => s with
        {
            LastCheck = at,
            LastError = error,
            FailingSince = s.FailingSince ?? at,
            ConsecutiveFailures = s.ConsecutiveFailures + 1,
        });

    /// <summary>Usuwa konta, których nie ma już w konfiguracji.</summary>
    public void Retain(IEnumerable<string> addresses)
    {
        var keep = new HashSet<string>(addresses, StringComparer.OrdinalIgnoreCase);
        lock (_lock)
        {
            foreach (var address in _accounts.Keys.Where(a => !keep.Contains(a)).ToList())
                _accounts.Remove(address);
        }
    }

    private void Update(string address, Func<AccountStatus, AccountStatus> change)
    {
        lock (_lock)
        {
            var current = _accounts.GetValueOrDefault(address) ?? new AccountStatus(address, string.Empty, null, null, null, null, 0);
            _accounts[address] = change(current);
        }
    }
}
