using SimpleSpamKiller.Core.Config;
using SimpleSpamKiller.Core.Mailbox;

namespace SimpleSpamKiller.Core.Rules;

/// <summary>Co robi dopasowana reguła.</summary>
public enum RuleAction
{
    /// <summary>Przenosi wiadomość z Odebranych do folderu spamu.</summary>
    MoveToSpam,

    /// <summary>Oznacza nieprzeczytane stare wiadomości jako przeczytane (przeszukanie po stronie serwera).</summary>
    MarkRead,
}

/// <summary>
/// Definicja reguły – wbudowana w program. Panel (albo plik) tworzy z niej instancje z wartościami parametrów
/// (ARCHITEKTURA.md, „Reguły”). Identyfikator definicji jest stały: zmiana go unieważnia instancje.
/// </summary>
public abstract class RuleDefinition
{
    public abstract string Id { get; }

    /// <summary>Krótka nazwa po polsku, z miejscami na parametry, np. „Temat kończy się na [tekst]”.</summary>
    public abstract string Name { get; }

    /// <summary>Opis dla panelu: jak reguła porównuje.</summary>
    public abstract string Description { get; }

    public abstract RuleAction Action { get; }

    public abstract IReadOnlyList<RuleParameter> Parameters { get; }

    /// <summary>Sprawdza parametry instancji i buduje gotową regułę; błędne parametry – <see cref="RuleConfigException"/>.</summary>
    public CompiledRule Compile(RuleInstanceConfig instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        return CompileCore(instance, RuleParameterValues.Read(this, instance));
    }

    protected abstract CompiledRule CompileCore(RuleInstanceConfig instance, RuleParameterValues values);
}

/// <summary>Instancja reguły gotowa do użycia.</summary>
public abstract class CompiledRule(RuleInstanceConfig instance, RuleDefinition definition)
{
    public RuleInstanceConfig Instance { get; } = instance;

    public RuleDefinition Definition { get; } = definition;

    public string Id => Instance.Id;

    public string Name => Instance.Name;

    public RuleMode Mode => Instance.Mode;
}

/// <summary>Reguła sprawdzana na każdej wiadomości (akcja: przeniesienie do spamu).</summary>
public sealed class MessageRule(
    RuleInstanceConfig instance,
    RuleDefinition definition,
    Func<IMessageView, CancellationToken, ValueTask<bool>> matches) : CompiledRule(instance, definition)
{
    public ValueTask<bool> MatchesAsync(IMessageView message, CancellationToken cancellationToken) =>
        matches(message, cancellationToken);
}

/// <summary>Reguła „oznacz jako przeczytane nieprzeczytane starsze niż N dni”.</summary>
public sealed class MarkOldReadRule(RuleInstanceConfig instance, RuleDefinition definition, int days)
    : CompiledRule(instance, definition)
{
    public int Days { get; } = days;
}

/// <summary>Błędne parametry instancji reguły – komunikat po polsku.</summary>
public sealed class RuleConfigException(string message) : Exception(message);
