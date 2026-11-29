using Rampage.NaturalistAtlas.Collection;
using Rampage.NaturalistAtlas.Model.Dto.External;
using Rampage.NaturalistAtlas.Model.Enums;
using Rampage.NaturalistAtlas.Model.Po;

namespace Rampage.NaturalistAtlas.Tests
{
    /// <summary>
    /// GbifMapper.TryMapObservation 单测：入库基线逐条剔除原因，以及 occurrenceStatus 新旧词汇
    /// （GBIF 已从 PRESENT/ABSENT 迁移为 DETECTED/NOT_DETECTED，线上实测只认 PRESENT 会把新词汇记录全部当失败丢弃）
    /// GbifMapper.TryMapObservation tests: every baseline reject reason and the old/new occurrenceStatus vocabularies
    /// (GBIF migrated PRESENT/ABSENT to DETECTED/NOT_DETECTED; matching PRESENT alone silently dropped every new-vocabulary row)
    /// </summary>
    public class GbifMapperObservationTests
    {
        private static readonly DateTime NOW = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        /// <summary>线上实测的一条 Xeno-canto 记录形态（DETECTED，静图是声谱图）/ A real Xeno-canto row shape (DETECTED, still image is a spectrogram)</summary>
        private static GbifOccurrenceDto Valid(string? occurrenceStatus = "PRESENT")
        {
            return new GbifOccurrenceDto
            {
                Key = 6905108331,
                DatasetKey = "b1047888-ae52-4179-9dd5-5448ea342a24",
                BasisOfRecord = "HUMAN_OBSERVATION",
                OccurrenceStatus = occurrenceStatus,
                EventDate = "2026-10-30",
                RecordedBy = "Shuangqi Liu",
                DecimalLatitude = 40.0975,
                DecimalLongitude = 116.1934,
                Media = new List<GbifMediaDto>
                {
                    new() { Type = "StillImage", Identifier = "https://example.org/1.png", License = "http://creativecommons.org/licenses/by-nc-sa/4.0/" }
                },
                TaxonKey = 2490255,
                ScientificName = "Anthus spinoletta",
                VernacularName = "Water Pipit",
                TaxonRank = "SPECIES",
                Kingdom = "Animalia",
                ClassName = "Aves"
            };
        }

        [Theory]
        [InlineData("PRESENT")]
        [InlineData("DETECTED")]
        [InlineData("detected")]
        [InlineData(null)]
        [InlineData("")]
        public void TryMap_PresentLikeStatus_IsIngested(string? occurrenceStatus)
        {
            GbifOccurrenceDto dto = Valid(occurrenceStatus);

            bool ok = GbifMapper.TryMapObservation(dto, 1, NOW, out Observation? observation, out string? rejectReason);

            Assert.True(ok);
            Assert.Null(rejectReason);
            Assert.NotNull(observation);
            Assert.Equal(AtlasSource.Gbif, observation!.Source);
            Assert.Equal("6905108331", observation.SourceObservationId);
            Assert.Equal(1, observation.CityId);
            Assert.Equal(new DateOnly(2026, 10, 30), observation.ObservedOn);
            Assert.Equal(IconicTaxon.Birds, observation.IconicTaxon);
            Assert.Equal(AtlasLicense.CcByNcSa, observation.License);
            Assert.Equal(RecordBasis.HumanObservation, observation.RecordBasis);
        }

        [Theory]
        [InlineData("ABSENT")]
        [InlineData("absent")]
        [InlineData("NOT_DETECTED")]
        [InlineData("not-detected")]
        [InlineData("NotDetected")]
        public void TryMap_AbsentLikeStatus_IsRejected(string? occurrenceStatus)
        {
            GbifOccurrenceDto dto = Valid(occurrenceStatus);

            bool ok = GbifMapper.TryMapObservation(dto, 1, NOW, out Observation? observation, out string? rejectReason);

            Assert.False(ok);
            Assert.Null(observation);
            Assert.Equal(GbifMapper.REJECT_ABSENT, rejectReason);
        }

        [Fact]
        public void TryMap_EachBaselineRule_ReportsItsOwnReason()
        {
            AssertReject(Valid(), GbifMapper.REJECT_NO_KEY, dto => dto.Key = null);
            AssertReject(Valid(), GbifMapper.REJECT_NO_TAXON, dto => dto.TaxonKey = null);
            AssertReject(Valid(), GbifMapper.REJECT_NO_COORDINATE, dto => dto.DecimalLatitude = null);
            AssertReject(Valid(), GbifMapper.REJECT_NO_COORDINATE, dto => dto.DecimalLongitude = null);
            AssertReject(Valid(), GbifMapper.REJECT_INAT_REPUBLISH, dto => dto.DatasetKey = GbifMapper.INAT_REPUBLISH_DATASET_KEY);
            AssertReject(Valid(), GbifMapper.REJECT_NO_STILL_IMAGE, dto => dto.Media = new List<GbifMediaDto>());
            AssertReject(Valid(), GbifMapper.REJECT_NO_STILL_IMAGE, dto => dto.Media![0].Type = "Sound");
            AssertReject(Valid(), GbifMapper.REJECT_NO_STILL_IMAGE, dto => dto.Media![0].Identifier = null);
            AssertReject(Valid(), GbifMapper.REJECT_BAD_EVENT_DATE, dto => dto.EventDate = "not-a-date");
            AssertReject(Valid(), GbifMapper.REJECT_BAD_EVENT_DATE, dto => dto.EventDate = null);
        }

        [Fact]
        public void MapObservation_WrapsTryMap()
        {
            Assert.NotNull(GbifMapper.MapObservation(Valid("DETECTED"), 1, NOW));
            Assert.Null(GbifMapper.MapObservation(Valid("ABSENT"), 1, NOW));
        }

        [Theory]
        [InlineData("ABSENT", true)]
        [InlineData("NOT_DETECTED", true)]
        [InlineData("PRESENT", false)]
        [InlineData("DETECTED", false)]
        [InlineData(null, false)]
        [InlineData("   ", false)]
        public void IsAbsentOccurrence_OnlyExplicitAbsence(string? occurrenceStatus, bool expected)
        {
            Assert.Equal(expected, GbifMapper.IsAbsentOccurrence(occurrenceStatus));
        }

        private static void AssertReject(GbifOccurrenceDto dto, string expectedReason, Action<GbifOccurrenceDto> arrange)
        {
            arrange(dto);
            bool ok = GbifMapper.TryMapObservation(dto, 1, NOW, out Observation? observation, out string? rejectReason);
            Assert.False(ok);
            Assert.Null(observation);
            Assert.Equal(expectedReason, rejectReason);
        }
    }
}
