using Rampage.NaturalistAtlas.Collection;
using Rampage.NaturalistAtlas.Model.Dto.External;
using System.Text.Json;

namespace Rampage.NaturalistAtlas.Tests
{
    public class SourceReviewTests
    {
        [Theory]
        [InlineData("null")]
        [InlineData("{}")]
        [InlineData("{\"results\":[]}")]
        [InlineData("{\"results\":[],\"total_results\":1}")]
        [InlineData("{\"results\":[{}],\"total_results\":1}")]
        [InlineData("{\"results\":[{\"id\":1},{\"id\":1}],\"total_results\":2}")]
        [InlineData("{\"results\":[{\"id\":3}],\"total_results\":1}")]
        public void UnknownOrPartialResponseCannotAuthorizeWithdrawal(string json)
        {
            var response = JsonSerializer.Deserialize<InatObservationsResponse>(json);
            Assert.Throws<InvalidDataException>(() => SourceReview.IndexResponse(response, new[] { "1", "2" }));
        }

        [Fact]
        public async Task RechecksMissingRowsAndProcessesPrivacyEvenOnReappearance()
        {
            int calls = 0;
            List<long?> withdrawn = new();
            var missing = await SourceReview.ConfirmMissingAsync(new[] { "1", "2", "3" }, ids => {
                calls++;
                var rows = new List<InatObservationDto>();
                if (ids.Count > 1)
                {
                    rows.Add(new InatObservationDto { Id = 1, TaxonGeoprivacy = "private" });
                }
                else if (ids[0] == "2")
                {
                    rows.Add(new InatObservationDto { Id = 2 });
                }
                return Task.FromResult<InatObservationsResponse?>(new() { Results = rows, TotalResults = rows.Count });
            }, row => {
                if (SourceReview.IsPrivate(row))
                {
                    withdrawn.Add(row.Id);
                }
            });

            Assert.Equal(3, calls);
            Assert.Equal(new[] { "3" }, missing);
            Assert.Equal(new long?[] { 1 }, withdrawn);
        }

        [Fact]
        public async Task UnexpectedMassAbsenceIsQuarantined()
        {
            var empty = new InatObservationsResponse { Results = new(), TotalResults = 0 };
            await Assert.ThrowsAsync<InvalidDataException>(() => SourceReview.ConfirmMissingAsync(
                new[] { "1", "2", "3", "4", "5" },
                _ => Task.FromResult<InatObservationsResponse?>(empty), _ => { }));
        }

        [Fact]
        public void OnlyConfirmedNotFoundIsGbifDeletion()
        {
            Assert.True(SourceReview.IsGbifDeleted(4, null));
            Assert.False(SourceReview.IsGbifDeleted(4, new() { Key = 4 }));
            Assert.Throws<InvalidDataException>(() => SourceReview.IsGbifDeleted(4, new()));
            Assert.Throws<InvalidDataException>(() => SourceReview.IsGbifDeleted(4, new() { Key = 3 }));
        }
    }
}
