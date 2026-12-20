using Emplyo.Application.Common.Interfaces;
using Emplyo.Application.Common.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Emplyo.Infrastructure.Identity;
using Emplyo.Infrastructure.Persistence;

namespace Emplyo.Infrastructure.Services;

public class IdentityService : IIdentityService
{
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly RoleManager<IdentityRole> _roleManager;
    private readonly AppDbContext _db;

    public IdentityService(UserManager<ApplicationUser> userManager, RoleManager<IdentityRole> roleManager, AppDbContext db)
    {
        _userManager = userManager;
        _roleManager = roleManager;
        _db = db;
    }

    public async Task<CreateUserResult> CreateUserAsync(string email, string displayName, string password,
        IReadOnlyCollection<string> roles, int? employeeId, CancellationToken ct = default)
    {
        var existing = await _userManager.FindByEmailAsync(email);
        if (existing is not null)
            return new CreateUserResult { Succeeded = false, Errors = new[] { "A user with this email already exists." } };

        var user = new ApplicationUser
        {
            UserName = email,
            Email = email,
            EmailConfirmed = true,
            DisplayName = displayName,
            IsActive = true,
            CreatedAtUtc = DateTime.UtcNow
        };

        var createResult = await _userManager.CreateAsync(user, password);
        if (!createResult.Succeeded)
            return new CreateUserResult { Succeeded = false, Errors = createResult.Errors.Select(e => e.Description).ToList() };

        var assignResult = await _userManager.AddToRolesAsync(user, roles);
        if (!assignResult.Succeeded)
        {
            await _userManager.DeleteAsync(user);
            return new CreateUserResult { Succeeded = false, Errors = assignResult.Errors.Select(e => e.Description).ToList() };
        }

        return new CreateUserResult { Succeeded = true, UserId = user.Id };
    }

