using EduCore.Domain;
using Microsoft.EntityFrameworkCore;

namespace EduCore.Infrastructure;

public sealed class EduCoreDbContext(DbContextOptions<EduCoreDbContext> options, TenantContext tenant) : DbContext(options)
{
    public Guid CurrentTenantId => tenant.TenantId;
    public DbSet<Student> Students => Set<Student>();
    public DbSet<Course> Courses => Set<Course>();
    public DbSet<Lecturer> Lecturers => Set<Lecturer>();
    public DbSet<Semester> Semesters => Set<Semester>();
    public DbSet<AppUser> Users => Set<AppUser>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Student>(entity =>
        {
            entity.ToTable("students");
            entity.HasKey(x => new { x.TenantId, x.Id });
            entity.HasQueryFilter(x => x.TenantId == CurrentTenantId);
            entity.Property(x => x.StudentNumber).HasMaxLength(64).IsRequired();
            entity.Property(x => x.FullName).HasMaxLength(200).IsRequired();
            entity.HasIndex(x => new { x.TenantId, x.StudentNumber }).IsUnique();
        });
        modelBuilder.Entity<Course>(entity =>
        {
            entity.ToTable("courses");
            entity.HasKey(x => new { x.TenantId, x.Id });
            entity.HasQueryFilter(x => x.TenantId == CurrentTenantId);
            entity.Property(x => x.Code).HasMaxLength(64).IsRequired();
            entity.Property(x => x.Title).HasMaxLength(200).IsRequired();
            entity.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
        });
        modelBuilder.Entity<AppUser>(entity =>
        {
            entity.ToTable("app_users");
            entity.HasKey(x => new { x.TenantId, x.Id });
            entity.HasQueryFilter(x => x.TenantId == CurrentTenantId);
            entity.Property(x => x.Email).HasMaxLength(200).IsRequired();
            entity.Property(x => x.PasswordHash).HasMaxLength(500).IsRequired();
            entity.Property(x => x.Role).HasMaxLength(32).IsRequired();
            entity.HasIndex(x => new { x.TenantId, x.Email }).IsUnique();
        });
        modelBuilder.Entity<Lecturer>(entity =>
        {
            entity.ToTable("lecturers");
            entity.HasKey(x => new { x.TenantId, x.Id });
            entity.HasQueryFilter(x => x.TenantId == CurrentTenantId);
            entity.Property(x => x.EmployeeNumber).HasMaxLength(64).IsRequired();
            entity.Property(x => x.FullName).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Email).HasMaxLength(200).IsRequired();
            entity.HasIndex(x => new { x.TenantId, x.EmployeeNumber }).IsUnique();
        });
        modelBuilder.Entity<Semester>(entity =>
        {
            entity.ToTable("semesters");
            entity.HasKey(x => new { x.TenantId, x.Id });
            entity.HasQueryFilter(x => x.TenantId == CurrentTenantId);
            entity.Property(x => x.Code).HasMaxLength(64).IsRequired();
            entity.Property(x => x.Name).HasMaxLength(200).IsRequired();
            entity.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
        });
    }
}
