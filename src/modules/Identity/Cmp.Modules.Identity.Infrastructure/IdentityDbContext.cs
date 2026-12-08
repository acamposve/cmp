using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.Identity.Domain;
using Microsoft.EntityFrameworkCore;

namespace Cmp.Modules.Identity.Infrastructure;

/// <summary>
/// DbContext del módulo Identity (Doc 04 §2, Doc 01 §5.5). Esquema cmp_identity.
/// Tablas GLOBALES sin RLS: users, user_mfa_factors, user_sessions, refresh_tokens
/// (la identidad es única en toda la plataforma, Doc 02 §3.2). Tablas MULTI-TENANT
/// con RLS: company_memberships, invitations (ITenantEntity, Doc 02 §3.2).
/// </summary>
public sealed class IdentityDbContext(DbContextOptions<IdentityDbContext> options, ITenantContextAccessor tenantAccessor)
    : CmpDbContextBase(options, tenantAccessor)
{
    public DbSet<GlobalUser> Users => Set<GlobalUser>();

    public DbSet<UserMfaFactor> UserMfaFactors => Set<UserMfaFactor>();

    public DbSet<UserSession> UserSessions => Set<UserSession>();

    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    public DbSet<CompanyMembership> CompanyMemberships => Set<CompanyMembership>();

    public DbSet<Invitation> Invitations => Set<Invitation>();

    public DbSet<PasswordRecoveryToken> PasswordRecoveryTokens => Set<PasswordRecoveryToken>();

    protected override string SchemaName => "cmp_identity";

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<GlobalUser>(builder =>
        {
            builder.ToTable("users");
            builder.HasKey(u => u.Id);
            builder.Property(u => u.Id)
                .HasConversion(id => id.Value, value => new UserId(value))
                .HasColumnName("id");

            builder.Property(u => u.EmailHash)
                .HasColumnName("email_hash")
                .IsRequired();

            builder.Property(u => u.EmailCiphertext)
                .HasColumnName("email_ciphertext");

            builder.Property(u => u.EmailKeyId)
                .HasColumnName("email_key_id")
                .HasMaxLength(64)
                .IsRequired(false);

            builder.Property(u => u.DisplayNameCiphertext)
                .HasColumnName("display_name_ciphertext");

            builder.Property(u => u.DisplayNameKeyId)
                .HasColumnName("display_name_key_id")
                .HasMaxLength(64)
                .IsRequired(false);

            builder.Property(u => u.PasswordHash)
                .HasConversion(p => p.Value, v => PasswordHash.Create(v)!)
                .HasColumnName("password_hash")
                .HasMaxLength(512)
                .IsRequired();

            builder.Property(u => u.Status).HasColumnName("status").IsRequired();
            builder.Property(u => u.MfaEnrollmentState).HasColumnName("mfa_enrollment_state").IsRequired();
            builder.Property(u => u.RegisteredAt).HasColumnName("registered_at").IsRequired();
            builder.Property(u => u.DeactivatedAt).HasColumnName("deactivated_at");
            builder.Property(u => u.CryptoShreddedAt).HasColumnName("crypto_shredded_at");

            // Unicidad global por email_hash (Doc 04 §2.2, prueba U2/I9).
            builder.HasIndex(u => u.EmailHash)
                .HasDatabaseName("ux_users_email_hash")
                .IsUnique();

            // Colecciones hijas como navegaciones reales: EF las persiste y
            // revoca junto con el agregado (Doc 04 §2.1).
            builder.HasMany(u => u.MfaFactors)
                .WithOne()
                .HasForeignKey(f => f.UserId);
            builder.HasMany(u => u.Memberships)
                .WithOne()
                .HasForeignKey(m => m.UserId);
            builder.Navigation(u => u.Memberships)
                .UsePropertyAccessMode(Microsoft.EntityFrameworkCore.PropertyAccessMode.Field);
            builder.HasMany(u => u.Sessions)
                .WithOne()
                .HasForeignKey(s => s.UserId);

            builder.Ignore(u => u.DomainEvents);
        });

        modelBuilder.Entity<UserMfaFactor>(builder =>
        {
            builder.ToTable("user_mfa_factors");
            builder.HasKey(f => f.Id);
            builder.Property(f => f.Id)
                .HasConversion(id => id.Value, value => new MfaFactorId(value))
                .HasColumnName("id");

            builder.Property(f => f.UserId)
                .HasConversion(id => id.Value, value => new UserId(value))
                .HasColumnName("user_id")
                .IsRequired();

            builder.Property(f => f.Type).HasColumnName("type").IsRequired();
            builder.Property(f => f.SecretCiphertext).HasColumnName("secret_ciphertext").IsRequired();
            builder.Property(f => f.Status).HasColumnName("status").IsRequired();
            builder.Property(f => f.EnrolledAt).HasColumnName("enrolled_at").IsRequired();
            builder.Property(f => f.RevokedAt).HasColumnName("revoked_at");

            builder.HasIndex(f => f.UserId).HasDatabaseName("ix_user_mfa_factors_user_id");
        });

        modelBuilder.Entity<UserSession>(builder =>
        {
            builder.ToTable("user_sessions");
            builder.HasKey(s => s.Id);
            builder.Property(s => s.Id)
                .HasConversion(id => id.Value, value => new SessionId(value))
                .HasColumnName("id");

            builder.Property(s => s.UserId)
                .HasConversion(id => id.Value, value => new UserId(value))
                .HasColumnName("user_id")
                .IsRequired();

            builder.Property(s => s.OpenedAt).HasColumnName("opened_at").IsRequired();
            builder.Property(s => s.RevokedAt).HasColumnName("revoked_at");

            builder.HasIndex(s => s.UserId).HasDatabaseName("ix_user_sessions_user_id");
        });

        modelBuilder.Entity<RefreshToken>(builder =>
        {
            builder.ToTable("refresh_tokens");
            builder.HasKey(t => t.Id);
            builder.Property(t => t.Id)
                .HasConversion(id => id.Value, value => new SessionId(value))
                .HasColumnName("id");

            builder.Property(t => t.SessionId)
                .HasConversion(id => id.Value, value => new SessionId(value))
                .HasColumnName("session_id")
                .IsRequired();

            builder.Property(t => t.UserId)
                .HasConversion(id => id.Value, value => new UserId(value))
                .HasColumnName("user_id")
                .IsRequired();

            builder.Property(t => t.TokenHash).HasColumnName("token_hash").IsRequired();
            builder.Property(t => t.ExpiresAt).HasColumnName("expires_at").IsRequired();
            builder.Property(t => t.RotatedAt).HasColumnName("rotated_at");
            builder.Property(t => t.RevokedAt).HasColumnName("revoked_at");

            builder.HasIndex(t => t.TokenHash).HasDatabaseName("ux_refresh_tokens_token_hash").IsUnique();
            builder.HasIndex(t => t.SessionId).HasDatabaseName("ix_refresh_tokens_session_id");
        });

        modelBuilder.Entity<CompanyMembership>(builder =>
        {
            builder.ToTable("company_memberships");
            builder.HasKey(m => m.Id);
            builder.Property(m => m.Id)
                .HasConversion(id => id.Value, value => new MembershipId(value))
                .HasColumnName("id");

            builder.Property(m => m.UserId)
                .HasConversion(id => id.Value, value => new UserId(value))
                .HasColumnName("user_id")
                .IsRequired();

            builder.Property(m => m.CompanyId).HasColumnName("company_id").IsRequired();
            builder.Property(m => m.Status).HasColumnName("status").IsRequired();
            builder.Property(m => m.CreatedAt).HasColumnName("created_at").IsRequired();
            builder.Property(m => m.SuspendedAt).HasColumnName("suspended_at");
            builder.Property(m => m.RevokedAt).HasColumnName("revoked_at");

            builder.HasIndex(m => m.CompanyId).HasDatabaseName("ix_company_memberships_company_id");
            builder.HasIndex(m => m.UserId).HasDatabaseName("ix_company_memberships_user_id");
        });

        modelBuilder.Entity<Invitation>(builder =>
        {
            builder.ToTable("invitations");
            builder.HasKey(i => i.Id);
            builder.Property(i => i.Id)
                .HasConversion(id => id.Value, value => new InvitationId(value))
                .HasColumnName("id");

            builder.Property(i => i.CompanyId).HasColumnName("company_id").IsRequired();

            builder.Property(i => i.EmailHash).HasColumnName("email_hash").IsRequired();
            builder.Property(i => i.EmailCiphertext).HasColumnName("email_ciphertext");
            builder.Property(i => i.EmailKeyId).HasColumnName("email_key_id").HasMaxLength(64).IsRequired();
            builder.Property(i => i.TokenHash).HasColumnName("token_hash").IsRequired();

            builder.Property(i => i.Status).HasColumnName("status").IsRequired();
            builder.Property(i => i.CreatedAt).HasColumnName("created_at").IsRequired();
            builder.Property(i => i.ExpiresAt).HasColumnName("expires_at").IsRequired();
            builder.Property(i => i.ResolvedAt).HasColumnName("resolved_at");
            builder.Property(i => i.AcceptedByUserId).HasColumnName("accepted_by_user_id");

            // Una sola invitación Pending por empresa y email (Doc 04 §5.1, prueba U8).
            builder.HasIndex(i => new { i.CompanyId, i.EmailHash })
                .HasDatabaseName("ux_invitations_pending")
                .IsUnique()
                .HasFilter("status = 1");

            builder.HasIndex(i => i.TokenHash).HasDatabaseName("ux_invitations_token_hash").IsUnique();
            builder.Ignore(i => i.DomainEvents);
        });

        // Token de recuperación de contraseña (Doc 04 §5.2): tabla global sin RLS;
        // en BD solo el hash SHA-256 del token opaco.
        modelBuilder.Entity<PasswordRecoveryToken>(builder =>
        {
            builder.ToTable("password_recovery_tokens");
            builder.HasKey(t => t.Id);
            builder.Property(t => t.Id).HasColumnName("id").HasConversion(id => id.Value, value => new PasswordRecoveryTokenId(value));
            builder.Property(t => t.UserId).HasColumnName("user_id").IsRequired()
                .HasConversion(id => id.Value, value => new UserId(value));
            builder.Property(t => t.TokenHash).HasColumnName("token_hash").IsRequired();
            builder.Property(t => t.ExpiresAt).HasColumnName("expires_at").IsRequired();
            builder.Property(t => t.UsedAt).HasColumnName("used_at");

            builder.HasIndex(t => t.TokenHash).HasDatabaseName("ux_password_recovery_token_hash").IsUnique();
            // Entity base no expone DomainEvents en esta entidad.
        });

        base.OnModelCreating(modelBuilder);
    }
}
