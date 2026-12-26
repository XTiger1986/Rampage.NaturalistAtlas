using Rampage.NaturalistAtlas.Model.Dto;

namespace Rampage.NaturalistAtlas.BLL
{
    /// <summary>仅按本次表单提交的可编辑项修改配置，兼容旧表单及局部提交。</summary>
    public static class GeneralSettingEdit
    {
        public static string? Apply(GeneralSetting current, GeneralSetting posted, IEnumerable<string> fields,
            IReadOnlyCollection<AdminCityOptionDto> cities)
        {
            var keys = fields.ToHashSet(StringComparer.OrdinalIgnoreCase);
            T Pick<T>(string name, T value, T existing) => keys.Contains(name) ? value : existing;

            int defaultId = Pick(nameof(posted.DefaultCityId), posted.DefaultCityId, current.DefaultCityId);
            if (!cities.Any(c => c.Id == defaultId && c.Enabled))
            {
                return "请选择已启用的默认城市";
            }
            string? selected = Pick(nameof(posted.CollectionCityIds), posted.CollectionCityIds, current.CollectionCityIds);
            var valid = cities.Select(c => c.Id).ToHashSet();
            var ids = new List<int>();
            foreach (string value in (selected ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!int.TryParse(value, out int id) || !valid.Contains(id))
                {
                    return $"采集城市 {value} 无效，请重新选择";
                }
                ids.Add(id);
            }

            current.DefaultCityId = defaultId;
            current.CollectionCityIds = string.Join(",", ids.Distinct());
            current.HiddenObservationCacheTtlSeconds = Pick(nameof(posted.HiddenObservationCacheTtlSeconds),
                posted.HiddenObservationCacheTtlSeconds, current.HiddenObservationCacheTtlSeconds);
            current.SiteName = Pick(nameof(posted.SiteName), posted.SiteName, current.SiteName);
            current.SiteKeywords = Pick(nameof(posted.SiteKeywords), posted.SiteKeywords, current.SiteKeywords);
            current.SiteDescription = Pick(nameof(posted.SiteDescription), posted.SiteDescription, current.SiteDescription);
            current.Copyright = Pick(nameof(posted.Copyright), posted.Copyright, current.Copyright);
            current.CopyrightEnglish = Pick(nameof(posted.CopyrightEnglish), posted.CopyrightEnglish, current.CopyrightEnglish);
            current.InternetInformation = Pick(nameof(posted.InternetInformation), posted.InternetInformation, current.InternetInformation);
            current.InatApiBaseUrl = Pick(nameof(posted.InatApiBaseUrl), posted.InatApiBaseUrl, current.InatApiBaseUrl);
            current.InatV1ApiBaseUrl = Pick(nameof(posted.InatV1ApiBaseUrl), posted.InatV1ApiBaseUrl, current.InatV1ApiBaseUrl);
            current.GbifApiBaseUrl = Pick(nameof(posted.GbifApiBaseUrl), posted.GbifApiBaseUrl, current.GbifApiBaseUrl);
            current.InatRateLimitPerMinute = Pick(nameof(posted.InatRateLimitPerMinute),
                posted.InatRateLimitPerMinute, current.InatRateLimitPerMinute);
            current.GbifRateLimitPerMinute = Pick(nameof(posted.GbifRateLimitPerMinute),
                posted.GbifRateLimitPerMinute, current.GbifRateLimitPerMinute);
            return null;
        }
    }
}
