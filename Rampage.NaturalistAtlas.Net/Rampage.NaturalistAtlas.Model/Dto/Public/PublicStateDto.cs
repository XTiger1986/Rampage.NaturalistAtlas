namespace Rampage.NaturalistAtlas.Model.Dto.Public
{
    public sealed class PublicStateDto
    {
        public string Version { get; set; } = string.Empty;
        public int HiddenObservationCacheTtlSeconds { get; set; }
        public int DefaultCityId { get; set; }
    }
}
