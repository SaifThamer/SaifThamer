namespace Dms.Core;

public record CrsInfo(string Code, string Name, bool Projected);

/// <summary>أنظمة الإحداثيات المدعومة وتحويلها إلى WGS84 لأغراض العرض فقط.</summary>
public static class Crs
{
    sealed record Ellipsoid(double A, double F);
    sealed record Def(CrsInfo Info, Ellipsoid Ell, int Zone, double Dx, double Dy, double Dz);

    static readonly Ellipsoid Wgs = new(6378137, 1 / 298.257223563);
    static readonly Ellipsoid Clarke80 = new(6378249.145, 1 / 293.465);

    static readonly Dictionary<string, Def> Defs = Build();

    static Dictionary<string, Def> Build()
    {
        var list = new List<Def> { new(new("EPSG:4326", "WGS 84 — خط عرض / خط طول", false), Wgs, 0, 0, 0, 0) };
        for (var z = 37; z <= 39; z++)
            list.Add(new(new($"EPSG:326{z}", $"WGS 84 / UTM {z}N", true), Wgs, z, 0, 0, 0));
        // Karbala 1979 → WGS84: معاملات EPSG الرسمية (دقة نحو متر واحد)
        for (var z = 37; z <= 39; z++)
            list.Add(new(new($"EPSG:{3391 + z - 37}", $"Karbala 1979 / UTM {z}N", true), Clarke80, z, 70.995, -335.916, 262.898));
        return list.ToDictionary(d => d.Info.Code);
    }

    public const string Unknown = "OTHER";

    public static IEnumerable<CrsInfo> All =>
        Defs.Values.Select(d => d.Info).Append(new(Unknown, "نظام آخر — يُحفظ كما هو دون تحويل", true));

    public static bool IsSupported(string code) => code == Unknown || Defs.ContainsKey(code);

    public static (double Lat, double Lon)? ToWgs84(string code, double x, double y)
    {
        if (!Defs.TryGetValue(code, out var d)) return null;
        double lat, lon;
        if (d.Zone == 0) (lat, lon) = (y, x);
        else
        {
            if (x is < 100_000 or > 900_000 || y is < 0 or > 10_000_000) throw new ArgumentOutOfRangeException(nameof(x), "الإحداثيات خارج نطاق نظام UTM المحدد");
            (lat, lon) = InverseUtm(d.Ell, d.Zone, x, y);
            if (d.Dx != 0) (lat, lon) = Shift(d, lat, lon);
        }
        if (Math.Abs(lat) > 90 || Math.Abs(lon) > 180) throw new ArgumentOutOfRangeException(nameof(x), "خط العرض أو خط الطول خارج النطاق المسموح");
        return (lat, lon);
    }

    /// <summary>التحويل العكسي من WGS84 إلى نظام مطلوب. يعيد (x, y).</summary>
    public static (double X, double Y)? FromWgs84(string code, double lat, double lon)
    {
        if (!Defs.TryGetValue(code, out var d)) return null;
        if (Math.Abs(lat) > 90 || Math.Abs(lon) > 180) throw new ArgumentOutOfRangeException(nameof(lat), "خط العرض أو خط الطول خارج النطاق المسموح");
        if (d.Zone == 0) return (lon, lat);
        // إزاحة المرجع معكوسة بالتقريب المتكرر: نبحث عن النقطة التي تعود إلى الموقع نفسه
        double la = lat, lo = lon;
        if (d.Dx != 0)
            for (var i = 0; i < 6; i++) { var (a, b) = Shift(d, la, lo); la += lat - a; lo += lon - b; }
        if (Math.Abs(lo - (d.Zone * 6 - 183)) > 9 || la is < 0 or > 84) throw new ArgumentOutOfRangeException(nameof(lon), "الموقع بعيد عن نطاق المنطقة المختارة");
        return ForwardUtm(d.Ell, d.Zone, la, lo);
    }

