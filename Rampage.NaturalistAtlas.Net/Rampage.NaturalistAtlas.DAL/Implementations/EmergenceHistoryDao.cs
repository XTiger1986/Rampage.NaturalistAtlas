using Rampage.Hierarchy;
using Rampage.NaturalistAtlas.Model.Dto.Public;
using Rampage.NaturalistAtlas.Model.Po;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Rampage.NaturalistAtlas.DAL
{
    /// <summary>
    /// 物候全历史缓存 Dao 实现 / Full-history emergence cache Dao implementation
    /// </summary>
    public class EmergenceHistoryDao : SuperDao<EmergenceHistory>, IEmergenceHistoryDao
    {
        /// <summary>批量插入的每块行数 / Rows per bulk-insert chunk</summary>
        private const int INSERT_CHUNK_SIZE = 100;

        /// <summary>单值字符串行（SQL 投影）/ Single string-value row (SQL projection)</summary>
        private class StringRow
        {
            public string? Value { get; set; }
        }

        /// <inheritdoc/>
        public List<EmergenceRowDto> GetMonthSeriesList(int cityId, string taxonId)
        {
            return DatabaseClient.SelectList<EmergenceRowDto>(
                @"SELECT h.month::int AS Idx, h.record_count::bigint AS RecordCount, 0::bigint AS ResearchCount,
                    r.coverage_from AS CoverageFrom, r.coverage_to AS CoverageTo
                FROM emergence_history h
                JOIN emergence_history_refresh r ON r.city_id = h.city_id AND r.taxon_id = h.taxon_id
                JOIN taxon t ON t.id = h.taxon_id AND t.source = 1 AND t.source_taxon_id = r.source_taxon_id
                WHERE h.city_id = @CityId AND h.taxon_id = @TaxonId AND r.retry_after IS NULL",
                new { CityId = cityId, TaxonId = taxonId });
        }

        /// <inheritdoc/>
        public void SaveMonths(int cityId, string taxonId, List<EmergenceHistory> rows, string sourceTaxonId,
            string? coverageFrom, string? coverageTo)
        {
            DatabaseClient.BeginTransaction();
            try
            {
                int changed = DatabaseClient.Execute(
                    @"INSERT INTO emergence_history_refresh
                        (city_id, taxon_id, source_taxon_id, checked_at, retry_after, coverage_from, coverage_to)
                    SELECT @CityId, t.id, t.source_taxon_id, @Now,
                        CASE WHEN @Empty THEN @Now + interval '7 days' END, @FromMonth, @ToMonth
                    FROM taxon t WHERE t.id = @TaxonId AND t.source = 1 AND t.source_taxon_id = @SourceTaxonId
                    ON CONFLICT (city_id, taxon_id) DO UPDATE SET
                        source_taxon_id = EXCLUDED.source_taxon_id, checked_at = EXCLUDED.checked_at,
                        retry_after = EXCLUDED.retry_after, coverage_from = EXCLUDED.coverage_from,
                        coverage_to = EXCLUDED.coverage_to",
                    new
                    {
                        CityId = cityId, TaxonId = taxonId, SourceTaxonId = sourceTaxonId, Empty = rows.Count == 0,
                        FromMonth = coverageFrom, ToMonth = coverageTo, Now = DateTime.UtcNow
                    });
                if (changed != 1)
                {
                    throw new InvalidOperationException("物候分类来源不匹配，已保留旧缓存");
                }
                // 有效空结果将旧缓存隔离至下次有效刷新，保留原始行供核查。
                if (rows.Count > 0)
                {
                    DatabaseClient.Execute(
                        "DELETE FROM emergence_history WHERE city_id = @CityId AND taxon_id = @TaxonId",
                        new { CityId = cityId, TaxonId = taxonId });
                }
                for (int start = 0; start < rows.Count; start += INSERT_CHUNK_SIZE)
                {
                    List<EmergenceHistory> chunk = rows.Skip(start).Take(INSERT_CHUNK_SIZE).ToList();
                    List<string> values = new List<string>();
                    for (int i = 0; i < chunk.Count; i++)
                    {
                        values.Add($"(@Id{i}, @CityId, @TaxonId, @Month{i}, @Count{i}, @Time, @Time)");
                    }
                    Dictionary<string, object?> param = new Dictionary<string, object?>
                    {
                        ["CityId"] = cityId,
                        ["TaxonId"] = taxonId,
                        ["Time"] = DateTime.UtcNow
                    };
                    for (int i = 0; i < chunk.Count; i++)
                    {
                        param[$"Id{i}"] = chunk[i].Id;
                        param[$"Month{i}"] = chunk[i].Month;
                        param[$"Count{i}"] = chunk[i].RecordCount;
                    }
                    DatabaseClient.Execute(
                        $"INSERT INTO emergence_history (id, city_id, taxon_id, month, record_count, create_time, update_time) VALUES {string.Join(", ", values)}",
                        param);
                }
                DatabaseClient.CommitTransaction();
            }
            catch
            {
                DatabaseClient.RollbackTransaction();
                throw;
            }
        }

        /// <inheritdoc/>
        public List<string> GetDueTaxaIdsList(int cityId, int limit)
        {
            // 先从明细去重，再关联每个分类一条的刷新档案。GBIF 分类号不可传给 iNat。
            return DatabaseClient.SelectList<StringRow>(
                @"WITH visible AS (
                    SELECT DISTINCT taxon_id FROM observation
                    WHERE city_id = @CityId AND source = 1 AND status = 0 AND geoprivacy <> 2 AND taxon_id <> ''
                )
                SELECT t.id AS Value
                FROM visible v
                JOIN taxon t ON t.id = v.taxon_id AND t.source = 1 AND t.source_taxon_id ~ '^[1-9][0-9]*$'
                LEFT JOIN emergence_history_refresh r ON r.city_id = @CityId AND r.taxon_id = t.id
                    AND r.source_taxon_id = t.source_taxon_id
                WHERE r.retry_after IS NULL OR r.retry_after <= @Now
                ORDER BY r.checked_at NULLS FIRST, t.id
                LIMIT @Limit",
                new { CityId = cityId, Limit = limit, Now = DateTime.UtcNow })
                .ConvertAll(r => r.Value!)
                .FindAll(v => !string.IsNullOrEmpty(v));
        }
    }
}
