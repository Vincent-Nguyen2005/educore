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
    public DbSet<Exam> Exams => Set<Exam>();
    public DbSet<Question> Questions => Set<Question>();
    public DbSet<ExamAttempt> ExamAttempts => Set<ExamAttempt>();
    public DbSet<ExamSubmission> ExamSubmissions => Set<ExamSubmission>();
    public DbSet<SubmissionReceipt> SubmissionReceipts => Set<SubmissionReceipt>();
    public DbSet<SubmissionOutbox> SubmissionOutbox => Set<SubmissionOutbox>();
    public DbSet<GradingFormula> GradingFormulas => Set<GradingFormula>();
    public DbSet<GradingAudit> GradingAudit => Set<GradingAudit>();
    public DbSet<GradeResult> GradeResults => Set<GradeResult>();
    public DbSet<PluginCatalog> PluginCatalog => Set<PluginCatalog>();
    public DbSet<TenantPlugin> TenantPlugins => Set<TenantPlugin>();
    public DbSet<PluginDelivery> PluginDeliveries => Set<PluginDelivery>();
    public DbSet<PluginAudit> PluginAudit => Set<PluginAudit>();
    public DbSet<AdminAuditLog> AdminAuditLog => Set<AdminAuditLog>();
    public DbSet<ClassSection> ClassSections => Set<ClassSection>();
    public DbSet<Enrollment> Enrollments => Set<Enrollment>();
    public DbSet<ClassGrade> ClassGrades => Set<ClassGrade>();
    public DbSet<ClassMaterial> ClassMaterials => Set<ClassMaterial>();
    public DbSet<Assignment> Assignments => Set<Assignment>();
    public DbSet<AssignmentSubmission> AssignmentSubmissions => Set<AssignmentSubmission>();
    public DbSet<AttendanceSession> AttendanceSessions => Set<AttendanceSession>();
    public DbSet<AttendanceRecord> AttendanceRecords => Set<AttendanceRecord>();
    public DbSet<RiskRule> RiskRules => Set<RiskRule>();

    // New tables (012+) use snake_case columns with tenant_id; maps every property of the entity accordingly.
    private static void SnakeCase<T>(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<T> entity) where T : class
    {
        foreach (var property in entity.Metadata.GetProperties())
            property.SetColumnName(string.Concat(property.Name.Select((c, i) => i > 0 && char.IsUpper(c) ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString())));
    }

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
            entity.HasOne<Student>().WithMany().HasForeignKey(x => new { x.TenantId, x.StudentId });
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
        modelBuilder.Entity<Exam>(entity =>
        {
            entity.ToTable("exams"); entity.HasKey(x => new { x.TenantId, x.Id });
            entity.HasQueryFilter(x => x.TenantId == CurrentTenantId);
            entity.Property(x => x.Title).HasMaxLength(200).IsRequired();
        });
        modelBuilder.Entity<Question>(entity =>
        {
            entity.ToTable("questions"); entity.HasKey(x => new { x.TenantId, x.Id });
            entity.HasQueryFilter(x => x.TenantId == CurrentTenantId);
            entity.Property(x => x.Prompt).HasMaxLength(2000).IsRequired();
            entity.Property(x => x.Options).HasColumnType("jsonb").IsRequired();
            entity.Property(x => x.CorrectAnswer).HasMaxLength(64);
            entity.Property(x => x.Points).HasPrecision(5, 2);
            entity.HasOne<Exam>().WithMany().HasForeignKey(x => new { x.TenantId, x.ExamId });
        });
        modelBuilder.Entity<ExamAttempt>(entity =>
        {
            entity.ToTable("exam_attempts"); entity.HasKey(x => new { x.TenantId, x.Id });
            entity.HasQueryFilter(x => x.TenantId == CurrentTenantId);
            entity.Property(x => x.Status).HasMaxLength(32).IsRequired();
            entity.Property(x => x.AnswersJson).HasColumnType("jsonb").IsRequired();
            entity.HasIndex(x => new { x.TenantId, x.ExamId, x.StudentId }).IsUnique();
            entity.HasOne<Exam>().WithMany().HasForeignKey(x => new { x.TenantId, x.ExamId });
            entity.HasOne<Student>().WithMany().HasForeignKey(x => new { x.TenantId, x.StudentId });
        });
        modelBuilder.Entity<ExamSubmission>(entity =>
        {
            entity.ToTable("exam_submissions"); entity.HasKey(x => new { x.TenantId, x.Id });
            entity.HasQueryFilter(x => x.TenantId == CurrentTenantId);
            entity.Property(x => x.AnswersJson).HasColumnType("jsonb").IsRequired();
            entity.Property(x => x.Status).HasMaxLength(32).IsRequired();
            entity.Property(x => x.Score).HasPrecision(6, 2);
            entity.Property(x => x.MaxScore).HasPrecision(6, 2);
            entity.HasIndex(x => new { x.TenantId, x.AttemptId }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.IdempotencyKey }).IsUnique();
            entity.HasOne<ExamAttempt>().WithMany().HasForeignKey(x => new { x.TenantId, x.AttemptId });
            entity.HasOne<Student>().WithMany().HasForeignKey(x => new { x.TenantId, x.StudentId });
        });
        modelBuilder.Entity<SubmissionReceipt>(entity =>
        {
            entity.ToTable("submission_receipts"); entity.HasKey(x => new { x.TenantId, x.Id });
            entity.HasQueryFilter(x => x.TenantId == CurrentTenantId);
            entity.Property(x => x.Status).HasMaxLength(32).IsRequired();
            entity.HasIndex(x => new { x.TenantId, x.SubmissionId }).IsUnique();
            entity.HasOne<ExamSubmission>().WithMany().HasForeignKey(x => new { x.TenantId, x.SubmissionId });
        });
        modelBuilder.Entity<SubmissionOutbox>(entity =>
        {
            entity.ToTable("submission_outbox"); entity.HasKey(x => new { x.TenantId, x.Id });
            entity.HasQueryFilter(x => x.TenantId == CurrentTenantId);
            entity.HasIndex(x => new { x.TenantId, x.ReceiptId }).IsUnique();
            entity.HasOne<SubmissionReceipt>().WithMany().HasForeignKey(x => new { x.TenantId, x.ReceiptId });
        });
        modelBuilder.Entity<GradingFormula>(entity =>
        {
            entity.ToTable("grading_formulas"); entity.HasKey(x => new { x.TenantId, x.Version });
            entity.HasQueryFilter(x => x.TenantId == CurrentTenantId);
            entity.Property(x => x.AttendanceWeight).HasPrecision(5, 2);
            entity.Property(x => x.MidtermWeight).HasPrecision(5, 2);
            entity.Property(x => x.FinalWeight).HasPrecision(5, 2);
            entity.Property(x => x.Expression).HasMaxLength(500);
        });
        modelBuilder.Entity<GradingAudit>(entity =>
        {
            entity.ToTable("grading_audit"); entity.HasKey(x => new { x.TenantId, x.Id });
            entity.HasQueryFilter(x => x.TenantId == CurrentTenantId);
            entity.Property(x => x.Action).HasMaxLength(32).IsRequired();
            entity.HasOne<GradingFormula>().WithMany().HasForeignKey(x => new { x.TenantId, x.Version });
        });
        modelBuilder.Entity<GradeResult>(entity =>
        {
            entity.ToTable("grade_results"); entity.HasKey(x => new { x.TenantId, x.Id });
            entity.HasQueryFilter(x => x.TenantId == CurrentTenantId);
            entity.Property(x => x.Attendance).HasPrecision(5, 2);
            entity.Property(x => x.Midterm).HasPrecision(5, 2);
            entity.Property(x => x.Final).HasPrecision(5, 2);
            entity.Property(x => x.Total).HasPrecision(5, 2);
            entity.HasOne<Student>().WithMany().HasForeignKey(x => new { x.TenantId, x.StudentId });
            entity.HasOne<GradingFormula>().WithMany().HasForeignKey(x => new { x.TenantId, x.FormulaVersion });
        });
        modelBuilder.Entity<PluginCatalog>(entity =>
        {
            entity.ToTable("plugin_catalog"); entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasMaxLength(64);
            entity.Property(x => x.Version).HasMaxLength(32);
            entity.Property(x => x.ExtensionPoint).HasMaxLength(64);
            entity.Property(x => x.EndpointKey).HasMaxLength(64);
            entity.Property(x => x.Permission).HasMaxLength(64);
            entity.Property(x => x.BaseUrl).HasMaxLength(200);
            entity.Property(x => x.Permissions).HasMaxLength(300);
        });
        modelBuilder.Entity<TenantPlugin>(entity =>
        {
            entity.ToTable("tenant_plugins"); entity.HasKey(x => new { x.TenantId, x.PluginId });
            entity.HasQueryFilter(x => x.TenantId == CurrentTenantId);
            entity.Property(x => x.PluginId).HasMaxLength(64);
            entity.Property(x => x.State).HasMaxLength(16);
            entity.HasOne<PluginCatalog>().WithMany().HasForeignKey(x => x.PluginId);
        });
        modelBuilder.Entity<PluginDelivery>(entity =>
        {
            entity.ToTable("plugin_deliveries"); entity.HasKey(x => new { x.TenantId, x.Id });
            entity.HasQueryFilter(x => x.TenantId == CurrentTenantId);
            entity.Property(x => x.PluginId).HasMaxLength(64);
            entity.Property(x => x.Status).HasMaxLength(16);
            entity.Property(x => x.LastError).HasMaxLength(200);
            entity.HasIndex(x => new { x.TenantId, x.ReceiptId, x.PluginId }).IsUnique();
            entity.HasOne<SubmissionReceipt>().WithMany().HasForeignKey(x => new { x.TenantId, x.ReceiptId });
            entity.HasOne<TenantPlugin>().WithMany().HasForeignKey(x => new { x.TenantId, x.PluginId });
        });
        modelBuilder.Entity<PluginAudit>(entity =>
        {
            entity.ToTable("plugin_audit"); entity.HasKey(x => new { x.TenantId, x.Id });
            entity.HasQueryFilter(x => x.TenantId == CurrentTenantId);
            entity.Property(x => x.PluginId).HasMaxLength(64);
            entity.Property(x => x.Action).HasMaxLength(32);
            entity.HasOne<TenantPlugin>().WithMany().HasForeignKey(x => new { x.TenantId, x.PluginId });
        });
        modelBuilder.Entity<AdminAuditLog>(entity =>
        {
            entity.ToTable("admin_audit_log"); entity.HasKey(x => new { x.TenantId, x.Id });
            entity.HasQueryFilter(x => x.TenantId == CurrentTenantId);
            entity.Property(x => x.Id).HasColumnName("id").UseIdentityAlwaysColumn();
            entity.Property(x => x.TenantId).HasColumnName("tenant_id");
            entity.Property(x => x.UserId).HasColumnName("user_id");
            entity.Property(x => x.Action).HasColumnName("action").HasMaxLength(64).IsRequired();
            entity.Property(x => x.Target).HasColumnName("target").HasMaxLength(200).IsRequired();
            entity.Property(x => x.PayloadJson).HasColumnName("payload_json").HasColumnType("jsonb").IsRequired();
            entity.Property(x => x.CreatedAt).HasColumnName("created_at");
        });
        modelBuilder.Entity<ClassSection>(entity =>
        {
            entity.ToTable("class_sections"); entity.HasKey(x => new { x.TenantId, x.Id });
            entity.HasQueryFilter(x => x.TenantId == CurrentTenantId);
            entity.Property(x => x.Code).HasMaxLength(64).IsRequired();
            entity.Property(x => x.Name).HasMaxLength(200).IsRequired();
            SnakeCase(entity);
        });
        modelBuilder.Entity<Enrollment>(entity =>
        {
            entity.ToTable("enrollments"); entity.HasKey(x => new { x.TenantId, x.ClassId, x.StudentId });
            entity.HasQueryFilter(x => x.TenantId == CurrentTenantId);
            SnakeCase(entity);
        });
        modelBuilder.Entity<ClassGrade>(entity =>
        {
            entity.ToTable("class_grades"); entity.HasKey(x => new { x.TenantId, x.ClassId, x.StudentId });
            entity.HasQueryFilter(x => x.TenantId == CurrentTenantId);
            entity.Property(x => x.Attendance).HasPrecision(4, 2);
            entity.Property(x => x.Midterm).HasPrecision(4, 2);
            entity.Property(x => x.Final).HasPrecision(4, 2);
            SnakeCase(entity);
        });
        modelBuilder.Entity<ClassMaterial>(entity =>
        {
            entity.ToTable("class_materials"); entity.HasKey(x => new { x.TenantId, x.Id });
            entity.HasQueryFilter(x => x.TenantId == CurrentTenantId);
            SnakeCase(entity);
        });
        modelBuilder.Entity<Assignment>(entity =>
        {
            entity.ToTable("assignments"); entity.HasKey(x => new { x.TenantId, x.Id });
            entity.HasQueryFilter(x => x.TenantId == CurrentTenantId);
            SnakeCase(entity);
        });
        modelBuilder.Entity<AssignmentSubmission>(entity =>
        {
            entity.ToTable("assignment_submissions"); entity.HasKey(x => new { x.TenantId, x.Id });
            entity.HasQueryFilter(x => x.TenantId == CurrentTenantId);
            entity.Property(x => x.Similarity).HasPrecision(5, 2);
            SnakeCase(entity);
        });
        modelBuilder.Entity<AttendanceSession>(entity =>
        {
            entity.ToTable("attendance_sessions"); entity.HasKey(x => new { x.TenantId, x.Id });
            entity.HasQueryFilter(x => x.TenantId == CurrentTenantId);
            SnakeCase(entity);
        });
        modelBuilder.Entity<AttendanceRecord>(entity =>
        {
            entity.ToTable("attendance_records"); entity.HasKey(x => new { x.TenantId, x.SessionId, x.StudentId });
            entity.HasQueryFilter(x => x.TenantId == CurrentTenantId);
            SnakeCase(entity);
        });
        modelBuilder.Entity<RiskRule>(entity =>
        {
            entity.ToTable("risk_rules"); entity.HasKey(x => x.TenantId);
            entity.HasQueryFilter(x => x.TenantId == CurrentTenantId);
            entity.Property(x => x.MinProjected).HasPrecision(4, 2);
            entity.Property(x => x.MaxAbsencePct).HasPrecision(5, 2);
            SnakeCase(entity);
        });
    }
}
