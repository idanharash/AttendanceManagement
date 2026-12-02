using Attendance.Application.Common;
using Attendance.Application.Employees;
using Attendance.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using EfUserStore = Microsoft.AspNetCore.Identity.EntityFrameworkCore.UserStore<
    Attendance.Infrastructure.Identity.AppUser,
    Microsoft.AspNetCore.Identity.IdentityRole<System.Guid>,
    Attendance.Infrastructure.Persistence.AttendanceDbContext,
    System.Guid,
    Microsoft.AspNetCore.Identity.IdentityUserClaim<System.Guid>,
    Microsoft.AspNetCore.Identity.IdentityUserRole<System.Guid>,
    Microsoft.AspNetCore.Identity.IdentityUserLogin<System.Guid>,
    Microsoft.AspNetCore.Identity.IdentityUserToken<System.Guid>,
    Microsoft.AspNetCore.Identity.IdentityRoleClaim<System.Guid>,
    Microsoft.AspNetCore.Identity.IdentityUserPasskey<System.Guid>>;

namespace Attendance.Infrastructure.Identity;

internal sealed class UserAccountService(UserManager<AppUser> userManager, IUserStore<AppUser> userStore, AttendanceDbContext db)
    : IUserAccountService
{
    public static readonly Error EmailInUse = Error.Conflict("email_in_use", "This email address is already in use.");

    // Identity's own unique indexes on AspNetUsers.
    private const string EmailIndex = "EmailIndex";
    private const string UserNameIndex = "UserNameIndex";

    public async Task<Result<Guid>> CreateEmployeeAsync(
        Guid tenantId, string email, string fullName, string password, CancellationToken cancellationToken)
    {
        var user = new AppUser
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            UserName = email,
            Email = email,
            FullName = fullName,
            IsActive = true,
        };

        // Atomic: Identity validates, hashes and stages the user without saving; the store stages the role row;
        // then ONE SaveChanges writes both rows in a single database transaction.
        // (An explicit transaction around Identity's two separate saves deadlocked under concurrent duplicates:
        // Identity re-reads the email and user-name indexes between the saves while holding the first insert's locks.
        // UserManager.AddToRoleAsync is not used because it also Updates the user, turning the staged INSERT into an UPDATE.)
        var store = EntityFrameworkStore();
        store.AutoSaveChanges = false;
        try
        {
            var created = await userManager.CreateAsync(user, password);
            if (!created.Succeeded)
                return ToError(created);

            await store.AddToRoleAsync(user, userManager.NormalizeName(AppRoles.Employee), cancellationToken);

            await db.SaveChangesAsync(cancellationToken);
            return user.Id;
        }
        catch (DbUpdateException ex) when (SqlServerErrors.IsUniqueViolation(ex, EmailIndex) || SqlServerErrors.IsUniqueViolation(ex, UserNameIndex))
        {
            // A concurrent request saved the same email after Identity's duplicate check passed for both.
            // The unique index is the real guard; nothing of this request was written.
            return EmailInUse;
        }
        finally
        {
            store.AutoSaveChanges = true;
            db.ChangeTracker.Clear(); // never leave a half-staged user for a later save in this scope
        }
    }

    public async Task<Result> DeactivateAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await userManager.FindByIdAsync(userId.ToString())
            ?? throw new InvalidOperationException("The user to deactivate does not exist.");

        user.IsActive = false;
        // Changes the security stamp and saves IsActive in the same update; existing sessions stop at their next check.
        var updated = await userManager.UpdateSecurityStampAsync(user);
        if (updated.Succeeded)
            return Result.Success();

        if (updated.Errors.Any(e => e.Code == nameof(IdentityErrorDescriber.ConcurrencyFailure)))
            return Error.Conflict("concurrent_update", "The employee was changed by another request. Try again.");

        throw new InvalidOperationException($"Deactivation failed: {string.Join(", ", updated.Errors.Select(e => e.Code))}.");
    }

    private EfUserStore EntityFrameworkStore() =>
        userStore as EfUserStore
        ?? throw new InvalidOperationException("Identity must use the Entity Framework user store on AttendanceDbContext.");

    private static Error ToError(IdentityResult result)
    {
        var codes = result.Errors.Select(e => e.Code).ToHashSet();
        if (codes.Contains(nameof(IdentityErrorDescriber.DuplicateEmail)) || codes.Contains(nameof(IdentityErrorDescriber.DuplicateUserName)))
            return EmailInUse;

        var details = result.Errors
            .GroupBy(e => e.Code.StartsWith("Password", StringComparison.Ordinal) ? "password" : "email")
            .ToDictionary(g => g.Key, g => g.Select(e => e.Description).ToArray());
        return Error.Validation("invalid_account", "The account details are not valid.", details);
    }
}
