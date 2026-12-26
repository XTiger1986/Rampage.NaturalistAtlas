using Rampage.NaturalistAtlas.Model.Dto.External;
using Rampage.NaturalistAtlas.Model.Enums;
using System.Globalization;

namespace Rampage.NaturalistAtlas.Collection
{
    internal static class SourceReview
    {
        // A 200 with missing fields, duplicate IDs or incomplete pagination is
        // not evidence of a deletion. Validate the entire set before writing.
        internal static Dictionary<string, InatObservationDto> IndexResponse(
            InatObservationsResponse? response, IReadOnlyCollection<string> requested)
        {
            if (response?.Results == null || response.TotalResults != response.Results.Count)
            {
                throw new InvalidDataException("iNat 对账响应缺字段或被截断，已停止缺席判定");
            }
            var expected = requested.ToHashSet(StringComparer.Ordinal);
            var present = new Dictionary<string, InatObservationDto>(StringComparer.Ordinal);
            foreach (var row in response.Results)
            {
                var key = row?.Id?.ToString(CultureInfo.InvariantCulture);
                if (row == null || key == null || !expected.Contains(key) || !present.TryAdd(key, row))
                {
                    throw new InvalidDataException("iNat 对账返回了无效或重复的 ID");
                }
            }
            return present;
        }

        internal static async Task<List<string>> ConfirmMissingAsync(
            IReadOnlyCollection<string> batch, Func<List<string>, Task<InatObservationsResponse?>> fetch,
            Action<InatObservationDto> reconcile)
        {
            var found = IndexResponse(await fetch(batch.ToList()), batch);
            var missing = new List<string>();
            foreach (var item in found.Values)
            {
                reconcile(item);
            }
            foreach (string id in batch.Where(id => !found.ContainsKey(id)))
            {
                var single = new List<string> { id };
                var confirmation = IndexResponse(await fetch(single), single);
                if (confirmation.TryGetValue(id, out var item))
                {
                    reconcile(item);
                }
                else
                {
                    missing.Add(id);
                }
            }
            if (missing.Count >= 5 && missing.Count * 2 >= batch.Count)
            {
                throw new InvalidDataException($"iNat 逐条复核仍有 {missing.Count}/{batch.Count} 条缺席，疑似源站异常，保留该批现状待核查");
            }
            return missing;
        }

        internal static bool IsGbifDeleted(long key, GbifOccurrenceDto? result)
        {
            // SourceApiClient returns null only for an explicitly allowed HTTP 404.
            if (result == null)
            {
                return true;
            }
            if (result.Key != key)
            {
                throw new InvalidDataException("GBIF 对账响应缺少或返回了错误的 key");
            }
            return false;
        }

        internal static bool IsPrivate(InatObservationDto row)
        {
            return InatMapper.MergeGeoprivacy(row.Geoprivacy, row.TaxonGeoprivacy) == GeoPrivacy.Private;
        }
    }
}
