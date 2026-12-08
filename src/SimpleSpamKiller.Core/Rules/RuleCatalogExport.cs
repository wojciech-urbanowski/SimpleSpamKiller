using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace SimpleSpamKiller.Core.Rules;

/// <summary>
/// Katalog definicji w postaci dla chmury (tabela <c>spamkiller.rule_definitions</c>) – z niego strona buduje formularze.
/// Skrót zmienia się z każdą zmianą katalogu; agent wysyła katalog, gdy baza ma inny skrót.
/// </summary>
public static class RuleCatalogExport
{
    public static JsonArray ToJson(IReadOnlyList<RuleDefinition>? catalog = null)
    {
        var array = new JsonArray();
        foreach (var definition in catalog ?? RuleCatalog.Default)
        {
            var parameters = new JsonArray();
            foreach (var parameter in definition.Parameters)
            {
                parameters.Add(new JsonObject
                {
                    ["name"] = parameter.Name,
                    ["label"] = parameter.Label,
                    ["kind"] = KindName(parameter.Kind),
                });
            }

            array.Add(new JsonObject
            {
                ["id"] = definition.Id,
                ["name"] = definition.Name,
                ["description"] = definition.Description,
                ["action"] = definition.Action == RuleAction.MoveToSpam ? "move-to-spam" : "mark-read",
                ["parameters"] = parameters,
            });
        }

        return array;
    }

    public static string Hash(JsonArray catalog) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(catalog.ToJsonString())))[..16];

    /// <summary>Nazwa rodzaju parametru w chmurze i na stronie (stała – strona wybiera po niej pole formularza).</summary>
    public static string KindName(ParameterKind kind) => kind switch
    {
        ParameterKind.Text => "text",
        ParameterKind.TextList => "text-list",
        ParameterKind.AddressList => "address-list",
        ParameterKind.DomainList => "domain-list",
        ParameterKind.Address => "address",
        ParameterKind.Days => "days",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };
}
