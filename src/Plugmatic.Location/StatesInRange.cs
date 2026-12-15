namespace Plugmatic.Location;

/// <summary>
/// Which states a circle on the map reaches. The repeater sources answer by state and not by
/// distance, so "everything within 100 km of here" has to become a list of states to ask for
/// before the distance filter can do its job. Asking only for the state the point is in loses
/// every repeater across a border: Cheyenne from Fort Collins, Kansas City from either side.
/// </summary>
public static class StatesInRange
{
    /// <summary>
    /// A state is judged by its ZIP centroids, which stand in for a border we do not carry,
    /// and a repeater on a mountain is not at a post office. Of 435 Colorado repeaters the
    /// furthest from any Colorado ZIP centroid is 37 km, so the circle is widened by this
    /// much when choosing states. It only decides which states are asked for; what is kept
    /// is still decided by the true distance to each repeater.
    /// </summary>
    public const double MarginKm = 50;

    /// <summary>
    /// State abbreviations, nearest first. The nearest state is always there, so a point
    /// with nothing around it still asks somebody.
    /// </summary>
    public static IReadOnlyList<string> Of(GeoPoint center, double radiusKm)
    {
        var nearest = new Dictionary<string, double>();
        foreach (var (lat, lon, state) in LocationResolver.ZipCentroids())
        {
            var d = center.DistanceKm(lat, lon);
            if (!nearest.TryGetValue(state, out var best) || d < best) nearest[state] = d;
        }
        var ordered = nearest.OrderBy(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).ToList();
        return [.. ordered.Where((kv, i) => i == 0 || kv.Value <= radiusKm + MarginKm).Select(kv => kv.Key)];
    }
}
