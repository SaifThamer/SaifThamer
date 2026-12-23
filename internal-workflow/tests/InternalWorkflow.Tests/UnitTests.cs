using InternalWorkflow.Domain;
using InternalWorkflow.Infrastructure;
using InternalWorkflow.Shared;

namespace InternalWorkflow.Tests;

public class UnitTests
{
    static WorkTask T(WorkTaskStatus s, int step = 1) => new() { Status = s, StepOrder = step };

    [Theory]
    [InlineData(TransactionStatus.New)]
    [InlineData(TransactionStatus.New, WorkTaskStatus.Cancelled)]
    [InlineData(TransactionStatus.Sent, WorkTaskStatus.Sent, WorkTaskStatus.Waiting)]
    [InlineData(TransactionStatus.Received, WorkTaskStatus.Received, WorkTaskStatus.Sent)]
    [InlineData(TransactionStatus.InProgress, WorkTaskStatus.InProgress, WorkTaskStatus.Accepted)]
    [InlineData(TransactionStatus.WaitingDepartment, WorkTaskStatus.Accepted, WorkTaskStatus.Sent)]
    [InlineData(TransactionStatus.WaitingDepartment, WorkTaskStatus.Submitted)]
    [InlineData(TransactionStatus.NeedsCompletion, WorkTaskStatus.Returned, WorkTaskStatus.InProgress)]
    [InlineData(TransactionStatus.NeedsCompletion, WorkTaskStatus.Rejected, WorkTaskStatus.Accepted)]
    [InlineData(TransactionStatus.Completed, WorkTaskStatus.Accepted, WorkTaskStatus.Cancelled)]
    public void Status_follows_tasks(TransactionStatus expected, params WorkTaskStatus[] tasks) => Assert.Equal(expected, WorkflowRules.DeriveStatus(tasks.Select(s => T(s))));

    [Fact]
    public void Steps_release_in_order_and_a_rejection_holds_the_run()
    {
        WorkTask a = T(WorkTaskStatus.Waiting), b = T(WorkTaskStatus.Waiting), c = T(WorkTaskStatus.Waiting, 2);
        Assert.Equal([a, b], WorkflowRules.NextToRelease([c, a, b]));
        a.Status = WorkTaskStatus.Accepted; b.Status = WorkTaskStatus.Rejected;
        Assert.Empty(WorkflowRules.NextToRelease([a, b, c]));
        b.Status = WorkTaskStatus.Cancelled;
        Assert.Equal([c], WorkflowRules.NextToRelease([a, b, c]));
    }

    [Fact]
    public void Finished_tasks_never_move() => Assert.All(Enum.GetValues<WorkTaskStatus>(), s => Assert.False(WorkflowRules.CanMove(WorkTaskStatus.Accepted, s) || WorkflowRules.CanMove(WorkTaskStatus.Cancelled, s)));

    [Fact]
    public void Arabic_spelling_variants_are_equal()
    {
        Assert.Equal(ArabicText.Normalize("إحالة أعمال الدائرة"), ArabicText.Normalize("احاله اعمال الدائره"));
        Assert.Equal("محمد 123", ArabicText.Normalize("مُحَمَّد ١٢٣"));
    }

    [Fact]
    public void Update_signature_covers_version_and_content()
    {
        var (priv, pub) = UpdateSignature.CreateKeys();
        var sig = UpdateSignature.Sign(priv, "1.2.0", "AB");
        Assert.True(UpdateSignature.Verify(pub, "1.2.0", "ab", sig));
        Assert.False(UpdateSignature.Verify(pub, "1.3.0", "AB", sig));
        Assert.False(UpdateSignature.Verify(pub, "1.2.0", "AC", sig));
        Assert.False(UpdateSignature.Verify(UpdateSignature.CreateKeys().PublicPem, "1.2.0", "AB", sig));
    }

    [Fact]
    public void Mixed_text_is_laid_out_in_reading_order()
    {
        var runs = PdfReport.Runs("خارطة GIS 2026 جديدة", true);
        Assert.Equal([" جديدة", "GIS 2026", "خارطة "], runs.Select(r => r.Text));
        Assert.Equal([true, false, true], runs.Select(r => r.Rtl));
        Assert.Equal([("2026-000001", false)], PdfReport.Runs("2026-000001", true));
    }

    [Fact]
    public void Shapefile_needs_all_parts()
    {
        Assert.Equal([".dbf"], Shapefile.MissingParts(["roads.shp", "roads.SHX"]));
        Assert.Equal([".dbf"], Shapefile.MissingParts(["roads.shp", "roads.shx", "other.dbf"]));
        Assert.Empty(Shapefile.MissingParts(["roads.shp", "roads.shx", "roads.dbf"]));
    }

    [Fact]
    public void Every_default_role_permission_exists() => Assert.All(Permissions.DefaultRoles.SelectMany(r => r.Permissions), p => Assert.Contains(p, Permissions.All));
}
