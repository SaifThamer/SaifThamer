using InternalWorkflow.Contracts;
using InternalWorkflow.Domain;
using InternalWorkflow.Shared;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace InternalWorkflow.Application;

public sealed class OrganizationService(IAppDb db, UnitOfWork uow, IActorAccessor actor)
{
    public async Task<IReadOnlyList<DepartmentDto>> TreeAsync() =>
        await db.Departments.AsNoTracking().OrderBy(d => d.Name).Select(d => new DepartmentDto(d.Id, d.Code, d.Name, d.NameEn, d.ManagerId, d.Manager!.FullName, d.IsActive,
            d.Sections.OrderBy(s => s.Name).Select(s => new SectionDto(s.Id, s.DepartmentId, s.Name, s.NameEn, s.ManagerId, s.Manager!.FullName, s.IsActive)).ToList(),
            d.Rooms.OrderBy(r => r.Name).Select(r => new RoomDto(r.Id, r.DepartmentId, r.SectionId, r.Name, r.IsActive)).ToList())).AsSplitQuery().ToListAsync();

    public Task<Guid> SaveDepartmentAsync(Guid? id, SaveDepartment r) => uow.RunAsync(null, async () =>
    {
        actor.Current.Demand(Permissions.AdminOrganization);
        var code = Check.Text(r.Code, "code", 20).ToUpperInvariant();
        // The code becomes a folder name in the file store.
        if (!code.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) throw AppException.Invalid("invalid_code", "Use Latin letters, digits, '-' or '_' for the code.");
        if (await db.Departments.AnyAsync(d => d.Id != id && d.Code == code)) throw AppException.Conflict("duplicate", "This code is already used.");
        var d = id is null ? new Department() : await db.Departments.FindAsync(id) ?? throw AppException.NotFound();
        if (id is null) db.Departments.Add(d);
        if (id is not null && d.IsActive && !r.IsActive) await RequireNoOpenWorkAsync(t => t.ToDepartmentId == id);
        (d.Code, d.Name, d.NameEn, d.ManagerId, d.IsActive) = (code, Check.Text(r.Name, "name", 200), Check.Optional(r.NameEn, "nameEn", 200), r.ManagerId, r.IsActive);
        uow.Audit(id is null ? "department.create" : "department.edit", details: d.Name + (d.IsActive ? "" : " (inactive)"));
        return d.Id;
    });

    public Task<Guid> SaveSectionAsync(Guid? id, SaveSection r) => uow.RunAsync(null, async () =>
    {
        actor.Current.Demand(Permissions.AdminOrganization);
        if (!await db.Departments.AnyAsync(d => d.Id == r.DepartmentId)) throw AppException.NotFound("Department");
        var s = id is null ? new Section { DepartmentId = r.DepartmentId } : await db.Sections.FindAsync(id) ?? throw AppException.NotFound();
        if (id is null) db.Sections.Add(s);
        else if (s.DepartmentId != r.DepartmentId) throw AppException.Invalid("section_move", "A section cannot be moved; create it in the other department.");
        if (id is not null && s.IsActive && !r.IsActive) await RequireNoOpenWorkAsync(t => t.ToSectionId == id);
        (s.Name, s.NameEn, s.ManagerId, s.IsActive) = (Check.Text(r.Name, "name", 200), Check.Optional(r.NameEn, "nameEn", 200), r.ManagerId, r.IsActive);
        uow.Audit(id is null ? "section.create" : "section.edit", details: s.Name + (s.IsActive ? "" : " (inactive)"));
        return s.Id;
    });

    public Task<Guid> SaveRoomAsync(Guid? id, SaveRoom r) => uow.RunAsync(null, async () =>
    {
        actor.Current.Demand(Permissions.AdminOrganization);
        if (!await db.Departments.AnyAsync(d => d.Id == r.DepartmentId)) throw AppException.NotFound("Department");
        if (r.SectionId is not null && !await db.Sections.AnyAsync(s => s.Id == r.SectionId && s.DepartmentId == r.DepartmentId)) throw AppException.NotFound("Section");
        var room = id is null ? new Room() : await db.Rooms.FindAsync(id) ?? throw AppException.NotFound();
        if (id is null) db.Rooms.Add(room);
        (room.DepartmentId, room.SectionId, room.Name, room.IsActive) = (r.DepartmentId, r.SectionId, Check.Text(r.Name, "name", 200), r.IsActive);
        uow.Audit(id is null ? "room.create" : "room.edit", details: room.Name);
        return room.Id;
    });

