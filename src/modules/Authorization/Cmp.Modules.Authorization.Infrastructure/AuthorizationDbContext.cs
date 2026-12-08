using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.Authorization.Domain;
using Microsoft.EntityFrameworkCore;

namespace Cmp.Modules.Authorization.Infrastructure;

/// <summary>
/// DbContext del módulo Authorization (Doc 05, Doc 02 §3.9bis). Esquema cmp_authorization.
/// Tabla GLOBAL con RLS especial: roles (estándar company_id NULL visibles a todos,
/// personalizados solo a su empresa). Tablas MULTI-TENANT con RLS estricto:
/// membership_product_roles y membership_permission_overrides.
/// </summary>
public sealed class AuthorizationDbContext(DbContextOptions<AuthorizationDbContext> options, ITenantContextAccessor tenantAccessor)
    : CmpDbContextBase(options, tenantAccessor)
{
    public DbSet<Role> Roles => Set<Role>();

    public DbSet<RolePermissionGrant> RolePermissions => Set<RolePermissionGrant>();

    public DbSet<MembershipProductRole> MembershipProductRoles => Set<MembershipProductRole>();

    public DbSet<MembershipPermissionOverride> MembershipPermissionOverrides => Set<MembershipPermissionOverride>();

    protected override string SchemaName => "cmp_authorization";

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Role>(builder =>
        {
            builder.ToTable("roles");
            builder.HasKey(r => r.Id);
            builder.Property(r => r.Id)
                .HasConversion(id => id.Value, value => new RoleId(value))
                .HasColumnName("id");

            builder.Property(r => r.CompanyId)
                .HasColumnName("company_id");

            builder.Property(r => r.Name)
                .HasConversion(n => n.Value, value => RoleName.Create(value)!)
                .HasColumnName("name")
                .HasMaxLength(RoleName.MaxLength)
                .IsRequired();

            builder.Property(r => r.CreatedAt)
                .HasColumnName("created_at");

            builder.HasMany(r => r.Permissions)
                .WithOne()
                .HasForeignKey(p => p.RoleId)
                .OnDelete(DeleteBehavior.Cascade);

            // Unicidad (COALESCE(company_id), name) — Doc 02 §3.9bis.
            builder.HasIndex(r => new { r.CompanyId, r.Name })
                .HasDatabaseName("ux_roles_company_name")
                .IsUnique();

            // ITenantEntity: el filtro global de CmpDbContextBase exige CompanyId no
            // nulo; para roles estándar (NULL) el acceso se resuelve en el repositorio.
            builder.HasQueryFilter(r => r.CompanyId != null);
        });

        modelBuilder.Entity<RolePermissionGrant>(builder =>
        {
            builder.ToTable("role_permissions");
            builder.HasKey(p => p.Id);
            builder.Property(p => p.Id)
                .HasConversion(id => id.Value, value => new RolePermissionId(value))
                .HasColumnName("id");

            builder.Property(p => p.RoleId)
                .HasConversion(id => id.Value, value => new RoleId(value))
                .HasColumnName("role_id")
                .IsRequired();

            builder.Property(p => p.Permission)
                .HasConversion(k => k.Value, value => PermissionKey.Create(value)!)
                .HasColumnName("permission_key")
                .HasMaxLength(200)
                .IsRequired();

            builder.Property(p => p.CreatedAt)
                .HasColumnName("created_at");

            builder.HasIndex(p => p.RoleId)
                .HasDatabaseName("ix_role_permissions_role");

            builder.HasIndex(p => new { p.RoleId, p.Permission })
                .HasDatabaseName("ux_role_permissions_role_permission")
                .IsUnique();
        });

        modelBuilder.Entity<MembershipProductRole>(builder =>
        {
            builder.ToTable("membership_product_roles");
            builder.HasKey(a => a.Id);
            builder.Property(a => a.Id)
                .HasConversion(id => id.Value, value => new MembershipProductRoleId(value))
                .HasColumnName("id");

            builder.Property(a => a.MembershipId)
                .HasColumnName("membership_id")
                .IsRequired();

            builder.Property(a => a.CompanyId)
                .HasColumnName("company_id")
                .IsRequired();

            builder.Property(a => a.ProductId)
                .HasConversion(id => id.Value, value => new ProductId(value))
                .HasColumnName("product_id")
                .IsRequired();

            builder.Property(a => a.RoleId)
                .HasConversion(id => id.Value, value => new RoleId(value))
                .HasColumnName("role_id")
                .IsRequired();

            builder.Property(a => a.CreatedAt)
                .HasColumnName("created_at");

            // Invariante §7.4: un rol principal por producto para cada membresía.
            builder.HasIndex(a => new { a.MembershipId, a.ProductId })
                .HasDatabaseName("ux_membership_product_roles_membership_product")
                .IsUnique();

            builder.HasIndex(a => a.CompanyId)
                .HasDatabaseName("ix_membership_product_roles_company");
        });

        modelBuilder.Entity<MembershipPermissionOverride>(builder =>
        {
            builder.ToTable("membership_permission_overrides");
            builder.HasKey(o => o.Id);
            builder.Property(o => o.Id)
                .HasConversion(id => id.Value, value => new MembershipPermissionOverrideId(value))
                .HasColumnName("id");

            builder.Property(o => o.MembershipId)
                .HasColumnName("membership_id")
                .IsRequired();

            builder.Property(o => o.CompanyId)
                .HasColumnName("company_id")
                .IsRequired();

            builder.Property(o => o.Permission)
                .HasConversion(k => k.Value, value => PermissionKey.Create(value)!)
                .HasColumnName("permission_key")
                .HasMaxLength(200)
                .IsRequired();

            builder.Property(o => o.Effect)
                .HasConversion(
                    e => (short)(e == PermissionEffect.Allow ? 1 : 2),
                    value => value == 1 ? PermissionEffect.Allow : PermissionEffect.Deny)
                .HasColumnName("effect")
                .IsRequired();

            builder.Property(o => o.ExpiresAt)
                .HasColumnName("expires_at");

            builder.Property(o => o.GrantedByUserId)
                .HasColumnName("granted_by_user_id")
                .IsRequired();

            builder.Property(o => o.CreatedAt)
                .HasColumnName("created_at");

            builder.HasIndex(o => new { o.MembershipId, o.Permission })
                .HasDatabaseName("ix_membership_overrides_membership_permission");

            builder.HasIndex(o => o.CompanyId)
                .HasDatabaseName("ix_membership_permission_overrides_company");
        });

        base.OnModelCreating(modelBuilder);
    }
}