    public async Task<AppUserInfo?> FindByIdAsync(string userId, CancellationToken ct = default)
    {
        var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null) return null;
        var mapped = await MapUsersAsync(new[] { user }, ct);
        return mapped.SingleOrDefault();
    }

    public async Task<IReadOnlyList<AppUserInfo>> SearchUsersAsync(string? query, CancellationToken ct = default)
    {
        var usersQuery = _db.Users.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(query))
        {
            var term = query.Trim();
            usersQuery = usersQuery.Where(u =>
                (u.Email != null && u.Email.Contains(term))
                || u.DisplayName.Contains(term));
        }

        var users = await usersQuery.OrderBy(u => u.DisplayName).ToListAsync(ct);
        return await MapUsersAsync(users, ct);
    }

    public async Task<PagedResult<AppUserInfo>> GetPagedAsync(string? search, string? role, int page, int pageSize, CancellationToken ct = default)
    {
        (page, pageSize) = Paging.Normalize(page, pageSize);

        var query = _db.Users.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(u =>
                (u.Email != null && u.Email.Contains(term))
                || u.DisplayName.Contains(term));
        }

        if (!string.IsNullOrWhiteSpace(role))
        {
            var roleName = role.Trim();
            query = query.Where(u =>
                (from ur in _db.UserRoles
                 join r in _db.Roles on ur.RoleId equals r.Id
                 where ur.UserId == u.Id && r.Name == roleName
                 select ur).Any());
        }

        var total = await query.CountAsync(ct);
        var users = await query.OrderBy(u => u.DisplayName).ThenBy(u => u.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync(ct);
        var items = await MapUsersAsync(users, ct);

        return PagedResult<AppUserInfo>.Create(items, page, pageSize, total);
    }

    public async Task<IReadOnlyList<AppUserInfo>> GetUsersInRoleAsync(string role, CancellationToken ct = default)
    {
        var users = await (
            from u in _db.Users.AsNoTracking()
            join ur in _db.UserRoles on u.Id equals ur.UserId
            join r in _db.Roles on ur.RoleId equals r.Id
            where r.Name == role
            orderby u.DisplayName
            select u).ToListAsync(ct);

        return await MapUsersAsync(users.Where(u => u.IsActive).ToList(), ct);
    }

    public async Task<IReadOnlyList<AppUserInfo>> GetActiveUsersInRolesAsync(IEnumerable<string> roles, CancellationToken ct = default)
    {
        var roleNames = roles.Where(r => !string.IsNullOrWhiteSpace(r)).Distinct(StringComparer.Ordinal).ToList();
        if (roleNames.Count == 0) return Array.Empty<AppUserInfo>();

        var users = await (
            from u in _db.Users.AsNoTracking()
            join ur in _db.UserRoles on u.Id equals ur.UserId
            join r in _db.Roles on ur.RoleId equals r.Id
            where roleNames.Contains(r.Name!) && u.IsActive
            orderby u.DisplayName
            select u).Distinct().ToListAsync(ct);

        return await MapUsersAsync(users, ct);
    }

    public async Task SetRolesAsync(string userId, IReadOnlyCollection<string> roles, CancellationToken ct = default)
    {
        var user = await _userManager.FindByIdAsync(userId);
        if (user is null) return;

        var current = await _userManager.GetRolesAsync(user);
        var toRemove = current.Except(roles).ToList();
        var toAdd = roles.Except(current).ToList();

        if (toRemove.Count > 0) await _userManager.RemoveFromRolesAsync(user, toRemove);
        if (toAdd.Count > 0) await _userManager.AddToRolesAsync(user, toAdd);

        if (toRemove.Count > 0 || toAdd.Count > 0)
            await _userManager.UpdateSecurityStampAsync(user);
    }

    public async Task<bool> ResetPasswordAsync(string userId, string newPassword, CancellationToken ct = default)
    {
        var user = await _userManager.FindByIdAsync(userId);
        if (user is null) return false;

        var token = await _userManager.GeneratePasswordResetTokenAsync(user);
        var resetResult = await _userManager.ResetPasswordAsync(user, token, newPassword);
        return resetResult.Succeeded;
    }

    public async Task SetActiveAsync(string userId, bool isActive, CancellationToken ct = default)
    {
        var user = await _userManager.FindByIdAsync(userId);
        if (user is null) return;

        user.IsActive = isActive;
        if (!isActive)
        {
            user.LockoutEnd = DateTimeOffset.MaxValue;
        }
        else
        {
            user.LockoutEnd = null;
            user.LockoutEnabled = true;
        }
        await _userManager.UpdateAsync(user);
        await _userManager.UpdateSecurityStampAsync(user);
    }

    public async Task RefreshSecurityStampAsync(string userId, CancellationToken ct = default)
    {
        var user = await _userManager.FindByIdAsync(userId);
        if (user is not null)
            await _userManager.UpdateSecurityStampAsync(user);
    }

    public async Task<int> CountRecoveryCodesAsync(string userId, CancellationToken ct = default)
    {
        var user = await _userManager.FindByIdAsync(userId);
        if (user is null) return 0;
        // UserManager exposes a non-destructive count of unconsumed recovery codes.
        return await _userManager.CountRecoveryCodesAsync(user);
    }

    public async Task RecordLoginAsync(string userId, CancellationToken ct = default)
    {
        var user = await _userManager.FindByIdAsync(userId);
        if (user is null) return;
        user.LastLoginUtc = DateTime.UtcNow;
        await _userManager.UpdateAsync(user);
    }

    /// <summary>
    /// Maps background-loaded users with two batched queries (roles and linked
    /// employee ids) rather than per-user round trips.
    /// </summary>
    private async Task<IReadOnlyList<AppUserInfo>> MapUsersAsync(IReadOnlyList<ApplicationUser> users, CancellationToken ct)
    {
        if (users.Count == 0) return Array.Empty<AppUserInfo>();

        var ids = users.Select(u => u.Id).ToList();

        var roleRows = await (
            from ur in _db.UserRoles.AsNoTracking()
            join r in _db.Roles.AsNoTracking() on ur.RoleId equals r.Id
            where ids.Contains(ur.UserId)
            select new { ur.UserId, RoleName = r.Name }).ToListAsync(ct);

        var rolesByUser = roleRows
            .GroupBy(x => x.UserId)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<string>)g.Select(x => x.RoleName ?? string.Empty)
                    .OrderBy(n => n, StringComparer.Ordinal).ToList());

        var employeeRows = await _db.Employees.AsNoTracking()
            .Where(e => e.UserId != null && ids.Contains(e.UserId))
            .Select(e => new { e.UserId, e.Id })
            .ToListAsync(ct);
        var employeeByUser = employeeRows
            .GroupBy(e => e.UserId!)
            .ToDictionary(g => g.Key, g => g.First().Id);

        var now = DateTimeOffset.UtcNow;
        return users.Select(user => new AppUserInfo
        {
            Id = user.Id,
            Email = user.Email,
            UserName = user.UserName,
            DisplayName = user.DisplayName,
            IsActive = user.IsActive && (user.LockoutEnd is null || user.LockoutEnd <= now),
            EmployeeId = employeeByUser.TryGetValue(user.Id, out var employeeId) ? employeeId : null,
            LastLoginUtc = user.LastLoginUtc,
            Roles = rolesByUser.TryGetValue(user.Id, out var roles) ? roles : Array.Empty<string>()
        }).ToList();
    }
}
