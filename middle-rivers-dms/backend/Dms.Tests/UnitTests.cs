using Dms.Core;
using Dms.Services;

namespace Dms.Tests;

public class UnitTests
{
    [Theory]
    [InlineData("إحالةُ الكتابِ رقم ١٢٣", "احاله الكتاب رقم 123")]
    [InlineData("  مــديرية   الري ", "مديريه الري")]
    [InlineData("مستشفى", "مستشفي")]
    public void Arabic_text_is_normalized_for_search(string input, string expected) => Assert.Equal(expected, ArabicText.Normalize(input));

    // القيم المرجعية محسوبة بمكتبة PROJ
    [Theory]
    [InlineData("EPSG:32638", 440000, 3680000, 33.25732881, 44.35583961)]
    [InlineData("EPSG:3392", 440000, 3680000, 33.25982560, 44.35273290)]
    [InlineData("EPSG:4326", 44.42, 32.48, 32.48, 44.42)]
    public void Coordinates_convert_to_wgs84(string crs, double x, double y, double lat, double lon)
    {
        var r = Crs.ToWgs84(crs, x, y)!.Value;
        Assert.InRange(Math.Abs(r.Lat - lat), 0, 1e-6);
        Assert.InRange(Math.Abs(r.Lon - lon), 0, 1e-6);
    }

    // القيم المرجعية من مكتبة PROJ
    [Theory]
    [InlineData("EPSG:32638", 446208.793, 3594019.206)]
    [InlineData("EPSG:3392", 446496.452, 3593740.669)]
    [InlineData("EPSG:4326", 44.4275, 32.4821)]
    public void Wgs84_projects_back_to_known_values(string crs, double x, double y)
    {
        var r = Crs.FromWgs84(crs, 32.4821, 44.4275)!.Value;
        Assert.Equal(x, r.X, 0.05);
        Assert.Equal(y, r.Y, 0.05);
    }

    [Fact]
    public void Unknown_crs_is_kept_but_never_assumed_wgs84() => Assert.Null(Crs.ToWgs84(Crs.Unknown, 44, 32));

    [Fact]
    public void Utm_out_of_range_is_rejected() => Assert.Throws<ArgumentOutOfRangeException>(() => Crs.ToWgs84("EPSG:32638", 44.4, 32.5));

    [Theory]
    [InlineData(TxStatus.New, TxStatus.New)]
    [InlineData(TxStatus.New, TxStatus.AwaitingReferral, RecipientStatus.Cancelled)]
    [InlineData(TxStatus.New, TxStatus.AwaitingReceipt, RecipientStatus.Sent, RecipientStatus.Completed)]
    [InlineData(TxStatus.New, TxStatus.InProgress, RecipientStatus.Sent, RecipientStatus.InProgress)]
    [InlineData(TxStatus.New, TxStatus.AwaitingInfo, RecipientStatus.InProgress, RecipientStatus.InfoRequested)]
    [InlineData(TxStatus.New, TxStatus.Returned, RecipientStatus.Rejected, RecipientStatus.InProgress)]
    [InlineData(TxStatus.New, TxStatus.Referred, RecipientStatus.Received, RecipientStatus.Queued)]
    [InlineData(TxStatus.New, TxStatus.Answered, RecipientStatus.Completed, RecipientStatus.Cancelled)]
    [InlineData(TxStatus.Completed, TxStatus.Completed, RecipientStatus.Sent)]
    public void Transaction_status_is_derived(TxStatus current, TxStatus expected, params RecipientStatus[] r) => Assert.Equal(expected, Workflow.Derive(current, r));

    [Fact]
    public void Passwords_use_argon2id_and_verify()
    {
        var h = Passwords.Hash("كلمة-سر-1234");
        Assert.StartsWith("$argon2id$v=19$m=19456,t=2,p=1$", h);
        Assert.True(Passwords.Verify("كلمة-سر-1234", h));
        Assert.False(Passwords.Verify("كلمة-سر-1235", h));
        Assert.NotEqual(h, Passwords.Hash("كلمة-سر-1234"));
        for (var i = 0; i < 50; i++) Passwords.CheckPolicy(Passwords.Generate(), "قسم التشغيل");
    }

    [Fact]
    public void Sealed_stream_detects_tampering_truncation_and_wrong_passphrase()
    {
        var data = new byte[2_500_000];
        Random.Shared.NextBytes(data);
        using var ms = new MemoryStream();
        using (var w = new Sealed.Writer(ms, "correct horse battery")) { w.Write(data); w.Complete(); }
        var enc = ms.ToArray();
        byte[] Open(byte[] b, string p) { using var r = new Sealed.Reader(new MemoryStream(b), p); using var o = new MemoryStream(); r.CopyTo(o); return o.ToArray(); }
        Assert.Equal(data, Open(enc, "correct horse battery"));
        Assert.Throws<InvalidDataException>(() => Open(enc, "wrong"));
        Assert.Throws<InvalidDataException>(() => Open(enc[..^100], "correct horse battery"));
        // اقتطاع عند حد كتلة كاملة: يجب ألا يُقبل كملف مكتمل
        Assert.Throws<InvalidDataException>(() => Open(enc[..(22 + 2 * (33 + (1 << 20)))], "correct horse battery"));
        enc[1_000_000] ^= 1;
        Assert.Throws<InvalidDataException>(() => Open(enc, "correct horse battery"));
    }
}
