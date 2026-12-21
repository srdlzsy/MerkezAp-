using System.Text.Json.Nodes;

namespace FurpaMerkezApi.Infrastructure.OfflineSync;

internal static class PurchaseCreateRequestIdentity
{
    internal static bool MatchesLegacyRequest(string operationCode, string storedJson, string incomingJson)
    {
        if (operationCode is not ("mal-kabul-islemleri.firma-mal-kabulleri.create" or
            "siparis-islemleri.verilen-firma-siparisleri.create")) return false;

        if (JsonNode.Parse(storedJson) is not JsonObject stored ||
            JsonNode.Parse(incomingJson) is not JsonObject incoming ||
            stored["lines"] is not JsonArray storedLines || incoming["lines"] is not JsonArray incomingLines ||
            storedLines.Count != incomingLines.Count) return false;

        for (var index = 0; index < storedLines.Count; index++)
        {
            if (storedLines[index] is not JsonObject storedLine || incomingLines[index] is not JsonObject incomingLine)
                return false;

            var source = storedLine["purchaseFinancial"]?["source"]?.GetValue<string>();
            // Old records contain server-resolved prices, not the original client price.
            if (source is "purchase-requirement" or "issued-order" or "legacy-order-purchase-requirement")
            {
                storedLine.Remove("unitPrice");
                incomingLine.Remove("unitPrice");
            }
            storedLine.Remove("purchaseFinancial");
            incomingLine.Remove("purchaseFinancial");
        }

        foreach (var name in new[] { "clientRequestId", "requestedByUserId", "createdByUserId", "forceCreateNew" })
        {
            stored.Remove(name);
            incoming.Remove(name);
        }
        return JsonNode.DeepEquals(stored, incoming);
    }
}