    static (double, double) ForwardUtm(Ellipsoid ell, int zone, double latDeg, double lonDeg)
    {
        const double k0 = 0.9996;
        double a = ell.A, f = ell.F, e2 = f * (2 - f), ep2 = e2 / (1 - e2), p = latDeg * Math.PI / 180;
        double sin = Math.Sin(p), cos = Math.Cos(p), t = Math.Pow(Math.Tan(p), 2), c = ep2 * cos * cos, n = a / Math.Sqrt(1 - e2 * sin * sin), w = (lonDeg - (zone * 6 - 183)) * Math.PI / 180 * cos;
        double m = a * ((1 - e2 / 4 - 3 * e2 * e2 / 64 - 5 * e2 * e2 * e2 / 256) * p - (3 * e2 / 8 + 3 * e2 * e2 / 32 + 45 * e2 * e2 * e2 / 1024) * Math.Sin(2 * p)
                        + (15 * e2 * e2 / 256 + 45 * e2 * e2 * e2 / 1024) * Math.Sin(4 * p) - 35 * e2 * e2 * e2 / 3072 * Math.Sin(6 * p));
        double x = 500000 + k0 * n * (w + (1 - t + c) * Math.Pow(w, 3) / 6 + (5 - 18 * t + t * t + 72 * c - 58 * ep2) * Math.Pow(w, 5) / 120);
        double y = k0 * (m + n * Math.Tan(p) * (w * w / 2 + (5 - t + 9 * c + 4 * c * c) * Math.Pow(w, 4) / 24 + (61 - 58 * t + t * t + 600 * c - 330 * ep2) * Math.Pow(w, 6) / 720));
        return (x, y);
    }

    static (double, double) InverseUtm(Ellipsoid ell, int zone, double e, double n)
    {
        const double k0 = 0.9996;
        double a = ell.A, f = ell.F, e2 = f * (2 - f), ep2 = e2 / (1 - e2);
        double m = n / k0, x = e - 500000;
        double mu = m / (a * (1 - e2 / 4 - 3 * e2 * e2 / 64 - 5 * e2 * e2 * e2 / 256));
        double e1 = (1 - Math.Sqrt(1 - e2)) / (1 + Math.Sqrt(1 - e2));
        double p = mu + (3 * e1 / 2 - 27 * Math.Pow(e1, 3) / 32) * Math.Sin(2 * mu)
                      + (21 * e1 * e1 / 16 - 55 * Math.Pow(e1, 4) / 32) * Math.Sin(4 * mu)
                      + 151 * Math.Pow(e1, 3) / 96 * Math.Sin(6 * mu) + 1097 * Math.Pow(e1, 4) / 512 * Math.Sin(8 * mu);
        double sin = Math.Sin(p), cos = Math.Cos(p), tan = Math.Tan(p);
        double c = ep2 * cos * cos, t = tan * tan, w = 1 - e2 * sin * sin;
        double nn = a / Math.Sqrt(w), r = a * (1 - e2) / Math.Pow(w, 1.5), d = x / (nn * k0);
        double lat = p - nn * tan / r * (d * d / 2 - (5 + 3 * t + 10 * c - 4 * c * c - 9 * ep2) * Math.Pow(d, 4) / 24
                      + (61 + 90 * t + 298 * c + 45 * t * t - 252 * ep2 - 3 * c * c) * Math.Pow(d, 6) / 720);
        double lon = (d - (1 + 2 * t + c) * Math.Pow(d, 3) / 6
                      + (5 - 2 * c + 28 * t - 3 * c * c + 8 * ep2 + 24 * t * t) * Math.Pow(d, 5) / 120) / cos;
        return (lat * 180 / Math.PI, lon * 180 / Math.PI + (zone * 6 - 183));
    }

    static (double, double) Shift(Def d, double latDeg, double lonDeg)
    {
        double lat = latDeg * Math.PI / 180, lon = lonDeg * Math.PI / 180;
        double e2 = d.Ell.F * (2 - d.Ell.F), n = d.Ell.A / Math.Sqrt(1 - e2 * Math.Pow(Math.Sin(lat), 2));
        double x = n * Math.Cos(lat) * Math.Cos(lon) + d.Dx, y = n * Math.Cos(lat) * Math.Sin(lon) + d.Dy, z = n * (1 - e2) * Math.Sin(lat) + d.Dz;
        double w2 = Wgs.F * (2 - Wgs.F), p = Math.Sqrt(x * x + y * y), phi = Math.Atan2(z, p * (1 - w2));
        for (var i = 0; i < 6; i++)
        {
            var nn = Wgs.A / Math.Sqrt(1 - w2 * Math.Pow(Math.Sin(phi), 2));
            phi = Math.Atan2(z + w2 * nn * Math.Sin(phi), p);
        }
        return (phi * 180 / Math.PI, Math.Atan2(y, x) * 180 / Math.PI);
    }
}
