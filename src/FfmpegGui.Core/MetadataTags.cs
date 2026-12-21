namespace FfmpegGui.Core;

public enum TagCategory { Location, Date, Device, Other, Technical }

public static class MetadataTags
{
    /// <summary>Относит тег контейнера к категории для выборочного удаления.</summary>
    public static TagCategory Classify(string key)
    {
        var k = key.ToLowerInvariant();
        if (k is "major_brand" or "minor_version" or "compatible_brands") return TagCategory.Technical;
        if (k.Contains("location") || k.Contains("gps") || k.Contains("iso6709") ||
            k.Contains("latitude") || k.Contains("longitude") || k.Contains("xyz")) return TagCategory.Location;
        if (k is "creation_time" or "date" || k.StartsWith("date-", StringComparison.Ordinal) ||
            k.Contains("creationdate") || k.Contains("creation_date")) return TagCategory.Date;
        if (k.StartsWith("com.", StringComparison.Ordinal) ||
            k is "make" or "model" or "software" or "encoder" or "manufacturer" or "device") return TagCategory.Device;
        return TagCategory.Other;
    }
}
