using Rampage.NaturalistAtlas.Model.Dto.External;
using Rampage.NaturalistAtlas.Model.Po;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Rampage.NaturalistAtlas.Collection
{
    /// <summary>仅暂存一座城市。各类群逐轮轮转取页，齐备后再按类群轮流取一条直至城市上限。</summary>
    internal sealed class WantedCityScan
    {
        internal sealed class Group
        {
            public int AncestorId { get; set; }
            public int NextPage { get; set; } = 1;
            public int Fetched { get; set; }
            public long? Total { get; set; }
            public long? LastPageFirstId { get; set; }
            public long? LastPageLastId { get; set; }
            public bool Exhausted { get; set; }
            public List<CityWantedTaxon> Rows { get; set; } = new();
        }

        public int CityId { get; set; }
        public int PlaceId { get; set; }
        public int Capacity { get; set; }
        public List<Group> Groups { get; set; } = new();

        private HashSet<string>? _seen;

        internal static WantedCityScan Open(JsonObject progress, int cityId, int placeId, int capacity)
        {
            WantedCityScan? saved = progress["WantedDraft"]?.Deserialize<WantedCityScan>();
            int[] ancestors = InatMapper.ICONIC_SOURCE_TAXON_IDS;
            if (saved != null && saved.CityId == cityId && saved.PlaceId == placeId && saved.Capacity == capacity
                && saved.Groups.Select(g => g.AncestorId).SequenceEqual(ancestors))
            {
                return saved;
            }
            return new WantedCityScan
            {
                CityId = cityId,
                PlaceId = placeId,
                Capacity = capacity,
                Groups = ancestors.Select(id => new Group { AncestorId = id }).ToList()
            };
        }

        internal Group? Next()
        {
            // 前几个类群占满名额时，尚未取过的类群仍有一次参与分配的机会。
            if (Groups.All(g => g.NextPage > 1) && Groups.Sum(g => g.Rows.Count) >= Capacity)
            {
                return null;
            }
            return Groups.Where(g => !g.Exhausted).MinBy(g => g.NextPage);
        }

        internal void Append(Group group, InatWantedResponse? response)
        {
            if (response?.Results == null || response.Results.Count > InatApiClient.WANTED_PAGE_SIZE)
            {
                throw new InvalidDataException($"城市 {CityId} 类群 {group.AncestorId} 缺少有效结果集，保留原快照");
            }
            int fetched = group.Fetched + response.Results.Count;
            long? total = response.TotalResults ?? group.Total;
            if (fetched > total || (response.Results.Count == 0 && (total == null || fetched < total)))
            {
                throw new InvalidDataException($"城市 {CityId} 类群 {group.AncestorId} 分页数量不符，保留原快照");
            }
            List<CityWantedTaxon> page = response.Results.Select(dto =>
                (dto == null ? null : AtlasCollectionService.MapWanted(dto, CityId))
                ?? throw new InvalidDataException($"城市 {CityId} 类群 {group.AncestorId} 分类条目无效，保留原快照")).ToList();

            _seen ??= Groups.SelectMany(g => g.Rows).Select(r => r.SourceTaxonId).ToHashSet(StringComparer.Ordinal);
            bool exhausted = total.HasValue ? fetched == total.Value : page.Count < InatApiClient.WANTED_PAGE_SIZE;
            // 不同祖先可能包含同一批物种。只有同一类群重复返回相同页边界才视为无进展。
            if (page.Count > 0 && group.LastPageFirstId == response.Results[0].Id && group.LastPageLastId == response.Results[^1].Id)
            {
                throw new InvalidDataException($"城市 {CityId} 类群 {group.AncestorId} 分页无进展，保留原快照");
            }
            group.LastPageFirstId = response.Results.FirstOrDefault()?.Id;
            group.LastPageLastId = response.Results.LastOrDefault()?.Id;
            foreach (CityWantedTaxon row in page)
            {
                if (_seen.Add(row.SourceTaxonId))
                {
                    group.Rows.Add(row);
                }
            }
            group.Total = total;
            group.Fetched = fetched;
            group.NextPage++;
            group.Exhausted = exhausted;
        }

        internal List<CityWantedTaxon>? FinishOrPause(JsonObject progress)
        {
            if (Next() != null)
            {
                progress["WantedDraft"] = JsonSerializer.SerializeToNode(this);
                return null;
            }
            progress.Remove("WantedDraft");
            // 同一轮各类群只贡献一条，数据稀少的类群用尽后自动让出余量。
            return Groups.SelectMany(g => g.Rows.Select((row, index) => (row, index)))
                .OrderBy(pair => pair.index).Take(Capacity).Select(pair => pair.row).ToList();
        }
    }
}