    /// <summary>Deletes a unit nothing refers to. Anything with history can only be deactivated.</summary>
    public Task DeleteAsync(string kind, Guid id) => uow.RunAsync(null, async () =>
    {
        actor.Current.Demand(Permissions.AdminOrganization);
        object entity = kind switch
        {
            "departments" => await db.Departments.FindAsync(id) ?? throw AppException.NotFound(),
            "sections" => await db.Sections.FindAsync(id) ?? throw AppException.NotFound(),
            _ => await db.Rooms.FindAsync(id) ?? throw AppException.NotFound()
        };
        uow.Audit("organization.delete", details: $"{kind}: {entity.GetType().GetProperty("Name")!.GetValue(entity)}");
        switch (entity) { case Department d: db.Departments.Remove(d); break; case Section s: db.Sections.Remove(s); break; case Room r: db.Rooms.Remove(r); break; }
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateException) { throw AppException.Conflict("in_use", "This unit has users or records. Deactivate it instead."); }
    });

    async Task RequireNoOpenWorkAsync(System.Linq.Expressions.Expression<Func<WorkTask, bool>> filter)
    {
        if (await db.Tasks.Where(filter).AnyAsync(t => t.Status != WorkTaskStatus.Accepted && t.Status != WorkTaskStatus.Cancelled && !t.Transaction.IsDeleted))
            throw AppException.Conflict("open_tasks", "This unit still has open tasks.");
    }
}

public sealed class UserService(IAppDb db, UnitOfWork uow, IActorAccessor actor, AuthService auth, IPasswordHasher<User> hasher, IRealtime realtime)
{
    public async Task<IReadOnlyList<ContactDto>> DirectoryAsync()
    {
        var online = realtime.OnlineUsers;
        var users = await db.Users.AsNoTracking().Where(u => u.IsActive).OrderBy(u => u.FullName)
            .Select(u => new { u.Id, u.FullName, u.JobTitle, u.Phone, u.DepartmentId, Dept = u.Department!.Name, u.SectionId, Sect = u.Section!.Name, Photo = db.UserPhotos.Where(p => p.UserId == u.Id).Select(p => p.Data).FirstOrDefault() }).ToListAsync();
        return users.Select(u => new ContactDto(u.Id, u.FullName, u.JobTitle, u.Phone, u.DepartmentId, u.Dept, u.SectionId, u.Sect, online.Contains(u.Id), u.Photo)).ToList();
    }

    /// <summary>People change only their own picture. The programs of the others decode it, so only a small JPEG is accepted.</summary>
    public async Task SavePhotoAsync(SavePhoto r)
    {
        var id = actor.Current.Id;
        if (r.Data is { } d && (d.Length is < 4 or > SavePhoto.MaxBytes || !d.AsSpan(0, 3).SequenceEqual((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF])))
            throw AppException.Invalid("bad_photo", "The picture must be a JPEG of at most 64 KB.");
        var photo = await db.UserPhotos.FindAsync(id);
        await uow.RunAsync(null, () =>
        {
            if (r.Data is null) { if (photo is not null) db.UserPhotos.Remove(photo); }
            else if (photo is null) db.UserPhotos.Add(new UserPhoto { UserId = id, Data = r.Data });
            else photo.Data = r.Data;
            uow.Audit("user.photo");
            return Task.CompletedTask;
        });
    }

    public async Task<IReadOnlyList<UserDto>> ListAsync()
    {
        actor.Current.Demand(Permissions.AdminUsers);
        var now = uow.Now;
        return await db.Users.AsNoTracking().OrderBy(u => u.FullName).Select(u => new UserDto(u.Id, u.UserName, u.FullName, u.JobTitle, u.Phone, u.DepartmentId, u.Department!.Name,
            u.SectionId, u.Section!.Name, u.IsActive, u.LockedUntil > now, u.LastLoginAt, u.Roles.Select(r => new Ref(r.RoleId, r.Role.Name)).ToList())).ToListAsync();
    }

