using LinguaReadApi.Models;
using Microsoft.EntityFrameworkCore;

namespace LinguaReadApi.Data;

internal static class AccountModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<AccountInstallation>(entity =>
        {
            entity.HasKey(x => x.Slot);
            entity.Property(x => x.Slot).ValueGeneratedNever();
            entity.HasIndex(x => x.Id).IsUnique();
            entity.Property(x => x.Mode).HasMaxLength(20);
            entity.Property(x => x.ConversionCheckpoint).HasMaxLength(200);
            entity.ToTable(t =>
            {
                t.HasCheckConstraint("CK_AccountInstallations_Singleton", "\"Slot\" = 1");
                t.HasCheckConstraint("CK_AccountInstallations_Mode", """
                    "Mode" IN ('legacy-owner', 'shared-local', 'online')
                    """);
            });
        });
        model.Entity<AccountAccess>(entity =>
        {
            entity.HasKey(x => x.UserId);
            entity.HasOne<User>().WithOne().HasForeignKey<AccountAccess>(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            entity.Property(x => x.Mode).HasMaxLength(20);
            entity.Property(x => x.Role).HasMaxLength(10);
            entity.Property(x => x.DisplayName).HasMaxLength(254);
            entity.Property(x => x.NormalizedProfileName).HasMaxLength(150);
            entity.HasIndex(x => x.NormalizedProfileName).IsUnique();
            entity.HasIndex(x => x.Role).IsUnique().HasFilter("""
                "Role" = 'operator'
                """);
            entity.ToTable(t => t.HasCheckConstraint("CK_AccountAccess_RoleAndProfileName", """
                ("Mode" = 'shared-local' AND "Role" = 'profile' AND "NormalizedProfileName" IS NOT NULL) OR
                ("Mode" = 'online' AND "Role" IN ('operator', 'learner') AND "NormalizedProfileName" IS NULL)
                """));
        });
        model.Entity<AccountEmailClaim>(entity =>
        {
            entity.HasKey(x => x.AddressKey);
            entity.Property(x => x.AddressKey).HasMaxLength(254);
            entity.Property(x => x.Address).HasMaxLength(254);
            entity.Property(x => x.Purpose).HasMaxLength(20);
            entity.HasIndex(x => new { x.HolderId, x.Purpose }).IsUnique();
            entity.ToTable(t => t.HasCheckConstraint("CK_AccountEmailClaims_Purpose", """
                ("Purpose" = 'verified' AND "ExpiresAt" IS NULL) OR
                ("Purpose" IN ('enrollment', 'email-change') AND "ExpiresAt" IS NOT NULL)
                """));
        });
        model.Entity<AccountEnrollment>(entity =>
        {
            entity.Property(x => x.AddressKey).HasMaxLength(254);
            entity.Property(x => x.Address).HasMaxLength(254);
            entity.Property(x => x.Role).HasMaxLength(10);
            entity.HasIndex(x => x.Role).IsUnique().HasFilter("""
                "Role" = 'operator' AND "ClosedAt" IS NULL
                """);
            entity.HasOne<User>().WithMany().HasForeignKey(x => x.ExistingUserId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<AccountGrant>(entity =>
        {
            entity.HasKey(x => x.Digest);
            entity.Property(x => x.Digest).HasMaxLength(64).IsFixedLength();
            entity.Property(x => x.Purpose).HasMaxLength(25);
            entity.Property(x => x.AddressKey).HasMaxLength(254);
            entity.HasIndex(x => new { x.TargetId, x.Purpose });
        });
        model.Entity<AccountBrowserSession>(entity =>
        {
            entity.HasIndex(x => x.Context).IsUnique();
            entity.HasIndex(x => x.UserId);
            entity.Property(x => x.Stamp).HasMaxLength(100);
            entity.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<AccountAudit>(entity =>
        {
            entity.Property(x => x.Action).HasMaxLength(50);
            entity.Property(x => x.Result).HasMaxLength(30);
            entity.HasIndex(x => x.At);
        });
        model.Entity<TermsImportReceipt>(entity =>
        {
            entity.ToTable("TermsImportReceipts");
            entity.HasKey(x => new { x.UserId, x.Id });
            entity.Property(x => x.InputHash).HasMaxLength(64).IsFixedLength();
            entity.Property(x => x.ResultJson).HasColumnType("jsonb");
            entity.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
