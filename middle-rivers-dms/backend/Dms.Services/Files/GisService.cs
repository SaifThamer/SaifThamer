using System.Globalization;
using System.IO.Compression;
using System.Linq.Expressions;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Dms.Core;
using Dms.Data;
using Microsoft.Data.Sqlite;

namespace Dms.Services;

public record CoordinateView(long Id, string Label, string Crs, double X, double Y, double? Lat, double? Lon, string Unit, long? ReferralId, DateTime CreatedAt);
public record GeoPoint(string? Label, double Lat, double Lon);
public record GeoFeature(string Name, string Type, double[][] Points);

public class GisService(DmsDb db, RequestContext ctx, FileService files, DmsOptions options)
{
    const int MaxFeatures = 5000, MaxPoints = 200_000;

    public static readonly Expression<Func<Coordinate, CoordinateView>> View = c => new(c.Id, c.Label, c.Crs, c.X, c.Y, c.Lat, c.Lon, c.Unit.Name, c.ReferralId, c.CreatedAt);

    public void Add(CoordinateInput[]? list, Action<Coordinate> link)
    {
        if (list is not { Length: > 0 }) return;
        if (list.Length > 500) throw AppException.Invalid("الحد الأقصى 500 نقطة؛ استخدموا ملف إحداثيات");
        foreach (var i in list)
        {
            var (lat, lon) = Convert(i.Crs, i.X, i.Y);
            var c = new Coordinate { UnitId = ctx.UnitId, Label = Text.Optional(i.Label, "اسم النقطة", 200) ?? "نقطة", Crs = i.Crs!, X = i.X, Y = i.Y, Lat = lat, Lon = lon, CreatedAt = DateTime.UtcNow };
            link(c);
            db.Coordinates.Add(c);
        }
    }

    public static (double? Lat, double? Lon) Convert(string? crs, double x, double y)
    {
        if (string.IsNullOrEmpty(crs) || !Crs.IsSupported(crs)) throw AppException.Invalid("حددوا نظام الإحداثيات (CRS)");
        if (!double.IsFinite(x) || !double.IsFinite(y)) throw AppException.Invalid("قيم الإحداثيات غير صحيحة");
        try { return Crs.ToWgs84(crs, x, y) is { } p ? (p.Lat, p.Lon) : (null, null); }
        catch (ArgumentOutOfRangeException e) { throw AppException.Invalid(e.Message.Split('(')[0].Trim()); }
    }

    /// <summary>تحويل نقاط WGS84 إلى نظام آخر، بدقة سنتيمتر للمسقط وسبع مراتب عشرية للجغرافي.</summary>
    public static IEnumerable<object> Project(string? crs, GeoPoint[]? points)
    {
        if (string.IsNullOrEmpty(crs) || crs == Crs.Unknown || !Crs.IsSupported(crs)) throw AppException.Invalid("اختاروا نظاماً معروفاً للتحويل إليه");
        if (points is not { Length: > 0 and <= 5000 }) throw AppException.Invalid("لا توجد نقاط قابلة للتحويل");
        var digits = crs == "EPSG:4326" ? 7 : 2;
        try { return points.Select(p => { var (x, y) = Crs.FromWgs84(crs, p.Lat, p.Lon)!.Value; return (object)new { p.Label, x = Math.Round(x, digits), y = Math.Round(y, digits) }; }).ToList(); }
        catch (ArgumentOutOfRangeException e) { throw AppException.Invalid(e.Message.Split('(')[0].Trim()); }
    }

    public async Task<List<GeoFeature>> Parse(Guid fileId, string? crs)
    {
        var a = await files.Open(fileId, "عرض ملف إحداثيات");
        if (a.Size > 30 * 1024 * 1024) throw AppException.Invalid("ملف الإحداثيات أكبر من أن يُعرض على الخريطة (30 ميغابايت)");
        await using var s = File.OpenRead(files.PathOf(a.StorageKey));
        try
        {
            var list = a.Extension switch
            {
                "kml" => Kml(s), "kmz" => Kmz(s), "geojson" => await GeoJson(s, crs), "csv" => Csv(s, crs),
                _ => throw AppException.Invalid("الصيغ المدعومة: KML وKMZ وGeoJSON وCSV")
            };
            return list.Count == 0 ? throw AppException.Invalid("لا يحتوي الملف على عناصر مكانية") : list;
        }
        catch (Exception e) when (e is XmlException or JsonException or InvalidDataException or FormatException or InvalidOperationException or KeyNotFoundException or IndexOutOfRangeException)
        { throw AppException.Invalid("تعذرت قراءة ملف الإحداثيات؛ تأكدوا من سلامة صيغته"); }
    }