    public async Task<Guid> SaveAsync(Guid? id, SaveUser r)
    {
        var a = actor.Current;
        a.Demand(Permissions.AdminUsers);
        var revoke = false;
        var result = await uow.RunAsync(null, async () =>
        {
            // Serialises role changes so two administrators cannot demote each other at the same moment.
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(4780001)");
            var user = id is null ? new User { CreatedAt = uow.Now } : await db.Users.Include(u => u.Roles).ThenInclude(x => x.Role).FirstOrDefaultAsync(u => u.Id == id) ?? throw AppException.NotFound("User");
            var name = Check.Text(r.UserName, "userName", 50);
            if (!name.All(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_')) throw AppException.Invalid("invalid_username", "Use letters, digits, '.', '-' or '_' for the user name.");
            var normalized = AuthService.NormalizeName(name);
            if (await db.Users.AnyAsync(u => u.Id != id && u.NormalizedUserName == normalized)) throw AppException.Conflict("duplicate", "This user name is already used.");
            if (r.SectionId is not null && !await db.Sections.AnyAsync(s => s.Id == r.SectionId && s.DepartmentId == r.DepartmentId)) throw AppException.Invalid("section_mismatch", "The section does not belong to the department.");
            await RequireMayManageAsync(user);

            var wanted = r.RoleIds.Distinct().ToHashSet();
            var current = user.Roles.Select(x => x.RoleId).ToHashSet();
            if (!wanted.SetEquals(current))
            {
                a.Demand(Permissions.AdminPermissions);
                var roles = await db.Roles.Where(x => wanted.Contains(x.Id)).ToListAsync();
                if (roles.Count != wanted.Count) throw AppException.NotFound("Role");
                if (roles.Any(x => x.IsSystem) && !await IsAdministratorAsync(a.Id)) throw AppException.Forbidden("Only a system administrator can grant that role.");
                user.Roles.RemoveAll(x => !wanted.Contains(x.RoleId));
                foreach (var role in roles.Where(x => !current.Contains(x.Id))) user.Roles.Add(new UserRole { UserId = user.Id, RoleId = role.Id });
                uow.Audit("user.roles", details: $"{name}: {string.Join(", ", roles.Select(x => x.Name))}");
            }
            revoke = id is not null && (user.IsActive && !r.IsActive);
            (user.UserName, user.NormalizedUserName, user.FullName, user.JobTitle, user.Phone, user.DepartmentId, user.SectionId, user.IsActive) =
                (name, normalized, Check.Text(r.FullName, "fullName", 200), Check.Optional(r.JobTitle, "jobTitle", 200), Check.Optional(r.Phone, "phone", 50), r.DepartmentId, r.SectionId, r.IsActive);
            if (id is null)
            {
                await auth.ValidatePasswordAsync(r.Password, name);
                user.PasswordHash = hasher.HashPassword(user, r.Password!);
                user.MustChangePassword = true;
                db.Users.Add(user);
            }
            uow.Audit(id is null ? "user.create" : "user.edit", details: name + (user.IsActive ? "" : " (inactive)"));
            await db.SaveChangesAsync();
            await RequireAnAdministratorAsync();
            return user.Id;
        });
        if (revoke) await auth.RevokeAsync(result);
        return result;
    }

    public async Task ResetPasswordAsync(Guid id, string password)
    {
        actor.Current.Demand(Permissions.AdminUsers);
        await uow.RunAsync(null, async () =>
        {
            var user = await db.Users.FindAsync(id) ?? throw AppException.NotFound("User");
            await RequireMayManageAsync(user);
            await auth.ValidatePasswordAsync(password, user.UserName);
            user.PasswordHash = hasher.HashPassword(user, password);
            (user.MustChangePassword, user.FailedLogins, user.LockedUntil) = (true, 0, null);
            uow.Audit("user.password.reset", details: user.UserName);
        });
        await auth.RevokeAsync(id);
    }

    // --- roles and overrides ---
    public async Task<IReadOnlyList<RoleDto>> RolesAsync()
    {
        if (!actor.Current.Has(Permissions.AdminUsers)) actor.Current.Demand(Permissions.AdminPermissions);
        var roles = await db.Roles.AsNoTracking().Include(r => r.Permissions).OrderByDescending(r => r.IsSystem).ThenBy(r => r.Name).ToListAsync();
        return roles.Select(r => new RoleDto(r.Id, r.Name, r.NameAr, r.IsSystem, r.IsSystem ? Permissions.All : [.. r.Permissions.Select(p => p.PermissionCode)])).ToList();
    }

    public Task<Guid> SaveRoleAsync(Guid? id, SaveRole r) => uow.RunAsync(null, async () =>
    {
        RequireMayGrant(r.Permissions);
        var role = id is null ? new Role() : await db.Roles.Include(x => x.Permissions).FirstOrDefaultAsync(x => x.Id == id) ?? throw AppException.NotFound("Role");
        if (role.IsSystem) throw AppException.Forbidden("The system administrator role cannot be changed.");
        if (id is null) db.Roles.Add(role);
        role.Name = Check.Text(r.Name, "name", 100); role.NameAr = Check.Text(r.NameAr, "nameAr", 100);
        var wanted = r.Permissions.ToHashSet();
        role.Permissions.RemoveAll(p => !wanted.Contains(p.PermissionCode));
        foreach (var code in wanted.Except(role.Permissions.Select(p => p.PermissionCode)).ToList()) role.Permissions.Add(new RolePermission { RoleId = role.Id, PermissionCode = code });
        uow.Audit("role.save", details: $"{role.Name}: {string.Join(", ", wanted.Order())}");
        return role.Id;
    });

    public Task DeleteRoleAsync(Guid id) => uow.RunAsync(null, async () =>
    {
        actor.Current.Demand(Permissions.AdminPermissions);
        var role = await db.Roles.FindAsync(id) ?? throw AppException.NotFound("Role");
        if (role.IsSystem) throw AppException.Forbidden("The system administrator role cannot be deleted.");
        if (await db.UserRoles.AnyAsync(u => u.RoleId == id)) throw AppException.Conflict("in_use", "This role is still assigned to users.");
        db.Roles.Remove(role);
        uow.Audit("role.delete", details: role.Name);
    });

    public async Task<IReadOnlyList<OverrideDto>> OverridesAsync(Guid? departmentId, Guid? userId)
    {
        actor.Current.Demand(Permissions.AdminPermissions);
        return await db.PermissionOverrides.Where(o => userId != null ? o.UserId == userId : o.DepartmentId == departmentId)
            .Select(o => new OverrideDto(o.PermissionCode, o.Allowed)).ToListAsync();
    }

    public Task SaveOverridesAsync(Guid? departmentId, Guid? userId, OverrideDto[] list) => uow.RunAsync(null, async () =>
    {
        RequireMayGrant(list.Select(o => o.Permission));
        var target = userId is not null
            ? (await db.Users.FindAsync(userId) ?? throw AppException.NotFound("User")).UserName
            : (await db.Departments.FindAsync(departmentId) ?? throw AppException.NotFound("Department")).Name;
        db.PermissionOverrides.RemoveRange(await db.PermissionOverrides.Where(o => userId != null ? o.UserId == userId : o.DepartmentId == departmentId).ToListAsync());
        foreach (var o in list.DistinctBy(o => o.Permission))
            db.PermissionOverrides.Add(new PermissionOverride { UserId = userId, DepartmentId = userId is null ? departmentId : null, PermissionCode = o.Permission, Allowed = o.Allowed });
        uow.Audit("permissions.override", details: $"{target}: {string.Join(", ", list.Select(o => (o.Allowed ? "+" : "-") + o.Permission))}");
    });

    /// <summary>Nobody can hand out a permission they do not hold themselves.</summary>
    void RequireMayGrant(IEnumerable<string> codes)
    {
        var a = actor.Current;
        a.Demand(Permissions.AdminPermissions);
        foreach (var code in codes)
        {
            if (!Permissions.All.Contains(code)) throw AppException.Invalid("unknown_permission", $"Unknown permission '{code}'.");
            if (!a.Has(code)) throw AppException.Forbidden($"You cannot manage a permission you do not have: {code}.");
        }
    }

    Task<bool> IsAdministratorAsync(Guid id) => db.UserRoles.AnyAsync(r => r.UserId == id && r.Role.IsSystem);
    async Task RequireMayManageAsync(User target)
    {
        if (await IsAdministratorAsync(target.Id) && !await IsAdministratorAsync(actor.Current.Id)) throw AppException.Forbidden("Only a system administrator can manage this account.");
    }
    async Task RequireAnAdministratorAsync()
    {
        if (!await db.Users.AnyAsync(u => u.IsActive && u.Roles.Any(r => r.Role.IsSystem))) throw AppException.Conflict("last_admin", "At least one active system administrator is required.");
    }
}
