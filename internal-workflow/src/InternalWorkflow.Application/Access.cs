using InternalWorkflow.Domain;
using InternalWorkflow.Shared;
using Microsoft.EntityFrameworkCore;

namespace InternalWorkflow.Application;

/// <summary>The only place that decides who can see what. Every query for transactions, tasks or files starts here.</summary>
public static class Access
{
    public static IQueryable<Transaction> VisibleTo(this IQueryable<Transaction> q, Actor a)
    {
        Guid me = a.Id, dept = a.DepartmentKey;
        bool all = a.Has(Permissions.TransactionsViewAll), view = a.Has(Permissions.TransactionsView);
        return q.Where(t => !t.IsDeleted && (t.CreatedById == me
            || (view && t.DepartmentId == dept)
            || (t.Status != TransactionStatus.Draft && (all || (view && t.Participants.Any(p => p.UserId == me || (p.DepartmentId != null && p.DepartmentId == dept)))))));
    }

    public static IQueryable<TransactionFile> VisibleTo(this IQueryable<TransactionFile> q, IAppDb db, Actor a)
    {
        Guid me = a.Id, dept = a.DepartmentKey;
        var all = a.Has(Permissions.TransactionsViewAll);
        var visible = db.Transactions.VisibleTo(a).Select(t => t.Id);
        return q.Where(f => !f.IsDeleted && visible.Contains(f.TransactionId) && (!f.IsRestricted || all || f.DepartmentId == dept || f.CreatedById == me
            || f.Grants.Any(g => g.UserId == me || (g.DepartmentId != null && g.DepartmentId == dept))));
    }

    /// <summary>Released tasks only: a department learns about a later sequential step when its turn comes.</summary>
    public static IQueryable<WorkTask> VisibleTo(this IQueryable<WorkTask> q, IAppDb db, Actor a)
    {
        var dept = a.DepartmentKey;
        var all = a.Has(Permissions.TransactionsViewAll);
        var visible = db.Transactions.VisibleTo(a).Select(t => t.Id);
        return q.Where(t => visible.Contains(t.TransactionId) && (all || t.Status != WorkTaskStatus.Waiting || t.FromDepartmentId == dept || t.Transaction.DepartmentId == dept));
    }

    public static async Task<Transaction> LoadAsync(IAppDb db, Actor a, Guid id) =>
        await db.Transactions.VisibleTo(a).Include(t => t.Participants).FirstOrDefaultAsync(t => t.Id == id) ?? throw AppException.NotFound("Transaction");

    /// <summary>May this person change content (files, notes, tasks) in the workspace, as opposed to only reading it?</summary>
    public static bool CanContribute(Actor a, Transaction t) =>
        !t.IsFinal && (t.CreatedById == a.Id || t.DepartmentId == a.DepartmentKey
                       || t.Participants.Any(p => p.CanEdit && (p.UserId == a.Id || (p.DepartmentId != null && p.DepartmentId == a.DepartmentId))));

    public static bool Owns(Actor a, Transaction t) => t.CreatedById == a.Id || t.DepartmentId == a.DepartmentKey;

    public static void DemandOpen(Transaction t)
    {
        if (t.IsFinal) throw AppException.Conflict("transaction_closed", "The transaction is closed or cancelled.");
    }

    public static bool CanEditFile(Actor a, Transaction t, TransactionFile f) =>
        a.Has(Permissions.FilesEdit) && CanContribute(a, t)
        && (!f.IsRestricted || f.CreatedById == a.Id || f.DepartmentId == a.DepartmentKey
            || f.Grants.Any(g => g.CanEdit && (g.UserId == a.Id || (g.DepartmentId != null && g.DepartmentId == a.DepartmentId))));
}