    static List<GeoFeature> Kmz(Stream s)
    {
        using var z = new ZipArchive(s);
        var e = z.Entries.First(x => x.Name.EndsWith(".kml", StringComparison.OrdinalIgnoreCase));
        // حماية من الملفات المضغوطة الخبيثة
        if (e.Length > 100 * 1024 * 1024) throw AppException.Invalid("ملف KMZ كبير جداً بعد فك الضغط");
        using var k = e.Open();
        return Kml(k);
    }

    static List<GeoFeature> Kml(Stream s)
    {
        using var r = XmlReader.Create(s, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 100_000_000 });
        var result = new List<GeoFeature>();
        var points = 0;
        foreach (var pm in XDocument.Load(r).Descendants().Where(e => e.Name.LocalName == "Placemark"))
        {
            var name = pm.Elements().FirstOrDefault(e => e.Name.LocalName == "name")?.Value.Trim() ?? "";
            foreach (var g in pm.Descendants().Where(e => e.Name.LocalName is "Point" or "LineString" or "Polygon"))
            {
                var txt = g.Descendants().FirstOrDefault(e => e.Name.LocalName == "coordinates")?.Value;
                if (txt == null) continue;
                var pts = txt.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(c => c.Split(',')).Select(c => new[] { D(c[0]), D(c[1]) }).ToArray();
                if (pts.Length == 0) continue;
                Guard(result.Count, points += pts.Length);
                result.Add(new(name, g.Name.LocalName, pts));
            }
        }
        return result;
    }

    static async Task<List<GeoFeature>> GeoJson(Stream s, string? crs)
    {
        using var doc = await JsonDocument.ParseAsync(s);
        var root = doc.RootElement;
        // المعيار RFC 7946 يفرض WGS84، لكن ملفات GIS القديمة تصرح بنظام آخر في العنصر crs
        if (root.TryGetProperty("crs", out var c) && c.ValueKind == JsonValueKind.Object && c.GetProperty("properties").TryGetProperty("name", out var nm))
        {
            var n = nm.GetString() ?? "";
            crs = n.Contains("CRS84") ? "EPSG:4326" : "EPSG:" + n.Split(':').Last();
            if (!Crs.IsSupported(crs)) throw AppException.Invalid($"نظام الإحداثيات في الملف ({n}) غير مدعوم للعرض");
        }
        crs = string.IsNullOrEmpty(crs) ? "EPSG:4326" : crs;
        var result = new List<GeoFeature>();
        var points = 0;
        double[] P(JsonElement e) => Project(crs, e[0].GetDouble(), e[1].GetDouble());
        void Add(string name, string type, IEnumerable<JsonElement> pts)
        {
            var a = pts.Select(P).ToArray();
            Guard(result.Count, points += a.Length);
            result.Add(new(name, type, a));
        }
        void Geometry(string name, JsonElement g)
        {
            if (g.ValueKind != JsonValueKind.Object) return;
            var type = g.GetProperty("type").GetString();
            if (type == "GeometryCollection") { foreach (var x in g.GetProperty("geometries").EnumerateArray()) Geometry(name, x); return; }
            var co = g.GetProperty("coordinates");
            switch (type)
            {
                case "Point": Add(name, "Point", [co]); break;
                case "MultiPoint": foreach (var p in co.EnumerateArray()) Add(name, "Point", [p]); break;
                case "LineString": Add(name, "LineString", co.EnumerateArray()); break;
                case "MultiLineString": foreach (var l in co.EnumerateArray()) Add(name, "LineString", l.EnumerateArray()); break;
                case "Polygon": Add(name, "Polygon", co[0].EnumerateArray()); break;
                case "MultiPolygon": foreach (var p in co.EnumerateArray()) Add(name, "Polygon", p[0].EnumerateArray()); break;
            }
        }
        void Feature(JsonElement f)
        {
            var name = "";
            if (f.TryGetProperty("properties", out var p) && p.ValueKind == JsonValueKind.Object)
                foreach (var k in new[] { "name", "Name", "NAME", "الاسم", "label" })
                    if (p.TryGetProperty(k, out var v)) { name = v.ToString(); break; }
            Geometry(name, f.GetProperty("geometry"));
        }
        switch (root.GetProperty("type").GetString())
        {
            case "FeatureCollection": foreach (var f in root.GetProperty("features").EnumerateArray()) Feature(f); break;
            case "Feature": Feature(root); break;
            default: Geometry("", root); break;
        }
        return result;
    }

    static List<GeoFeature> Csv(Stream s, string? crs)
    {
        if (string.IsNullOrEmpty(crs)) throw new AppException(400, "crs_required", "ملف CSV لا يصرح بنظام الإحداثيات؛ حددوه قبل العرض");
        using var r = new StreamReader(s);
        var head = r.ReadLine() ?? throw new FormatException();
        var sep = head.Count(c => c == ';') > head.Count(c => c == ',') ? ';' : head.Contains('\t') ? '\t' : ',';
        var cols = head.Split(sep).Select(c => c.Trim(' ', '"', '\uFEFF').ToLowerInvariant()).ToArray();
        int Find(params string[] names) => Array.FindIndex(cols, names.Contains);
        int x = Find("x", "lon", "long", "longitude", "easting", "east", "e", "خط الطول", "شرقي", "الشرقيات"), y = Find("y", "lat", "latitude", "northing", "north", "n", "خط العرض", "شمالي", "الشماليات"),
            n = Find("name", "label", "point", "id", "الاسم", "النقطة");
        if (x < 0 || y < 0) throw AppException.Invalid("يجب أن يحتوي ملف CSV على عمودين باسم X وY أو Longitude وLatitude أو Easting وNorthing");
        var result = new List<GeoFeature>();
        while (r.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var f = line.Split(sep).Select(c => c.Trim(' ', '"')).ToArray();
            Guard(result.Count, result.Count);
            result.Add(new(n >= 0 ? f[n] : $"نقطة {result.Count + 1}", "Point", [Project(crs, D(f[x]), D(f[y]))]));
        }
        return result;
    }

    static double[] Project(string crs, double x, double y) =>
        Convert(crs, x, y) is ({ } lat, { } lon) ? [lon, lat] : throw AppException.Invalid("لا يمكن عرض نظام إحداثيات غير معروف على الخريطة");

    static double D(string s) => double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
    static void Guard(int features, int points) { if (features >= MaxFeatures || points > MaxPoints) throw AppException.Invalid("الملف يحتوي على عناصر أكثر مما يمكن عرضه (5000 عنصر)"); }

    // ───── خرائط الأساس المحلية ─────

    /// <summary>الخرائط المتاحة: ملفات MBTiles أو مجلدات z/x/y داخل مجلد maps على الخادم.</summary>
    public IEnumerable<object> Maps()
    {
        var dir = options.Sub("maps");
        foreach (var f in Directory.GetFiles(dir, "*.mbtiles"))
        {
            var meta = new Dictionary<string, string>();
            try
            {
                using var c = OpenTiles(f);
                using var cmd = c.CreateCommand();
                cmd.CommandText = "SELECT name, value FROM metadata";
                using var r = cmd.ExecuteReader();
                while (r.Read()) meta[r.GetString(0)] = r.GetValue(1)?.ToString() ?? "";
            }
            catch (SqliteException) { continue; }
            if (meta.GetValueOrDefault("format") is "pbf") continue; // الخرائط النقطية فقط
            yield return new { Id = Path.GetFileName(f), Name = meta.GetValueOrDefault("name", Path.GetFileNameWithoutExtension(f)), MinZoom = I(meta, "minzoom", 0), MaxZoom = I(meta, "maxzoom", 18) };
        }
        foreach (var d in Directory.GetDirectories(dir))
        {
            var z = Directory.GetDirectories(d).Select(Path.GetFileName).Where(n => int.TryParse(n, out _)).Select(n => int.Parse(n!)).ToList();
            if (z.Count > 0) yield return new { Id = Path.GetFileName(d), Name = Path.GetFileName(d), MinZoom = z.Min(), MaxZoom = z.Max() };
        }
        static int I(Dictionary<string, string> m, string k, int d) => m.TryGetValue(k, out var v) && int.TryParse(v, out var n) ? n : d;
    }

    static SqliteConnection OpenTiles(string f)
    {
        var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = f, Mode = SqliteOpenMode.ReadOnly }.ToString());
        c.Open();
        return c;
    }

    public byte[]? Tile(string map, int z, int x, int y)
    {
        if (map != Path.GetFileName(map) || map.StartsWith('.')) return null;
        var p = Path.Combine(options.Sub("maps"), map);
        if (map.EndsWith(".mbtiles") && File.Exists(p))
        {
            using var c = OpenTiles(p);
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT tile_data FROM tiles WHERE zoom_level=$z AND tile_column=$x AND tile_row=$y";
            cmd.Parameters.AddWithValue("$z", z);
            cmd.Parameters.AddWithValue("$x", x);
            cmd.Parameters.AddWithValue("$y", (1L << z) - 1 - y); // ترقيم TMS المقلوب في MBTiles
            return cmd.ExecuteScalar() as byte[];
        }
        foreach (var e in new[] { "png", "jpg", "jpeg", "webp" })
        {
            var f = Path.Combine(p, $"{z}", $"{x}", $"{y}.{e}");
            if (File.Exists(f)) return File.ReadAllBytes(f);
        }
        return null;
    }
}
