using System.Globalization;
using Azure.Data.Tables;

namespace LocalStack.Functions.Frontend;

internal static class TableEntityMapper
{
    public static LinkSummary ToLinkSummary(TableEntity entity, int accessCount) => new(
        entity.RowKey,
        entity.GetString("Url"),
        entity.GetString("CreatedAt"),
        entity.GetString("QrStatus"),
        entity.GetString("QrObjectKey"),
        entity.GetString("QrGeneratedAt"),
        accessCount,
        ToRawItem(entity));

    public static AnalyticsEventSummary ToAnalyticsEventSummary(TableEntity entity) => new(
        entity.RowKey,
        entity.Timestamp!.Value.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
        entity.GetString("EventType"),
        entity.PartitionKey,
        entity.GetString("OriginalUrl"),
        entity.GetString("UserAgent"),
        entity.GetString("IpAddress"),
        ToRawItem(entity));

    private static Dictionary<string, object?> ToRawItem(TableEntity entity) => entity
        .OrderBy(property => property.Key, StringComparer.Ordinal)
        .ToDictionary(property => property.Key, property => (object?)property.Value, StringComparer.Ordinal);
}
