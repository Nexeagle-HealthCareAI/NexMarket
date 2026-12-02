using System;
using System.Collections.Generic;
using System.Linq;
using SeemanchalOutreach.Api.Services;
using Xunit;

namespace SeemanchalOutreach.Tests
{
    /// <summary>Field mapping: an area's size and its squares walked and still to walk.</summary>
    public class FieldCoverageTests
    {
        // About 2 km × 2.2 km near Belon.
        private static readonly List<double[]> Area = new() { new[] { 87.59, 25.69 }, new[] { 87.61, 25.69 }, new[] { 87.61, 25.71 }, new[] { 87.59, 25.71 } };

        [Fact]
        public void Size_is_in_square_kilometres()
        {
            Assert.InRange(FieldSurveys.AreaKm2(Area), 4.1, 4.7);
            Assert.Equal(0, FieldSurveys.AreaKm2(new List<double[]> { new[] { 87.0, 25.0 }, new[] { 87.1, 25.0 } }));
        }

        [Fact]
        public void Nothing_walked_means_every_square_is_missing()
        {
            var g = FieldSurveys.Coverage(Area, Array.Empty<List<double[]>>())!;
            Assert.True(g.Total > 50);
            Assert.Equal(g.Total, g.Missed.Count);
            Assert.Empty(g.Walked);
            Assert.Equal(0, g.Pct);
        }

        [Fact]
        public void A_walk_across_marks_a_row_of_squares_and_gaps_between_points_are_filled()
        {
            // Points every ~500 m: the squares in between still count.
            var route = Enumerable.Range(0, 5).Select(i => new[] { 25.705, 87.59 + i * 0.005, 5, i * 60000.0 }).ToList();
            var g = FieldSurveys.Coverage(Area, new[] { route })!;
            var row = (int)Math.Floor((25.705 - g.Lat0) / g.DLat);
            var cols = g.Walked.Where(c => c[0] == row).Select(c => c[1]).OrderBy(c => c).ToList();
            Assert.Equal(cols.Count, cols.Last() - cols.First() + 1); // no holes in the row
            Assert.InRange(g.Pct, 5, 20);
            Assert.Equal(g.Total, g.Walked.Count + g.Missed.Count);
        }

        [Fact]
        public void Points_outside_the_area_do_not_count_and_big_areas_get_bigger_squares()
        {
            var outside = new List<double[]> { new[] { 25.80, 87.70, 5, 0.0 }, new[] { 25.801, 87.701, 5, 60000.0 } };
            Assert.Equal(0, FieldSurveys.Coverage(Area, new[] { outside })!.Pct);
            var big = new List<double[]> { new[] { 87.0, 25.0 }, new[] { 88.0, 25.0 }, new[] { 88.0, 26.0 }, new[] { 87.0, 26.0 } };
            var g = FieldSurveys.Coverage(big, Array.Empty<List<double[]>>())!;
            Assert.True(g.Total <= 6000);
            Assert.True(g.CellM > 250);
        }
    }
}
